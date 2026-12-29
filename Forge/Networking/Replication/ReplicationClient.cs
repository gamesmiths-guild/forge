// Copyright © Gamesmiths Guild.

using System.Runtime.ExceptionServices;
using Gamesmiths.Forge.Abilities;
using Gamesmiths.Forge.Attributes;
using Gamesmiths.Forge.Core;
using Gamesmiths.Forge.Cues;
using Gamesmiths.Forge.Effects;
using Gamesmiths.Forge.Effects.Duration;
using Gamesmiths.Forge.Effects.Magnitudes;
using Gamesmiths.Forge.Effects.Modifiers;
using Gamesmiths.Forge.Effects.Stacking;
using Gamesmiths.Forge.Networking.Messages;
using Gamesmiths.Forge.Shots;
using Gamesmiths.Forge.Statescript;
using Gamesmiths.Forge.Statescript.Nodes;
using Gamesmiths.Forge.Tags;

namespace Gamesmiths.Forge.Networking.Replication;

/// <summary>
/// A client's half of replication: it reads the server's state packets and keeps the client's copies of the server's
/// entities, its mirrors, as the server says they are. A mirror simulates nothing of its own: it's torn down as it's
/// bound, and from then on its attributes, tags, active effects and persistent cues are what the server last sent, its
/// executed cues play as they arrive, and its body is where the server said it was a moment ago, from
/// <see cref="BodyOf"/>.
/// </summary>
/// <remarks>
/// <para>The engine integration sets <see cref="Host"/> before the client joins, to make and take away the entities the
/// server spawns and despawns, and binds the entities placed in the scene with <see cref="BindPlaced"/>, with the same
/// ids the server gives them, before the session is ready.</para>
/// <para>A mirror's abilities run copies of the graphs the server's entity runs, as far as clients run them: the
/// presentation states start and end as the server says, caught up by how long they ran there, its presentation actions
/// execute as the server executed them, and its client-only regions run here from what leads into them. No link is
/// followed otherwise. The host advances and presents them with the mirror's abilities, as any entity's:
/// <see cref="EntityAbilities.FixedUpdateAbilities"/>, <see cref="EntityAbilities.UpdateAbilities"/> and
/// <see cref="EntityAbilities.PresentAbilities"/>.</para>
/// <para>A state packet older than one already read is dropped and not acknowledged, so the server sends what it
/// carried again.</para>
/// </remarks>
public sealed class ReplicationClient
{
	// How long past its tick, shown, a cue shown early waits for the server's.
	private const double PredictedCueMarginSeconds = 0.25;

	// What a correction takes in, in the order it takes in what came after the same tick.
	private enum ArrivalKind
	{
		Unblock = 0,
		RunEnds = 1,
		Effect = 2,
		Abilities = 3,
		Run = 4,
		Block = 5,
	}

	private readonly NetworkSession _session;
	private readonly Dictionary<NetworkEntityId, Mirror> _mirrors = [];
	private readonly Dictionary<IForgeEntity, Mirror> _byEntity = new(EntityReferenceComparer.Instance);
	private readonly List<IForgeEntity> _entities = [];
	private readonly List<Tag> _added = [];
	private readonly List<Tag> _removed = [];
	private readonly HashSet<Tag> _blocked = [];
	private readonly Dictionary<Tag, float> _setByCallers = [];
	private readonly Dictionary<Tag, float> _keptSetByCallers = [];
	private readonly List<KeptAttribute> _keptAttributes = [];
	private readonly List<RunningState> _graphStates = [];
	private readonly List<KeyValuePair<int, Variant128>> _graphValues = [];
	private readonly List<KeyValuePair<int, Variant128[]>> _graphArrays = [];
	private readonly List<GraphAction> _graphEvents = [];
	private readonly List<KeyValuePair<int, ulong>> _endingStates = [];
	private readonly Func<NetworkEntityId, IForgeEntity?> _resolve;
	private readonly RunDataWriter _dataWriter;
	private readonly Queue<HeldPacket> _held = new();
	private readonly Dictionary<NetworkEntityId, RemoteBody> _pendingBodies = [];
	private readonly BitReader _heldReader = new(ReadOnlyMemory<byte>.Empty);
	private readonly List<Prediction> _toReconcile = [];

	// The predictions a packet checks, kept between packets so a check allocates no list of its own.
	private readonly List<Prediction> _checks = [];
	private readonly List<AbilityInstance> _runs = [];

	private readonly List<Prediction> _unjoined = [];
	private readonly List<Prediction> _rejoining = [];
	private readonly List<Prediction> _correcting = [];
	private readonly HashSet<SpawnKey> _ended = [];
	private readonly HashSet<NetworkEntityId> _forgotten = [];
	private readonly SpawnKeys _spawnKeys = new();
	private readonly List<PredictedCue> _predictedCues = [];
	private readonly MirrorPresenter _presenter;
	private readonly ClientInput _input;
	private PredictionTimeline? _timeline;
	private long _shownTick = -1;
	private uint _ackMask;
	private bool _ackPending;
	private bool _effectOwnersStale;

	/// <summary>
	/// Raised when the server spawned an entity and the host made it, after it was bound.
	/// </summary>
	public event Action<IForgeEntity>? Spawned;

	/// <summary>
	/// Raised when an entity is about to be handed to the host to take away.
	/// </summary>
	public event Action<IForgeEntity>? Despawned;

	/// <summary>
	/// Raised after a state packet put the entities this client predicts right and their ticks since ran again, once
	/// for each entity in the world: what it shows can ease from where it was to where it is now.
	/// </summary>
	public event Action<IForgeEntity>? Corrected;

	/// <summary>
	/// Raised once a correction ran the ticks after the one it rolled back to again, with that tick. What a node made
	/// in those ticks, such as a cosmetic scene's instance, is made again only where the ticks run again reached that
	/// node: a host that found such instances again by their <see cref="SpawnKey"/> frees the ones this correction
	/// didn't.
	/// </summary>
	public event Action<long>? Replayed;

	/// <summary>
	/// Raised when an entity this client predicts goes to limbo, once it let go of everything: one freed, one a
	/// correction rolled back to before the tick it was made in, or one this client spawned that the server didn't.
	/// The host hides it and takes it out of everything that isn't Forge's, such as its physics, until it comes back
	/// or the replication hands it to <see cref="IReplicationHost.Despawn"/>.
	/// </summary>
	public event Action<IForgeEntity>? EnteredLimbo;

	/// <summary>
	/// Raised when an entity this client predicts comes back from limbo, before it's restored: the host shows it again.
	/// </summary>
	public event Action<IForgeEntity>? LeftLimbo;

	/// <summary>
	/// Gets or sets what makes and takes away the server's entities on this machine.
	/// </summary>
	public IReplicationHost? Host { get; set; }

	/// <summary>
	/// Gets the entities the server replicates to this client, in the order they were bound.
	/// </summary>
	public IReadOnlyList<IForgeEntity> Entities => _entities;

	/// <summary>
	/// Gets the newest server tick a state packet was of, or -1 before any.
	/// </summary>
	public long LastServerTick { get; private set; } = -1;

	/// <summary>
	/// Gets the newest state packet sequence received, or 0 before any.
	/// </summary>
	public uint LastSequence { get; private set; }

	/// <summary>
	/// Gets how many state packets arrived.
	/// </summary>
	public long PacketsReceived { get; private set; }

	/// <summary>
	/// Gets how many state packets arrived after a newer one and were dropped.
	/// </summary>
	public long PacketsLate { get; private set; }

	/// <summary>
	/// Gets how many entities the server spawned that the host couldn't make.
	/// </summary>
	public long SpawnsRefused { get; private set; }

	/// <summary>
	/// Gets the entities this client predicts that are in the world, in the order they joined its timeline: the ones
	/// the server spawned for this client's peer, and the ones this client spawned ahead of the server
	/// (<see cref="PredictSpawn"/>). They aren't mirrors. The host advances them all through each tick with
	/// <see cref="Predict"/>, ahead of the server, and each state packet puts them right where the server's word for
	/// its tick differs from what this client predicted then, rolling them back and running their ticks again together.
	/// </summary>
	public IReadOnlyList<IForgeEntity> Predicted => _timeline?.Live ?? [];

	/// <summary>
	/// Gets or sets how many ticks the entities this client predicts keep to roll back to, read as the first one is
	/// bound: a state packet older than that can't be checked. Zero keeps the most there can be, as many as the input
	/// may lead the server by, <see cref="NetworkSession.MaxInputLead"/>: the server says nothing of what came before.
	/// </summary>
	/// <exception cref="ArgumentOutOfRangeException">Thrown when set to more ticks than that.</exception>
	public int PredictionHistoryTicks
	{
		get;
		set => field = value <= MaxHistoryTicks
			? value
			: throw new ArgumentOutOfRangeException(nameof(value), value, $"The most is {MaxHistoryTicks} ticks.");
	}

	/// <summary>
	/// Gets or sets what an effect whose <see cref="EffectData.Visibility"/> is <see cref="EffectVisibility.Default"/>
	/// is, as <see cref="ReplicationServer.DefaultEffectVisibility"/> is on the server: a predicted entity is checked
	/// on the effects this client hears of.
	/// </summary>
	public EffectVisibility DefaultEffectVisibility
	{
		get;

		set
		{
			field = value;

			foreach (Mirror mirror in _mirrors.Values)
			{
				mirror.Entity.EffectsManager.DefaultVisibility = value;
			}

			foreach (Prediction prediction in _timeline?.Members ?? [])
			{
				prediction.Entity.EffectsManager.DefaultVisibility = value;
			}
		}
	} = EffectVisibility.Public;

	/// <summary>
	/// Gets or sets a value indicating whether a cue whose <see cref="CueData.PredictOnOthers"/> is
	/// <see cref="CuePrediction.Default"/> is shown early: when a run this client predicts applies the cue's effect to
	/// an entity this client mirrors, as its shot hitting an enemy, the effect's executed cues show there at once
	/// instead of when the server's word arrives. The server's cue that follows isn't shown again. On by default.
	/// </summary>
	/// <remarks>
	/// Only cues are shown: the effect is the server's. A cue's magnitude is what the effect's flat modifiers would
	/// change, as this client holds the target; what an execution would add isn't known here. A cue shown early for a
	/// hit the server doesn't confirm stays shown, which is the cost of showing it early.
	/// </remarks>
	public bool PredictCuesOnOthers { get; set; } = true;

	/// <summary>
	/// Gets how far behind the newest state it holds this client should show the server's entities, worked out from how
	/// the state packets arrive, for a host that adapts its interpolation delay to the link.
	/// </summary>
	public InterpolationDelay InterpolationDelay { get; }

	/// <summary>
	/// Gets how many state packets agreed with what this client predicted of an entity at their tick.
	/// </summary>
	public long Confirmations { get; private set; }

	/// <summary>
	/// Gets how many times a state packet put a predicted entity right.
	/// </summary>
	public long Corrections { get; private set; }

	/// <summary>
	/// Gets how many ticks the last correction rolled back and ran again.
	/// </summary>
	public int LastCorrectionTicks { get; private set; }

	/// <summary>
	/// Gets the tick the correction running now rolled back to, or <see langword="null"/> while none runs. What a host
	/// keeps of the ticks after it, such as a cosmetic scene's instance, is what the ticks run again can find.
	/// </summary>
	public long? CorrectingFrom { get; private set; }

	/// <summary>
	/// Gets or sets a value indicating whether a state packet waits for <see cref="Show"/> to reach its tick before
	/// anything but its bodies applies, so what a mirror shows keeps time with its body, which is shown behind the
	/// newest state. Otherwise a packet applies as it arrives.
	/// </summary>
	/// <remarks>
	/// Turned off, it applies every packet still held first, in the order they arrived: they were acknowledged as they
	/// arrived, so the server won't send them again. An exception from that comes out as <see cref="Show"/>'s does,
	/// with holding off and every held packet applied.
	/// </remarks>
	public bool HoldsUntilShown
	{
		get;
		set
		{
			bool releasing = field && !value;
			field = value;

			if (releasing)
			{
				Show(double.PositiveInfinity);
			}
		}
	}

	private PredictionScope PredictionScope => field ??= new PredictionScope(
		x => _session.Registry.IndexOfAsset(AssetKind.Effect, x) >= 0,
		x => _session.Registry.IndexOfAsset(AssetKind.Ability, x),
		_session.Clock.TickRate);

	private int MaxHistoryTicks => (int)Math.Ceiling(_session.Clock.TicksIn(NetworkSession.MaxInputLead));

	// The entities this client predicts, made as the first one is bound or spawned.
	private PredictionTimeline Timeline
	{
		get
		{
			if (_timeline is null)
			{
				int capacity = PredictionHistoryTicks > 0 ? PredictionHistoryTicks : MaxHistoryTicks;
				_timeline = new PredictionTimeline(capacity, _session.Clock.FixedDeltaTime, _input);
				_timeline.EnteredLimbo += x => Listeners.Raise(EnteredLimbo, x);
				_timeline.LeftLimbo += x => Listeners.Raise(LeftLimbo, x);
			}

			return _timeline;
		}
	}

	internal ReplicationClient(NetworkSession session)
	{
		_session = session;
		_input = new ClientInput(MaxHistoryTicks, session.TagsManager);
		_resolve = id => _mirrors.GetValueOrDefault(id)?.Entity;
		_presenter = new MirrorPresenter(this);
		InterpolationDelay = new InterpolationDelay(session.Clock);
		_dataWriter = new RunDataWriter(session.Registry);
	}

	/// <summary>
	/// Finds the entity the server knows by an id.
	/// </summary>
	/// <param name="id">The id.</param>
	/// <returns>The entity, or <see langword="null"/> if this client has none by that id.</returns>
	public IForgeEntity? Find(NetworkEntityId id)
	{
		return _mirrors.GetValueOrDefault(id)?.Entity;
	}

	/// <summary>
	/// Gets the body states the server sent for an entity, to show it between them.
	/// </summary>
	/// <param name="entity">The entity.</param>
	/// <returns>The body, or <see langword="null"/> if the entity isn't replicated to this client or has no body.
	/// </returns>
	public RemoteBody? BodyOf(IForgeEntity entity)
	{
		return _byEntity.TryGetValue(entity, out Mirror? mirror) && mirror.Body.Count > 0 ? mirror.Body : null;
	}

	/// <summary>
	/// Gets the peer whose player an entity is, as the server said.
	/// </summary>
	/// <param name="entity">The entity.</param>
	/// <returns>The owner, or <see cref="PeerId.None"/> for the world's or an entity that isn't replicated here.
	/// </returns>
	public PeerId OwnerOf(IForgeEntity entity)
	{
		return _byEntity.TryGetValue(entity, out Mirror? mirror) ? mirror.Owner : PeerId.None;
	}

	/// <summary>
	/// Binds an entity placed in the scene, which the server replicates under the id every machine gives it: its
	/// <see cref="IForgeEntity.NetworkId"/>. It's torn down and emptied, to hold only what the server sends.
	/// </summary>
	/// <param name="entity">The entity, with its id set.</param>
	/// <exception cref="ArgumentException">Thrown when the entity has no id or the id is bound already.</exception>
	public void BindPlaced(IForgeEntity entity)
	{
		if (!entity.NetworkId.IsValid)
		{
			throw new ArgumentException("Give the entity its network id before binding it.", nameof(entity));
		}

		if (_mirrors.ContainsKey(entity.NetworkId))
		{
			throw new ArgumentException($"{entity.NetworkId} is bound already.", nameof(entity));
		}

		Bind(entity, PeerId.None, placed: true);
	}

	/// <summary>
	/// Applies the packets held for <see cref="HoldsUntilShown"/> whose tick the shown tick has reached, in the order
	/// they arrived. Call it as the shown tick moves, after placing the bodies at it, so what it sets off happens where
	/// the bodies are shown. An entity it spawns is raised through <see cref="Spawned"/> as it's bound, before its
	/// graphs run, to be placed there too.
	/// </summary>
	/// <remarks>
	/// A held packet was acknowledged as it arrived, so the server won't send it again. An exception from what an entry
	/// sets off, a cue handler or a graph's node, leaves the rest of that entity's entry unapplied and every other
	/// entry applied, and a despawn still takes its entity away. The first exception comes out once every packet
	/// reached is applied.
	/// </remarks>
	/// <param name="tick">The server tick shown now.</param>
	public void Show(double tick)
	{
		ExceptionDispatchInfo? failure = null;

		while (_held.Count > 0 && _held.Peek().Tick <= tick)
		{
			HeldPacket packet = _held.Dequeue();

			foreach (int start in packet.Entries)
			{
				_heldReader.Reset(packet.Data.AsMemory(start));
				var id = new NetworkEntityId(ReplicationCodec.ReadEntityId(_heldReader));

				if (_mirrors.GetValueOrDefault(id)?.Prediction is not null)
				{
					continue;
				}

				try
				{
					ReadEntry(_heldReader, id, packet.Tick, previousTick: -1, bodies: false, state: true);
				}
				catch (Exception exception)
				{
					failure ??= ExceptionDispatchInfo.Capture(exception);
				}
			}

			_shownTick = packet.Tick;
			ExceptionDispatchInfo? following = FollowEffects();
			failure ??= following;
		}

		// The tick asked for, or the last one shown as holding is turned off, which asks for every tick.
		double shown = double.IsPositiveInfinity(tick) ? _shownTick : tick;
		ExceptionDispatchInfo? expiry = ExpirePredictedCues(shown);
		ExpireMirroredShots(shown);
		(failure ?? expiry)?.Throw();
	}

	/// <summary>
	/// Advances every entity this client predicts through a tick, ahead of the server, and records how the tick left
	/// them. Every one begins the tick before any advances, so one reading another's input sees this tick's frame. Call
	/// it once per tick the client's clock simulates, after the input frames for the tick are submitted, then send them
	/// for the tick.
	/// </summary>
	/// <remarks>
	/// <para>Ticks the clock skipped since the last call run first, with the input held and no presses or releases, as
	/// the server runs a tick whose input never arrived.</para>
	/// <para>Before the clock sync's first estimate nothing is predicted: the client's clock is still at the server's
	/// tick, so the input it sends arrives after the server ran it. The entities follow the server meanwhile, run with
	/// what was last held up to each state packet's tick.</para>
	/// </remarks>
	/// <param name="tick">The tick to simulate.</param>
	/// <param name="fixedDeltaTime">The length of the fixed step, in seconds.</param>
	public void Predict(long tick, double fixedDeltaTime)
	{
		if (!_session.ClockSync.HasEstimate || _timeline?.NewestTick is not long newest)
		{
			return;
		}

		// One the clock already passed by more than the timeline holds starts over.
		long next = newest + 1 <= tick - _timeline.Capacity ? tick : newest + 1;

		ExceptionDispatchInfo? failure = null;

		// A tick that can't be recorded keeps the ones after it from running, and the next call begins with it.
		try
		{
			for (long held = next; held < tick; held++)
			{
				ExceptionDispatchInfo? holding = _timeline.TickHeld(held, fixedDeltaTime);
				failure ??= holding;
			}

			if (next <= tick)
			{
				ExceptionDispatchInfo? ticking = _timeline.Tick(tick, fixedDeltaTime);
				failure ??= ticking;
			}
		}
		catch (Exception exception)
		{
			failure ??= ExceptionDispatchInfo.Capture(exception);
		}

		try
		{
			ReleaseUnreachable(ref failure);
		}
		catch (Exception exception)
		{
			failure ??= ExceptionDispatchInfo.Capture(exception);
		}

		failure?.Throw();
	}

	/// <summary>
	/// Gives the key of a spawn a graph's node is making on this client, for a graph of an entity this client
	/// predicts: the key the server gives the spawn it makes in the same tick, which binds the entity this client made
	/// ahead of it (<see cref="PredictSpawn"/>).
	/// </summary>
	/// <remarks>
	/// Ask once per spawn, as the node makes it, whether it makes a networked entity or something only this machine
	/// shows: each spawn a node makes in a tick takes the next key, and a correction running the tick again numbers
	/// them as they were, so what it makes again is found by its key (<see cref="FindSpawn"/>).
	/// </remarks>
	/// <param name="graphContext">The context of the graph making the spawn.</param>
	/// <param name="node">The index of the node making it, its <see cref="Node.Index"/>.</param>
	/// <returns>The key, or <see langword="null"/> for a graph this client doesn't predict, such as a mirror's copy of
	/// the server's, one of an entity the server hasn't bound yet, or one that runs before the entity's first tick.
	/// </returns>
	public SpawnKey? KeySpawn(GraphContext graphContext, int node)
	{
		return !graphContext.IsRemote
			&& graphContext.TryGetActivationContext(out AbilityBehaviorContext? context)
			&& context.Owner.Abilities.IsPredicted
			&& context.Owner.NetworkId.IsValid
				? _spawnKeys.Next(context, node)
				: null;
	}

	/// <summary>
	/// Finds the entity this client spawned ahead of the server under a key. A correction that runs again the tick the
	/// spawn was made in, having rolled back to before it, brings it back here as it was made, instead of the host
	/// making another: it joins the timeline again as the tick is recorded. One the server's packets reached the tick
	/// of without spawning it is found, and stays in limbo.
	/// </summary>
	/// <param name="key">The key <see cref="KeySpawn"/> gave the spawn.</param>
	/// <returns>The entity, or <see langword="null"/> when this client made none under the key.</returns>
	public IForgeEntity? FindSpawn(SpawnKey key)
	{
		return _timeline?.Remake(key, keptOut: key.Tick <= LastServerTick)?.Entity;
	}

	/// <summary>
	/// Takes an entity this client just spawned ahead of the server into its timeline, predicted, from the tick a
	/// graph's node made it in: it advances with the entities this client predicts from the next tick on, and the
	/// server's spawn of it, arriving with its key, binds it. Call it while the node runs, after the entity is made and
	/// before its setup runs, so its setup runs as a predicted entity's.
	/// </summary>
	/// <remarks>
	/// <para>A spawn the server's packets reach the tick of without the server spawning it was never made there: it
	/// goes to limbo (<see cref="EnteredLimbo"/>), where the server's spawn of it, arriving late, finds it and brings
	/// it back, and it's handed to <see cref="IReplicationHost.Despawn"/> once no correction can reach that tick.
	/// </para>
	/// <para>Give the entity its own random, seeded with <see cref="SpawnKey.SeedFor"/>, as the server's must be, so
	/// its setup and its ticks roll the same on both machines.</para>
	/// </remarks>
	/// <param name="entity">The entity, made under the key.</param>
	/// <param name="key">The key <see cref="KeySpawn"/> gave the spawn.</param>
	/// <param name="bind">Gives the entity the id of the server's spawn as it arrives, for its
	/// <see cref="IForgeEntity.NetworkId"/> to return.</param>
	/// <returns><see langword="false"/> when the server already despawned the entity of this key, which a correction
	/// running the tick again doesn't make again: the host frees what it made.</returns>
	public bool PredictSpawn(IForgeEntity entity, SpawnKey key, Action<NetworkEntityId> bind)
	{
		if (_ended.Contains(key))
		{
			return false;
		}

		var prediction = new Prediction(
			entity,
			entity.Attributes.Count(),
			Timeline.Capacity,
			Timeline.FixedDeltaTime,
			key)
		{
			Bind = bind,
		};

		MarkPredicted(entity, predicted: true);
		entity.EffectsManager.Spawn = new PredictedSpawn(_session.LocalPeer, key);

		if (_correcting.Count > 0)
		{
			BeginCorrecting(prediction);
		}

		Timeline.Join(prediction, key.Tick);
		return true;
	}

	/// <summary>
	/// Takes an entity this client predicts out of its timeline, as when its graph frees it: it goes to limbo as the
	/// tick is recorded (<see cref="EnteredLimbo"/>), and a correction rolling back to a tick it was in brings it back.
	/// The server's despawn of it hands it to <see cref="IReplicationHost.Despawn"/>.
	/// </summary>
	/// <param name="entity">The entity.</param>
	/// <returns><see langword="false"/> for an entity this client doesn't predict, which the host frees as it would.
	/// </returns>
	public bool PredictDespawn(IForgeEntity entity)
	{
		if (_timeline?.Members.Find(x => ReferenceEquals(x.Entity, entity)) is not Prediction prediction)
		{
			return false;
		}

		_timeline.Leave(prediction);
		return true;
	}

	/// <summary>
	/// Lets go for good of an entity this client predicts that the host took away itself rather than through
	/// <see cref="PredictDespawn"/>, as when a node it lives under is freed: it leaves the timeline, a correction
	/// running the tick it was made in doesn't make it again, and it isn't handed to
	/// <see cref="IReplicationHost.Despawn"/>. What the server still sends of it finds nothing here.
	/// </summary>
	/// <param name="entity">The entity.</param>
	/// <returns><see langword="false"/> for an entity this client doesn't predict.</returns>
	public bool ForgetPredicted(IForgeEntity entity)
	{
		// A bound one may not have joined the timeline yet, as when its setup frees it as it spawns.
		Prediction? prediction = _byEntity.TryGetValue(entity, out Mirror? mirror)
			? mirror.Prediction
			: _timeline?.Members.Find(x => ReferenceEquals(x.Entity, entity));

		if (prediction is null)
		{
			return false;
		}

		if (prediction.Key is SpawnKey key)
		{
			_ended.Add(key);
		}

		if (mirror is not null)
		{
			// A copy of its spawn still on its way makes nothing, until the server's despawn of it.
			_forgotten.Add(entity.NetworkId);
			Unbind(mirror, despawn: false);
		}
		else
		{
			_timeline!.Remove(prediction);
			MarkPredicted(entity, predicted: false);
		}

		return true;
	}

	/// <summary>
	/// Lets go of every entity: the ones the server spawned are handed to the host to take away, and the placed ones
	/// are unbound and left as they are. For leaving a session.
	/// </summary>
	public void Clear()
	{
		InterpolationDelay.Clear();

		ExceptionDispatchInfo? failure = null;

		foreach (Mirror mirror in new List<Mirror>(_mirrors.Values))
		{
			Attempt(() => Unbind(mirror, despawn: !mirror.Placed), ref failure);
		}

		// What this client spawned that the server's spawn never bound goes too.
		foreach (Prediction prediction in _timeline?.Members.ToArray() ?? [])
		{
			Attempt(() => _timeline!.Shelve(prediction), ref failure);
			Release(prediction, ref failure);
		}

		_spawnKeys.ForgetAfter(long.MinValue);

		_timeline = null;
		_input.Clear();
		_unjoined.Clear();
		_rejoining.Clear();
		_ended.Clear();
		_forgotten.Clear();
		_predictedCues.Clear();
		LastServerTick = -1;
		LastSequence = 0;
		_held.Clear();
		_pendingBodies.Clear();
		_shownTick = -1;
		_ackMask = 0;
		_ackPending = false;
		failure?.Throw();
	}

	internal void Receive(BitReader reader, double? serverTickNow = null)
	{
		ulong sequence = reader.ReadVarUInt();

		if (sequence is 0 or > uint.MaxValue)
		{
			throw new MalformedPacketException($"{sequence} is not a packet sequence.");
		}

		PacketsReceived++;

		if (sequence <= LastSequence)
		{
			PacketsLate++;
			return;
		}

		long tick = reader.ReadVarInt();

		if (tick < 0)
		{
			throw new MalformedPacketException($"{tick} is not a server tick.");
		}

		long previousTick = LastServerTick;
		List<int>? entries = HoldsUntilShown ? [] : null;
		_toReconcile.Clear();
		ReadEntries(reader, tick, previousTick, bodies: true, state: !HoldsUntilShown, entries);

		// Only a packet read to its end counts: one that isn't is never acknowledged, so the server sends it all again.
		LastServerTick = Math.Max(LastServerTick, tick);
		InterpolationDelay.NoteArrival((uint)sequence, tick, serverTickNow);
		Acknowledge((uint)sequence);

		// The packet is acknowledged, so a correction that throws costs nothing else of it.
		ExceptionDispatchInfo? failure = null;

		if (_timeline is PredictionTimeline timeline)
		{
			try
			{
				ShelveUnconfirmed(tick);
			}
			catch (Exception exception)
			{
				failure ??= ExceptionDispatchInfo.Capture(exception);
			}

			try
			{
				// One newer than the timeline simulated, the client's clock being behind, is run up to first.
				for (long behind = (timeline.NewestTick ?? tick) + 1; behind <= tick; behind++)
				{
					ExceptionDispatchInfo? holding = timeline.TickHeld(behind, timeline.FixedDeltaTime);
					failure ??= holding;
				}

				Reconcile(tick);
			}
			catch (Exception exception)
			{
				failure ??= ExceptionDispatchInfo.Capture(exception);
			}
		}

		if (entries is not null)
		{
			_held.Enqueue(new HeldPacket(tick, reader.CopyData(), entries));
		}
		else
		{
			_shownTick = tick;
			ExceptionDispatchInfo? following = FollowEffects();
			ExceptionDispatchInfo? expiry = ExpirePredictedCues(tick);
			ExpireMirroredShots(tick);
			failure ??= following ?? expiry;
		}

		failure?.Throw();
	}

	// Keeps what was sent for a tick, for the entities that join behind it.
	internal void NoteSent(IReadOnlyList<InputCommand> commands)
	{
		_input.NoteSent(commands);
	}

	internal bool TryWriteAck(BitWriter writer)
	{
		if (!_ackPending)
		{
			return false;
		}

		_ackPending = false;
		new StateAckMessage(LastSequence, _ackMask).Write(writer);
		return true;
	}

	private static bool? ReadInhibited(BitReader reader)
	{
		return reader.ReadBool() ? reader.ReadBool() : null;
	}

	private static bool IsPredictedHere(IForgeEntity? entity)
	{
		return entity?.EffectsManager.IsPredicted == true;
	}

	// What the effect's flat modifiers would change on the target as this client holds it, for its cues' magnitudes.
	// An instant effect clamps after each modifier, as it executes them; one that lasts sums them and clamps once, as
	// the attribute does its modifiers.
	private static AttributeChangeSet PredictedChanges(in EffectEvaluatedData evaluated, bool instant)
	{
		var values = new Dictionary<EntityAttribute, int>();

		foreach (ModifierEvaluatedData modifier in evaluated.ModifiersEvaluatedData)
		{
			if (modifier.ModifierOperation != ModifierOperation.FlatBonus)
			{
				continue;
			}

			EntityAttribute attribute = modifier.Attribute;
			int value = values.TryGetValue(attribute, out int changed) ? changed : attribute.CurrentValue;
			value += (int)modifier.Magnitude;
			values[attribute] = instant ? Math.Clamp(value, attribute.Min, attribute.Max) : value;
		}

		var changes = new AttributeChangeSet();

		foreach (KeyValuePair<EntityAttribute, int> value in values)
		{
			int clamped = Math.Clamp(value.Value, value.Key.Min, value.Key.Max);
			changes.Record(value.Key, clamped - value.Key.CurrentValue);
		}

		return changes;
	}

	private static void ReadAttributes(BitReader reader, Mirror? mirror, PeerId localPeer)
	{
		int count = ReplicationCodec.ReadCount(reader);

		for (int i = 0; i < count; i++)
		{
			int index = ReplicationCodec.ReadCount(reader, int.MaxValue);
			int value = ReplicationCodec.ReadInt(reader);
			bool range = reader.ReadBool();
			int? min = null;
			int? max = null;

			if (range)
			{
				min = ReplicationCodec.ReadInt(reader);
				max = ReplicationCodec.ReadInt(reader);

				if (min > max)
				{
					throw new MalformedPacketException($"{min} to {max} is not an attribute's range.");
				}
			}

			int? baseValue = reader.ReadBool() ? ReplicationCodec.ReadInt(reader) : null;

			if (mirror is null || index >= mirror.Attributes.Length)
			{
				continue;
			}

			if (mirror.Prediction is Prediction prediction)
			{
				Prediction.ServerAttribute known = prediction.Attributes[index]
					?? new Prediction.ServerAttribute(
						value,
						mirror.Attributes[index].BaseValue,
						int.MinValue,
						int.MaxValue);
				prediction.Attributes[index] = new Prediction.ServerAttribute(
					value,
					baseValue ?? known.BaseValue,
					min ?? (known.Min == int.MinValue ? mirror.Attributes[index].Min : known.Min),
					max ?? (known.Max == int.MaxValue ? mirror.Attributes[index].Max : known.Max));
				continue;
			}

			EntityAttribute attribute = mirror.Attributes[index];
			attribute.Mirror(
				value,
				min ?? attribute.Min,
				max ?? attribute.Max,
				baseValue ?? (mirror.Owner == localPeer ? attribute.BaseValue : value));
		}
	}

	// The oldest tick the timeline can go back to: one it holds, and not before a spawn of the server's joined it,
	// which nothing on this client makes again.
	private static long? Floor(PredictionTimeline timeline)
	{
		long? floor = timeline.OldestTick;

		foreach (Prediction prediction in timeline.Members)
		{
			if (prediction.Key is null && prediction.JoinTick > floor)
			{
				floor = prediction.JoinTick;
			}
		}

		return floor;
	}

	// Takes a step of a correction, which goes on with the next even if a handler of the user's throws in it. The first
	// exception is kept.
	private static void Attempt(Action step, ref ExceptionDispatchInfo? failure)
	{
		try
		{
			step();
		}
		catch (Exception exception)
		{
			failure ??= ExceptionDispatchInfo.Capture(exception);
		}
	}

	// With its effects as the server has them, what a value still lacks or has too much of comes from what this client
	// can't tell, as an effect it doesn't hear of, and is kept as it is until the server says otherwise.
	private static void SettleValues(Mirror mirror, ref ExceptionDispatchInfo? failure)
	{
		// An effect can work one attribute's modifier out from another, so each round can put others off, one further
		// along at a time.
		for (int round = 0; round < mirror.Attributes.Length; round++)
		{
			bool settled = true;

			for (int i = 0; i < mirror.Attributes.Length; i++)
			{
				if (mirror.Prediction!.Attributes[i] is Prediction.ServerAttribute server
					&& mirror.Attributes[i].CurrentValue != server.CurrentValue)
				{
					EntityAttribute attribute = mirror.Attributes[i];
					Attempt(() => attribute.TakeServerValue(server.CurrentValue), ref failure);
					settled = false;
				}
			}

			if (settled)
			{
				return;
			}
		}
	}

	private static void SettleRuns(
		List<Prediction> members,
		long tick,
		ref ExceptionDispatchInfo? failure)
	{
		foreach (Prediction prediction in members)
		{
			prediction.SettleRuns(tick, ref failure);
		}
	}

	// The tick to check one of the server's changes at, or null for one checked before, one another took the place of
	// by the oldest tick to go back to, or one after a tick the entity wasn't in.
	private static long? CheckedAt<T>(
		Prediction prediction,
		ServerChanges<T> changes,
		int index,
		long floor,
		long tick)
		where T : class
	{
		long at = Math.Max(Math.Max(changes[index].After, prediction.JoinTick), floor);

		return changes[index].After < prediction.ChangesCheckFrom
			|| (index + 1 < changes.Count && changes[index + 1].After <= at)
			|| at > tick
			|| !prediction.WasIn(at)
				? null
				: at;
	}

	private static SpawnKey ReadSpawnKey(BitReader reader, long tick)
	{
		var spawner = new NetworkEntityId(ReplicationCodec.ReadEntityId(reader));
		ulong ago = reader.ReadVarUInt();

		if (ago > (ulong)tick)
		{
			throw new MalformedPacketException($"A spawn {ago} ticks before tick {tick} is not a spawn's tick.");
		}

		uint ability = reader.ReadUInt32();
		int node = ReplicationCodec.ReadCount(reader, int.MaxValue);
		return new SpawnKey(spawner, tick - (long)ago, ability, node, ReplicationCodec.ReadCount(reader, int.MaxValue));
	}

	private static GrantKey? ReadGrantKey(BitReader reader, long tick)
	{
		if (!reader.ReadBool())
		{
			return null;
		}

		long granted = reader.ReadBool() ? -1 : tick - reader.ReadVarInt();
		return new GrantKey(granted, ReplicationCodec.ReadCount(reader, int.MaxValue));
	}

	private void ReadRanInput(BitReader reader, Prediction? prediction, long tick)
	{
		bool isGiven = reader.ReadBool();

		if (prediction is not null)
		{
			_input.IsGiven = isGiven;
		}

		if (!reader.ReadBool())
		{
			return;
		}

		int count = ReplicationCodec.ReadCount(reader);

		for (int i = 0; i < count; i++)
		{
			long last = tick - ReplicationCodec.ReadUInt(reader);
			long first = last - ReplicationCodec.ReadUInt(reader);
			InputFrame frame = InputCodec.ReadFrame(reader, default, InputActionSet.MaxVectors);
			int eventCount = ReplicationCodec.ReadCount(reader);

			for (int j = 0; j < eventCount; j++)
			{
				uint index = ReplicationCodec.ReadUInt(reader);

				if (index <= ushort.MaxValue
					&& InputCommand.TryGetEvent(_session.TagsManager, (ushort)index, out Tag eventTag))
				{
					frame = frame.WithEvent(eventTag);
				}
			}

			prediction?.NoteRan(new RanInput(first, last, frame));
		}
	}

	private void MarkPredicted(IForgeEntity entity, bool predicted)
	{
		// The server numbers the abilities of each entity by themselves, and a game can use one here for another later.
		foreach (AbilityHandle handle in entity.Abilities.GrantOrder)
		{
			handle.Ability!.ServerNumber = 0;
		}

		entity.Abilities.IsPredicted = predicted;
		entity.Abilities.Shown = predicted ? _timeline!.Shown : null;
		entity.Abilities.Predictor = predicted ? _session.LocalPeer : PeerId.None;
		entity.Abilities.DataWriter = _dataWriter;
		entity.EffectsManager.IsPredicted = predicted;
		entity.EffectsManager.EnterSession(DefaultEffectVisibility);

		if (!predicted)
		{
			entity.Abilities.BeginSetup();
		}
	}

	private void ReadBody(BitReader reader, Mirror? mirror, RemoteBody? body, long tick, long previousTick)
	{
		bool leftOut = reader.ReadBool();

		if (!reader.ReadBool())
		{
			body?.Clear();

			if (mirror?.Prediction is Prediction gone)
			{
				gone.HasBody = false;
			}

			return;
		}

		QuantizedBody quantized = BodyCodec.Read(reader, _session.BodyPrecision);

		if (mirror?.Prediction is Prediction prediction)
		{
			prediction.Body = quantized;
			prediction.HasBody = true;
			return;
		}

		if (body is null)
		{
			return;
		}

		BodyState state = BodyCodec.Dequantize(quantized, _session.BodyPrecision);

		// A body missing from the packet before this one hadn't changed by then, unless the budget left it out, so it
		// moved only after it: held there, it isn't shown drifting from where it last stood all the way from when it
		// stopped.
		if (!leftOut && body.Latest is BodyState held && body.LatestTick < previousTick)
		{
			body.Add(previousTick, held);
		}

		body.Add(tick, state);
	}

	// Records a sequence newer than any read before for the next acknowledgement.
	private void Acknowledge(uint sequence)
	{
		uint shift = sequence - LastSequence;
		uint mask = shift < 32 ? _ackMask << (int)shift : 0;

		if (LastSequence != 0 && shift <= 32)
		{
			mask |= 1u << (int)(shift - 1);
		}

		_ackMask = mask;
		LastSequence = sequence;
		_ackPending = true;
	}

	// A packet's entries, read for their bodies, the rest of their state, or both: a held packet is read for its bodies
	// as it arrives, noting where each entry starts, and for the rest once it's shown. Entries are byte aligned.
	private void ReadEntries(
		BitReader reader,
		long tick,
		long previousTick,
		bool bodies,
		bool state,
		List<int>? entries = null)
	{
		while (true)
		{
			int start = reader.BitPosition >> 3;
			uint id = ReplicationCodec.ReadEntityId(reader);

			if (id == 0)
			{
				break;
			}

			// An entry taken whole as it arrives isn't read again when it's shown: by then, a despawn it was followed
			// by may have taken its entity, which its spawn would make again.
			if (!ReadEntry(reader, new NetworkEntityId(id), tick, previousTick, bodies, state))
			{
				entries?.Add(start);
			}
		}
	}

	// Returns whether the entry's state was applied.
	private bool ReadEntry(BitReader reader, NetworkEntityId id, long tick, long previousTick, bool bodies, bool state)
	{
		var kind = (EntryKind)reader.ReadBits(2);
		_mirrors.TryGetValue(id, out Mirror? mirror);

		// An entity this client predicts takes the server's word as it arrives, checked against the tick it's of rather
		// than shown behind it.
		state |= bodies && mirror?.Prediction is not null;

		switch (kind)
		{
			case EntryKind.Despawn:
				Mirror? going = state ? mirror : null;

				// What it did as it went shows before it goes, and it goes even if showing that fails.
				try
				{
					if (reader.ReadBool())
					{
						ReadEvents(reader, going, _session.TagsManager.NetIndexCount, tick);
					}

					if (reader.ReadBool())
					{
						ReadGraphs(reader, going, tick);
					}
				}
				finally
				{
					if (state)
					{
						_pendingBodies.Remove(id);
						_forgotten.Remove(id);

						if (mirror is not null)
						{
							Unbind(mirror, despawn: true);
						}
					}
				}

				reader.Align();
				return state;

			case EntryKind.Spawn:
				SpawnFields fields = ReadSpawnFields(reader, tick);

				if (state || (bodies && Owns(fields)))
				{
					mirror = Spawn(fields, id, mirror);
					state = true;
				}
				else if (!fields.Placed && mirror is null && !_pendingBodies.ContainsKey(id))
				{
					// Its bodies arrive before the spawn is shown, and wait for it.
					_pendingBodies[id] = new RemoteBody();
				}

				break;

			case EntryKind.State:
				break;

			default:
				throw new MalformedPacketException($"{kind} is not an entry kind.");
		}

		RemoteBody? body = !bodies || mirror?.Prediction is not null
			? null
			: mirror?.Body ?? _pendingBodies.GetValueOrDefault(id);
		ReadState(reader, state ? mirror : null, body, tick, previousTick);
		reader.Align();
		return state;
	}

	// Whether a spawn is of an entity this client predicts: one the server spawned for this client's peer.
	private bool Owns(SpawnFields fields)
	{
		return !fields.Placed && fields.Owner == (ulong)_session.LocalPeer.Value;
	}

	private SpawnFields ReadSpawnFields(BitReader reader, long tick)
	{
		bool placed = reader.ReadBool();
		int sceneIndex = -1;

		if (!placed)
		{
			sceneIndex = (int)reader.ReadBits(_session.Registry.BitsFor(AssetKind.Scene));

			if (sceneIndex >= _session.Registry.Count(AssetKind.Scene))
			{
				throw new MalformedPacketException($"The registry has no scene {sceneIndex}.");
			}
		}

		ulong owner = reader.ReadVarUInt();
		int attributeCount = ReplicationCodec.ReadCount(reader, int.MaxValue);

		if (owner > int.MaxValue)
		{
			throw new MalformedPacketException($"{owner} is not a peer id.");
		}

		BodyState? body = reader.ReadBool() ? BodyCodec.ReadExact(reader) : null;
		SpawnKey? key = reader.ReadBool() ? ReadSpawnKey(reader, tick) : null;
		var fields = new SpawnFields(placed, sceneIndex, owner, attributeCount, body, key, tick);

		if (key is not null || !Owns(fields))
		{
			return fields;
		}

		// How many ticks the server's has run: this client's starts that far back, as far as the timeline can go.
		ulong age = Math.Min(reader.ReadVarUInt(), (ulong)Timeline.Capacity);
		return fields with { StartTick = Math.Max(tick - (long)age, 0) };
	}

	private Mirror? Spawn(SpawnFields fields, NetworkEntityId id, Mirror? mirror)
	{
		bool placed = fields.Placed;
		int sceneIndex = fields.SceneIndex;
		ulong owner = fields.Owner;
		int attributeCount = fields.AttributeCount;

		if (mirror is not null)
		{
			// Placed and bound before the server said whose it is, or spawned already, from an earlier copy of the
			// spawn.
			mirror.Owner = new PeerId((int)owner);
			return mirror;
		}

		// A placed entity this machine doesn't have, or one its host took away: its state is skipped until it's
		// despawned.
		if (placed || _forgotten.Contains(id))
		{
			return null;
		}

		// One this client made ahead of the server is bound, rather than made again.
		Prediction? made = Owns(fields) && fields.Key is SpawnKey key
			? _timeline?.Members.Find(x => x.Key == key && !x.IsBound)
			: null;
		made?.Bind?.Invoke(id);

		IForgeEntity? entity = made?.Entity ?? (Owns(fields)
			? Host?.SpawnPredicted(id, sceneIndex, new PeerId((int)owner), fields.Body, fields.Key)
			: Host?.Spawn(id, sceneIndex, new PeerId((int)owner)));

		if (entity is null || entity.NetworkId != id || _byEntity.ContainsKey(entity))
		{
			SpawnsRefused++;
			_pendingBodies.Remove(id);
			return null;
		}

		_pendingBodies.Remove(id, out RemoteBody? pending);
		mirror = Bind(entity, new PeerId((int)owner), placed: false, pending, made, fields.Key, fields.StartTick);

		if (made is not null)
		{
			made.IsBound = true;

			// One the timeline no longer makes comes back from the tick it was made in.
			if (made.Unconfirmed)
			{
				_rejoining.Add(made);
			}
		}
		else
		{
			Listeners.Raise(Spawned, entity);
		}

		if (mirror.Attributes.Length != attributeCount)
		{
			Validation.Fail(
				$"The server's {id} has {attributeCount} attributes and this machine's copy has " +
				$"{mirror.Attributes.Length}: the two don't play the same scene. Its attributes won't follow.");
		}

		return mirror;
	}

	private void ReadState(BitReader reader, Mirror? mirror, RemoteBody? body, long tick, long previousTick)
	{
		int tagCount = _session.TagsManager.NetIndexCount;

		if (reader.ReadBool())
		{
			ReadAttributes(reader, mirror, _session.LocalPeer);
		}

		if (reader.ReadBool())
		{
			_added.Clear();
			_removed.Clear();
			int added = ReplicationCodec.ReadCount(reader);

			for (int i = 0; i < added; i++)
			{
				_added.Add(TagAt(ReplicationCodec.ReadTagIndex(reader, tagCount)));
			}

			int removed = ReplicationCodec.ReadCount(reader);

			for (int i = 0; i < removed; i++)
			{
				_removed.Add(TagAt(ReplicationCodec.ReadTagIndex(reader, tagCount)));
			}

			if (mirror?.Prediction is Prediction predicted)
			{
				predicted.Tags.UnionWith(_added);
				predicted.Tags.ExceptWith(_removed);
			}
			else
			{
				mirror?.Entity.Tags.MirrorTags(_added, _removed);
			}
		}

		if (reader.ReadBool())
		{
			int changes = ReplicationCodec.ReadCount(reader);

			for (int i = 0; i < changes; i++)
			{
				long after = tick - reader.ReadVarInt();
				int blocked = ReplicationCodec.ReadCount(reader);
				var tags = new HashSet<Tag>();

				for (int j = 0; j < blocked; j++)
				{
					tags.Add(TagAt(ReplicationCodec.ReadTagIndex(reader, tagCount)));
				}

				if (mirror?.Prediction is Prediction blockedFor)
				{
					blockedFor.NoteBlocked(new ServerChanges<HashSet<Tag>>.Change(after, tags));
				}
			}
		}

		if (reader.ReadBool())
		{
			ReadAbilities(reader, mirror?.Prediction, tick);
		}

		if (mirror?.Prediction is Prediction told)
		{
			told.StateTick = tick;
		}

		if (reader.ReadBool())
		{
			ReadCues(reader, mirror, tagCount);
		}

		if (reader.ReadBool())
		{
			ReadEvents(reader, mirror, tagCount, tick);
		}

		if (reader.ReadBool())
		{
			ReadEffects(reader, mirror, tagCount, tick);
		}

		if (reader.ReadBool())
		{
			ReadGraphs(reader, mirror, tick);
		}

		if (reader.ReadBool())
		{
			ReadRuns(reader, mirror?.Prediction, tick);
		}

		if (reader.ReadBool())
		{
			ReadBody(reader, mirror, body, tick, previousTick);
		}

		if (!reader.ReadBool())
		{
			return;
		}

		ReadRanInput(reader, mirror?.Prediction, tick);

		if (!reader.ReadBool())
		{
			return;
		}

		ulong checksum = reader.ReadBits(64);

		if (mirror?.Prediction is Prediction prediction)
		{
			prediction.Checksum = checksum;
			_toReconcile.Add(prediction);

			// The server has one the timeline no longer makes: it comes back from the tick it was made in.
			if (prediction.Unconfirmed && !_rejoining.Contains(prediction))
			{
				_rejoining.Add(prediction);
			}
		}
	}

	private void ReadAbilities(BitReader reader, Prediction? prediction, long tick)
	{
		int changes = ReplicationCodec.ReadCount(reader);
		uint first = ReplicationCodec.ReadUInt(reader);
		uint heard = prediction?.AbilityChangesHeard ?? uint.MaxValue;
		List<AbilityState> abilities = prediction?.AbilityChanges is { Count: > 0 } known ? [.. known[^1].Value] : [];

		for (uint i = 0; i < changes; i++)
		{
			long after = tick - reader.ReadVarInt();
			bool follows = reader.ReadBool();

			// One heard of before is read only to get past it.
			bool isNews = first + i >= heard;

			if (isNews && !follows)
			{
				abilities.Clear();
			}

			int gone = ReplicationCodec.ReadCount(reader);

			for (int j = 0; j < gone; j++)
			{
				uint number = ReplicationCodec.ReadUInt(reader);

				if (isNews)
				{
					abilities.RemoveAll(x => x.Number == number);
				}
			}

			int changed = ReplicationCodec.ReadCount(reader);

			for (int j = 0; j < changed; j++)
			{
				uint number = ReplicationCodec.ReadUInt(reader);
				int at = abilities.FindIndex(x => x.Number == number);
				AbilityState state = ReadAbility(reader, number, at < 0 ? null : abilities[at], isNews, tick);

				if (isNews && at < 0)
				{
					abilities.Add(state);
				}
				else if (isNews)
				{
					abilities[at] = state;
				}
			}

			if (isNews)
			{
				prediction!.NoteAbilities(
					first + i,
					new ServerChanges<AbilityState[]>.Change(after, [.. abilities]));
			}
		}
	}

	private AbilityState ReadAbility(BitReader reader, uint number, AbilityState? known, bool isNews, long tick)
	{
		AbilityState state = known ?? default;

		if (reader.ReadBool())
		{
			int asset = (int)reader.ReadBits(_session.Registry.BitsFor(AssetKind.Ability));

			if (asset >= _session.Registry.Count(AssetKind.Ability))
			{
				throw new MalformedPacketException($"The registry has no ability {asset}.");
			}

			uint source = ReplicationCodec.ReadEntityId(reader);
			bool isTold = reader.ReadBool();
			SpawnKey? sourceKey = source != 0 && isTold ? ReadSpawnKey(reader, tick) : null;
			GrantKey? grantKey = sourceKey is null && (source != 0 || isTold) ? ReadGrantKey(reader, tick) : null;

			// The server names a source it couldn't as it granted the ability.
			_effectOwnersStale |= isNews;
			state = new AbilityState
			{
				Number = number,
				Asset = asset,
				SourceId = source,
				HasUnnamedSource = source == 0 && isTold,
				SourceKey = sourceKey,
				GrantKey = grantKey,
			};
		}
		else if (isNews && known is null)
		{
			throw new MalformedPacketException($"A packet changes ability {number} without saying what it is.");
		}

		int level = ReplicationCodec.ReadInt(reader);
		bool isInhibited = reader.ReadBool();

		return state with
		{
			Level = level,
			IsInhibited = isInhibited,
			RunsInhibited = isInhibited && reader.ReadBool(),
			Grants = new ServerGrants(reader.ReadBool(), ReadInhibited(reader), ReadInhibited(reader)),
			Waits = reader.ReadBool(),
		};
	}

	private void ReadCues(BitReader reader, Mirror? mirror, int tagCount)
	{
		int count = ReplicationCodec.ReadCount(reader);

		for (int i = 0; i < count; i++)
		{
			ulong instance = reader.ReadVarUInt();

			if (instance is 0 or > uint.MaxValue)
			{
				throw new MalformedPacketException($"{instance} is not a cue instance.");
			}

			if (reader.ReadBool())
			{
				bool interrupted = reader.ReadBool();
				mirror?.RemoveCue((uint)instance, interrupted);
				continue;
			}

			Tag cueTag = TagAt(ReplicationCodec.ReadTagIndex(reader, tagCount));
			CueParameters? parameters = ReplicationCodec.ReadParameters(reader, _resolve);

			// A persistent cue this client showed early takes the server's as an update.
			PredictedCue? shown = mirror?.HasCue((uint)instance) == false
				? TakePredictedCue(mirror.Entity, cueTag, parameters, persistent: true)
				: null;
			mirror?.ApplyCue((uint)instance, cueTag, parameters, shown);
		}
	}

	private ProjectileData ProjectileAt(int index)
	{
		if (index >= _session.Registry.Count(AssetKind.Projectile))
		{
			throw new MalformedPacketException($"The registry has no projectile {index}.");
		}

		return _session.Registry.Get<ProjectileData>(AssetKind.Projectile, index);
	}

	private void ReadEvents(BitReader reader, Mirror? mirror, int tagCount, long tick)
	{
		int count = ReplicationCodec.ReadCount(reader);

		for (int i = 0; i < count; i++)
		{
			ulong sequence = reader.ReadVarUInt();

			if (sequence > uint.MaxValue)
			{
				throw new MalformedPacketException($"{sequence} is not an event sequence.");
			}

			if (reader.ReadBool())
			{
				ProjectileFlight flight = ReplicationCodec.ReadFlight(
					reader,
					tick,
					_session.Registry.BitsFor(AssetKind.Projectile),
					ProjectileAt,
					mirror?.Entity!);

				if (mirror is not null && sequence > mirror.LastEvent)
				{
					mirror.LastEvent = (uint)sequence;
					mirror.ShowFlight(flight);
				}

				continue;
			}

			Tag cueTag = TagAt(ReplicationCodec.ReadTagIndex(reader, tagCount));
			CueParameters? parameters = ReplicationCodec.ReadParameters(reader, _resolve);

			if (mirror is not null && sequence > mirror.LastEvent)
			{
				mirror.LastEvent = (uint)sequence;

				if (TakePredictedCue(mirror.Entity, cueTag, parameters, persistent: false) is null)
				{
					mirror.Entity.CuesManager.ExecuteCue(cueTag, mirror.Entity, parameters);
				}
			}
		}
	}

	private void ReadEffects(BitReader reader, Mirror? mirror, int tagCount, long tick)
	{
		int count = ReplicationCodec.ReadCount(reader);

		for (int i = 0; i < count; i++)
		{
			ulong instance = reader.ReadVarUInt();

			if (instance is 0 or > uint.MaxValue)
			{
				throw new MalformedPacketException($"{instance} is not an effect instance.");
			}

			if (reader.ReadBool())
			{
				bool expired = reader.ReadBool();

				if (mirror?.Prediction is Prediction gone)
				{
					gone.Effects.Remove((uint)instance);
					continue;
				}

				mirror?.RemoveEffect(
					(uint)instance,
					expired ? EffectRemovalReason.Expired : EffectRemovalReason.Removed);
				continue;
			}

			EffectData? data = null;
			EffectApplicationContext? context = null;
			bool knowsContext = false;
			long? afterTick = null;

			if (reader.ReadBool())
			{
				data = ReadEffectData(reader);
				afterTick = reader.ReadBool() ? tick - reader.ReadVarInt() : null;
				context = ReadEffectContext(reader, out knowsContext);
			}

			EffectState? state = reader.ReadBool() ? ReadEffectState(reader, tagCount, tick) : null;
			int? handovers = reader.ReadBool() ? ReplicationCodec.ReadCount(reader, int.MaxValue) : null;

			if (handovers is not null)
			{
				ReadKeptAttributes(reader);
			}

			EffectClock? clock = reader.ReadBool() ? ReadEffectClock(reader, tick) : null;
			int? executionCount = reader.ReadBool() ? ReplicationCodec.ReadCount(reader, int.MaxValue) : null;

			if (mirror?.Prediction is Prediction prediction)
			{
				KnowEffect(
					prediction,
					(uint)instance,
					data,
					context,
					knowsContext,
					afterTick,
					state,
					handovers,
					clock,
					executionCount);
			}
			else if (mirror is not null)
			{
				ApplyEffect(mirror, (uint)instance, data, context, state, executionCount, tick);
			}
		}
	}

	private EffectData ReadEffectData(BitReader reader)
	{
		NetworkAssetRegistry registry = _session.Registry;
		int index = (int)reader.ReadBits(registry.BitsFor(AssetKind.Effect));

		return registry.TryGet(AssetKind.Effect, index, out EffectData data)
			? data
			: throw new MalformedPacketException($"The registry has no effect {index}.");
	}

	// The runs the server has of the abilities this client predicts: each known from its start until the server says it
	// ended.
	private void ReadRuns(BitReader reader, Prediction? prediction, long tick)
	{
		int count = ReplicationCodec.ReadCount(reader);

		for (int i = 0; i < count; i++)
		{
			uint id = ReplicationCodec.ReadUInt(reader);
			long? endedAfter = reader.ReadBool() ? tick - reader.ReadVarInt() : null;

			if (endedAfter is null || reader.ReadBool())
			{
				var run = new Prediction.ServerRun(
					reader.ReadBool(),
					ReplicationCodec.ReadUInt(reader),
					reader.ReadBool() ? ReplicationCodec.ReadEntityId(reader) : null,
					ReplicationCodec.ReadInt(reader),
					reader.ReadFloat(),
					tick - reader.ReadVarInt(),
					RunData.Read(reader, _session.Registry));

				prediction?.StartRun(id, run);
			}

			if (endedAfter is long after)
			{
				prediction?.EndRun(id, after, tick);
			}
		}
	}

	// The custom data the effect was applied with, and whether that's known: the server can have some it can't send.
	private EffectApplicationContext? ReadEffectContext(BitReader reader, out bool isKnown)
	{
		isKnown = reader.ReadBool();

		if (!isKnown || !reader.ReadBool())
		{
			return null;
		}

		NetworkAssetRegistry registry = _session.Registry;
		int index = (int)reader.ReadBits(registry.BitsFor(AssetKind.EffectContext));

		return registry.TryGet(AssetKind.EffectContext, index, out EffectContextCodec codec)
			? codec.Read(reader)
			: throw new MalformedPacketException($"The registry has no effect context {index}.");
	}

	private EffectState ReadEffectState(BitReader reader, int tagCount, long tick)
	{
		int level = ReplicationCodec.ReadInt(reader);
		int stackCount = ReplicationCodec.ReadCount(reader, int.MaxValue);
		bool isInhibited = reader.ReadBool();
		bool isTimed = reader.ReadBool();
		float duration = isTimed ? reader.ReadFloat() : 0;
		long endTick = isTimed ? tick + reader.ReadVarInt() : 0;
		uint ownerId = ReplicationCodec.ReadEntityId(reader);
		uint sourceId = ReplicationCodec.ReadEntityId(reader);

		ReadSetByCallers(reader, tagCount, _setByCallers);
		int effectLevel = reader.ReadBool() ? ReplicationCodec.ReadInt(reader) : level;
		_keptSetByCallers.Clear();

		if (reader.ReadBool())
		{
			ReadSetByCallers(reader, tagCount, _keptSetByCallers);
		}

		return new EffectState(
			level,
			effectLevel,
			stackCount,
			isInhibited,
			duration,
			isTimed,
			endTick,
			ownerId,
			sourceId);
	}

	private EffectClock ReadEffectClock(BitReader reader, long tick)
	{
		float endEarly = ReadEarly(reader);
		long? next = reader.ReadBool() ? tick + reader.ReadVarInt() : null;
		return new EffectClock(tick, endEarly, next, next is null ? 0 : ReadEarly(reader));
	}

	private float ReadEarly(BitReader reader)
	{
		float early = reader.ReadFloat();

		return SteppedTime.IsWithinTick(early, _session.Clock.FixedDeltaTime)
			? early
			: throw new MalformedPacketException($"{early} seconds are no part of a tick.");
	}

	private void ReadKeptAttributes(BitReader reader)
	{
		int count = ReplicationCodec.ReadCount(reader);
		_keptAttributes.Clear();

		for (int i = 0; i < count; i++)
		{
			int capture = ReplicationCodec.ReadCount(reader);
			int calculationType = ReplicationCodec.ReadCount(reader);

			if (calculationType > (int)AttributeCalculationType.MagnitudeEvaluatedUpToChannel)
			{
				throw new MalformedPacketException($"{calculationType} is not a calculation of an attribute.");
			}

			_keptAttributes.Add(new KeptAttribute(
				capture,
				(AttributeCalculationType)calculationType,
				ReplicationCodec.ReadCount(reader),
				ReplicationCodec.ReadInt(reader)));
		}
	}

	private KeyValuePair<AttributeSnapshotKey, int>[] KeptAttributes(EffectData data)
	{
		AttributeCaptureDefinition[] captures = EffectEvaluatedData.SnapshotCaptures(data);

		if (_keptAttributes.Exists(x => x.Capture >= captures.Length))
		{
			throw new MalformedPacketException($"{data.Name} takes {captures.Length} snapshots of attributes.");
		}

		return
		[
			.. _keptAttributes.Select(x => KeyValuePair.Create(
				new AttributeSnapshotKey(
					captures[x.Capture].Attribute,
					captures[x.Capture].Source,
					x.CalculationType,
					x.FinalChannel),
				x.Value)),
		];
	}

	private void ReadSetByCallers(BitReader reader, int tagCount, Dictionary<Tag, float> setByCallers)
	{
		int count = ReplicationCodec.ReadCount(reader);
		setByCallers.Clear();

		for (int i = 0; i < count; i++)
		{
			Tag tag = TagAt(ReplicationCodec.ReadTagIndex(reader, tagCount));

			if (!setByCallers.TryAdd(tag, reader.ReadFloat()))
			{
				throw new MalformedPacketException($"An effect's state names {tag} twice.");
			}
		}
	}

	private void ApplyEffect(
		Mirror mirror,
		uint instance,
		EffectData? data,
		EffectApplicationContext? context,
		EffectState? state,
		int? executionCount,
		long tick)
	{
		if (!mirror.Effects.TryGetValue(instance, out MirroredEffect? effect))
		{
			if (data is EffectData effectData && state is EffectState first)
			{
				var created = new Effect(effectData, Ownership(first), first.Level);
				created.RestoreSnapshot(first.EffectLevel, [.. _setByCallers]);
				ActiveEffect active = mirror.Entity.EffectsManager.AddMirrorEffect(
					created,
					context,
					first.Level,
					first.StackCount,
					first.Duration,
					first.IsInhibited,
					RemainingDuration(first, tick),
					executionCount ?? 0);
				mirror.Effects[instance] = new MirroredEffect(active, first);
				mirror.Entity.EffectsManager.RaiseMirrorEffect(active, added: true);
			}

			return;
		}

		// The entity's teardown ended it here, and nothing the server says brings it back.
		if (!effect.Active.Handle.IsValid)
		{
			return;
		}

		if (executionCount is int count)
		{
			effect.Active.SetMirroredExecutionCount(count);
		}

		if (state is not EffectState changed || (effect.State == changed && SameSetByCallers(effect.Active.Effect)))
		{
			return;
		}

		effect.State = changed;
		ExceptionDispatchInfo? failure = effect.Active.Effect.ChangeOwnership(Ownership(changed));
		effect.Active.Effect.RestoreSnapshot(changed.EffectLevel, [.. _setByCallers]);
		effect.Active.SetMirrored(changed.Level, changed.StackCount, changed.Duration, changed.IsInhibited);
		effect.Active.RemainingDuration = RemainingDuration(changed, tick);
		mirror.Entity.EffectsManager.RaiseMirrorEffect(effect.Active, added: false);
		failure?.Throw();
	}

	private bool SameSetByCallers(Effect effect)
	{
		if (effect.DataTag.Count != _setByCallers.Count)
		{
			return false;
		}

		foreach (KeyValuePair<Tag, float> setByCaller in _setByCallers)
		{
#pragma warning disable S1244 // Copies of the same value, which match exactly or not at all.
			if (!effect.DataTag.TryGetValue(setByCaller.Key, out float value)
				|| !value.Equals(setByCaller.Value))
#pragma warning restore S1244 // Copies of the same value, which match exactly or not at all.
			{
				return false;
			}
		}

		return true;
	}

	private EffectOwnership Ownership(EffectState state)
	{
		return Ownership(state.OwnerId, state.SourceId);
	}

	private EffectOwnership Ownership(uint ownerId, uint sourceId)
	{
		return WithEntitiesHere(new EffectOwnership(null, null)
		{
			MissingOwner = new NetworkEntityId(ownerId),
			MissingSource = new NetworkEntityId(sourceId),
		});
	}

	// The same owner and source, as whatever this client has of them now. One that isn't networked stays as it is.
	private EffectOwnership WithEntitiesHere(EffectOwnership ownership)
	{
		IForgeEntity? owner = ownership.OwnerId.IsValid ? _resolve(ownership.OwnerId) : ownership.Owner;
		IForgeEntity? source = ownership.SourceId.IsValid ? _resolve(ownership.SourceId) : ownership.Source;

		return new EffectOwnership(owner, source)
		{
			MissingOwner = owner is null ? ownership.OwnerId : NetworkEntityId.None,
			MissingSource = source is null ? ownership.SourceId : NetworkEntityId.None,
			HasUnnamedSource = ownership.HasUnnamedSource,
		};
	}

	private double RemainingDuration(EffectState state, long tick)
	{
		return state.IsTimed ? Math.Max(state.EndTick - tick, 0) * _session.Clock.FixedDeltaTime : 0;
	}

	private void ReadGraphs(BitReader reader, Mirror? mirror, long tick)
	{
		int count = ReplicationCodec.ReadCount(reader);
		mirror?
			.ForgetEndedGraphs(tick - (long)Math.Ceiling(_session.Clock.TicksIn(ReplicationServer.EventExpirySeconds)));

		for (int i = 0; i < count; i++)
		{
			ulong instance = reader.ReadVarUInt();

			if (instance is 0 or > uint.MaxValue)
			{
				throw new MalformedPacketException($"{instance} is not a graph instance.");
			}

			GraphCreation? creation = reader.ReadBool() ? ReadGraphCreation(reader) : null;
			_graphStates.Clear();
			_graphValues.Clear();
			_graphArrays.Clear();
			_graphEvents.Clear();
			bool states = reader.ReadBool();

			if (states)
			{
				ReadGraphStates(reader);
			}

			int? level = reader.ReadBool() ? ReplicationCodec.ReadInt(reader) : null;

			if (reader.ReadBool())
			{
				ReadGraphValues(reader);
			}

			if (reader.ReadBool())
			{
				ReadGraphEvents(reader);
			}

			bool removed = reader.ReadBool();

			if (mirror is not null)
			{
				ApplyGraph(mirror, (uint)instance, creation, level, states, removed, tick);
			}
		}
	}

	private GraphCreation ReadGraphCreation(BitReader reader)
	{
		int ability = ReplicationCodec.ReadCount(reader, int.MaxValue);

		if (ability >= _session.Registry.Count(AssetKind.Ability))
		{
			throw new MalformedPacketException($"The registry has no ability {ability}.");
		}

		uint target = ReplicationCodec.ReadEntityId(reader);
		uint source = ReplicationCodec.ReadEntityId(reader);
		int level = ReplicationCodec.ReadInt(reader);
		float magnitude = reader.ReadFloat();
		return new GraphCreation(ability, target, source, level, magnitude);
	}

	private void ReadGraphStates(BitReader reader)
	{
		int count = ReplicationCodec.ReadCount(reader);

		for (int i = 0; i < count; i++)
		{
			int state = ReplicationCodec.ReadCount(reader, int.MaxValue);
			ulong activation = reader.ReadVarUInt();
			_graphStates.Add(new RunningState(state, activation, ReplicationCodec.ReadCount(reader, int.MaxValue)));
		}
	}

	private void ReadGraphValues(BitReader reader)
	{
		int values = ReplicationCodec.ReadCount(reader);

		for (int i = 0; i < values; i++)
		{
			int index = ReplicationCodec.ReadCount(reader, int.MaxValue);
			_graphValues.Add(new KeyValuePair<int, Variant128>(index, ReplicationCodec.ReadVariant(reader)));
		}

		int arrays = ReplicationCodec.ReadCount(reader);

		for (int i = 0; i < arrays; i++)
		{
			int index = ReplicationCodec.ReadCount(reader, int.MaxValue);
			var elements = new Variant128[ReplicationCodec.ReadCount(reader)];

			for (int j = 0; j < elements.Length; j++)
			{
				elements[j] = ReplicationCodec.ReadVariant(reader);
			}

			_graphArrays.Add(new KeyValuePair<int, Variant128[]>(index, elements));
		}
	}

	private void ReadGraphEvents(BitReader reader)
	{
		int count = ReplicationCodec.ReadCount(reader);

		for (int i = 0; i < count; i++)
		{
			ulong sequence = reader.ReadVarUInt();

			if (sequence > uint.MaxValue)
			{
				throw new MalformedPacketException($"{sequence} is not an event sequence.");
			}

			int action = ReplicationCodec.ReadCount(reader, int.MaxValue);
			_graphEvents.Add(new GraphAction((uint)sequence, action, reader.ReadVarUInt()));
		}
	}

	// The level and values first, so a state starting here reads what it read there, then states and actions as the
	// server's run had them.
	private void ApplyGraph(
		Mirror mirror,
		uint instance,
		GraphCreation? creation,
		int? level,
		bool states,
		bool removed,
		long tick)
	{
		if (!mirror.Graphs.TryGetValue(instance, out RemoteGraph? graph))
		{
			// A run this client never had, which it can't tell what it is, or one it ended, sent again while the server
			// waits for the acknowledgement.
			if (creation is not GraphCreation created || mirror.EndedGraphs.ContainsKey(instance))
			{
				return;
			}

			graph = StartGraph(mirror, created);
			mirror.Graphs[instance] = graph;
		}
		else if (graph is not null)
		{
			graph.Context.Level = level ?? creation?.Level ?? graph.Context.Level;
			ApplyValues(graph.Behavior.Processor.GraphContext.GraphVariables, graph.Table);
		}

		if (graph is not null)
		{
			Follow(graph, states);
		}

		if (removed)
		{
			mirror.RemoveGraph(instance);
			mirror.EndedGraphs[instance] = tick;
		}
	}

	// A run of a graph ability another kind of behavior runs here has nothing to follow.
	private RemoteGraph? StartGraph(Mirror mirror, GraphCreation creation)
	{
		AbilityData data = _session.Registry.Get<AbilityData>(AssetKind.Ability, creation.Ability);

		if (data.BehaviorFactory?.Invoke() is not GraphAbilityBehavior behavior)
		{
			return null;
		}

		// Found as they're read, so one that arrives after the run started still is.
		var target = new NetworkEntityId(creation.Target);
		var context = new AbilityBehaviorContext(
			mirror.Entity,
			() => Ownership(0, creation.Source) with { Owner = mirror.Entity },
			() => _resolve(target),
			creation.Level,
			creation.Magnitude);
		var graph = new RemoteGraph(behavior, context);

		behavior.StartRemote(context, x => ApplyValues(x, graph.Table));
		mirror.Entity.Abilities.AddRemoteBehavior(behavior);
		return graph;
	}

	private void ApplyValues(Variables variables, GraphNetworkTable table)
	{
		foreach (KeyValuePair<int, Variant128> value in _graphValues)
		{
			if (value.Key >= table.ValueVariables.Length)
			{
				throw new MalformedPacketException($"The graph has no value variable {value.Key}.");
			}

			variables.DefineVariable(table.ValueVariables[value.Key], value.Value);
		}

		foreach (KeyValuePair<int, Variant128[]> array in _graphArrays)
		{
			if (array.Key >= table.ArrayVariables.Length)
			{
				throw new MalformedPacketException($"The graph has no array variable {array.Key}.");
			}

			variables.DefineArrayVariable(table.ArrayVariables[array.Key], array.Value);
		}
	}

	// What the server ended or started over ends here, newest first. Then what it started and the actions it executed
	// run in the order they did there, each action after the activations it followed, so one that makes what a state
	// acts on runs before it, and each state is caught up by how long it already ran.
	private void Follow(RemoteGraph graph, bool states)
	{
		GraphContext context = graph.Behavior.Processor.GraphContext;
		Node[] actions = graph.Table.Actions;

		for (int i = 0; i < _graphEvents.Count; i++)
		{
			if (_graphEvents[i].Action >= actions.Length)
			{
				throw new MalformedPacketException($"The graph has no action {_graphEvents[i].Action} clients run.");
			}
		}

		if (states)
		{
			EndStates(graph, context);
		}

		int started = 0;

		foreach (GraphAction action in _graphEvents)
		{
			if (action.Sequence <= graph.LastEvent)
			{
				continue;
			}

			if (states)
			{
				started = StartStates(graph, context, started, action.AfterActivation);
			}

			graph.LastEvent = action.Sequence;
			actions[action.Action].InputPorts[ActionNode.InputPort].ReceiveMessage(context);
		}

		if (states)
		{
			StartStates(graph, context, started, ulong.MaxValue);
		}
	}

	private void EndStates(RemoteGraph graph, GraphContext context)
	{
		Node[] states = graph.Table.States;
		_endingStates.Clear();

		for (int i = 0; i < _graphStates.Count; i++)
		{
			if (_graphStates[i].State >= states.Length)
			{
				throw new MalformedPacketException($"The graph has no state {_graphStates[i].State} clients run.");
			}
		}

		foreach (KeyValuePair<int, ulong> applied in graph.Applied)
		{
			if (!Runs(applied.Key, applied.Value))
			{
				_endingStates.Add(applied);
			}
		}

		_endingStates.Sort(static (x, y) => y.Value.CompareTo(x.Value));

		for (int i = 0; i < _endingStates.Count; i++)
		{
			int ending = _endingStates[i].Key;
			graph.Applied.Remove(ending);
			states[ending].DeactivateRemotely(context);
		}
	}

	// Starts what the server started up to the activation numbered, from where the last call stopped, and returns where
	// this one stopped.
	private int StartStates(RemoteGraph graph, GraphContext context, int from, ulong upTo)
	{
		int next = from;

		for (; next < _graphStates.Count && _graphStates[next].Activation <= upTo; next++)
		{
			RunningState running = _graphStates[next];

			if (graph.Applied.ContainsKey(running.State))
			{
				continue;
			}

			graph.Applied[running.State] = running.Activation;
			Node node = graph.Table.States[running.State];
			node.ActivateRemotely(context);

			if (running.Ticks > 0)
			{
				node.CatchUp(running.Ticks * _session.Clock.FixedDeltaTime, context);
			}
		}

		return next;
	}

	private bool Runs(int state, ulong activation)
	{
		foreach (RunningState running in _graphStates)
		{
			if (running.State == state && running.Activation == activation)
			{
				return true;
			}
		}

		return false;
	}

	// Keeps what the server says of an effect on an entity this client predicts.
	private void KnowEffect(
		Prediction prediction,
		uint instance,
		EffectData? data,
		EffectApplicationContext? context,
		bool knowsContext,
		long? afterTick,
		EffectState? state,
		int? handovers,
		EffectClock? clock,
		int? executionCount)
	{
		if (!prediction.Effects.TryGetValue(instance, out ServerEffect? effect))
		{
			// One known only by its state was sent again after this client forgot it, and stays forgotten.
			if (data is not EffectData effectData || state is null)
			{
				return;
			}

			effect = new ServerEffect(
				effectData,
				context,
				knowsContext,
				afterTick is not null,
				afterTick ?? -1);
			prediction.Effects[instance] = effect;
		}

		if (state is EffectState known)
		{
			effect.Level = known.Level;
			effect.EffectLevel = known.EffectLevel;
			effect.StackCount = known.StackCount;
			effect.IsInhibited = known.IsInhibited;
			effect.IsTimed = known.IsTimed;
			effect.EndTick = known.EndTick;
			effect.OwnerId = known.OwnerId;
			effect.SourceId = known.SourceId;
			effect.SetByCallers = [.. _setByCallers];
			effect.KeptSetByCallers = [.. _keptSetByCallers];
		}

		if (handovers is int handedOver)
		{
			effect.Handovers = handedOver;
			effect.KeptAttributes = KeptAttributes(effect.Data);
		}

		if (clock is EffectClock time)
		{
			effect.EndEarly = time.EndEarly;
			effect.NextTick = time.NextTick;
			effect.NextEarly = time.NextEarly;
			effect.ClockTick = time.Tick;
		}

		if (executionCount is int count)
		{
			effect.ExecutionCount = count;
		}
	}

	// Makes the timeline what the server said of the entities this client predicts, after a packet of a tick. One just
	// bound joins the timeline, and one the server has that the timeline no longer makes comes back at the tick it was
	// made in. Each entity the packet checks is checked against what this client simulated for that tick, and the whole
	// timeline is put right when one differs or has to change before then. A tick older than the timeline holds can't
	// be checked, and one newer than it simulated was run up to first.
	private void Reconcile(long tick)
	{
		PredictionTimeline timeline = Timeline;
		long from = tick;
		bool correct = false;

		// Just bound: a spawn of the server's starts as it's made, at the tick the server's began from. One the
		// timeline can't go back that far for starts at the oldest tick it can, rolling as the server's did there. One
		// a graph spawned starts at the tick it was made in, as the server made it then, once the others joined, so the
		// timeline can go back to it.
		List<Prediction> joining = _checks;
		joining.Clear();

#pragma warning disable S3267 // Loops should be simplified with "LINQ" expressions
		foreach (Prediction prediction in _unjoined)
		{
			if (prediction.Key is null)
			{
				joining.Add(prediction);
			}
		}

		foreach (Prediction prediction in _unjoined)
		{
			if (prediction.Key is not null)
			{
				joining.Add(prediction);
			}
		}
#pragma warning restore S3267 // Loops should be simplified with "LINQ" expressions

		foreach (Prediction prediction in joining)
		{
			long start = prediction.Key?.Tick ?? prediction.StartTick ?? tick;
			long join = Math.Max(start, Floor(timeline) ?? start);

			if (prediction.Key is null && join != start)
			{
				prediction.Entity.Random?.BeginTick(join);
			}

			timeline.Join(prediction, join);

			if (join < timeline.NewestTick)
			{
				from = Math.Min(from, join);
				correct = true;
			}
		}

		_unjoined.Clear();
		long floor = Floor(timeline)!.Value;

		foreach (Prediction prediction in _rejoining)
		{
			if (!timeline.Members.Contains(prediction))
			{
				continue;
			}

			prediction.Unconfirmed = false;

			// One whose ticks the timeline can't go back to anymore, as after a spawn of the server's joined it since,
			// comes back at the oldest tick it can.
			if (!prediction.WasIn(Math.Max(prediction.JoinTick, floor)))
			{
				timeline.Rejoin(prediction, floor);
			}

			from = Math.Min(from, prediction.JoinTick);
			correct = true;
		}

		_rejoining.Clear();

		if (tick < floor)
		{
			return;
		}

		List<Prediction> checks = _checks;
		checks.Clear();

		foreach (Prediction prediction in _toReconcile)
		{
			if (timeline.Members.Contains(prediction) && prediction.WasIn(tick))
			{
				checks.Add(prediction);
			}
		}

		// Checked by the packet or not: a correction runs the ticks of them all.
		foreach (Prediction prediction in timeline.Members)
		{
			prediction.TakeRanInput(_input, floor);

			if (prediction.InputRewrittenAfter is long rewritten)
			{
				from = Math.Min(from, rewritten);
				correct = true;
			}
		}

		foreach (Prediction prediction in checks)
		{
			if (prediction.LostEffectAfter is long lost)
			{
				from = Math.Min(from, lost);
				correct = true;
			}

			foreach (KeyValuePair<uint, ServerEffect> effect in prediction.Effects)
			{
				if (effect.Value.FromOutside && !prediction.Taken.ContainsKey(effect.Key))
				{
					from = Math.Min(from, Math.Max(effect.Value.AfterTick, prediction.JoinTick));
					correct = true;
				}
			}

			// Blocked tags the entity lacks or keeps against the server's word, and abilities that aren't what it says,
			// go right from the first tick a change heard of since the last check left them otherwise here, so the
			// inputs since meet them as the server's ticks did.
			ServerChanges<HashSet<Tag>> changes = prediction.BlockedChanges;
			changes.ForgetBefore(floor);

			for (int i = 0; i < changes.Count; i++)
			{
				if (CheckedAt(prediction, changes, i, floor, tick) is long at
					&& !BlocksAsServer(prediction.History.SnapshotAt(at).BlockedAbilityTags, changes[i].Value))
				{
					from = Math.Min(from, at);
					correct = true;
					break;
				}
			}

			ServerChanges<AbilityState[]> abilities = prediction.AbilityChanges;
			abilities.ForgetBefore(floor);

			for (int i = 0; i < abilities.Count; i++)
			{
				if (CheckedAt(prediction, abilities, i, floor, tick) is long at
					&& !Prediction.HasAbilitiesAsServer(
						prediction.History.SnapshotAt(at),
						abilities[i].Value,
						PredictionScope,
						_resolve))
				{
					from = Math.Min(from, at);
					correct = true;
					break;
				}
			}

			foreach (KeyValuePair<uint, ActiveEffect> taken in prediction.Taken.ToArray())
			{
				if (prediction.Effects.ContainsKey(taken.Key))
				{
					continue;
				}

				// One that ended here as it did there is only forgotten.
				if (!taken.Value.Handle.IsValid)
				{
					prediction.Taken.Remove(taken.Key);
					continue;
				}

				correct = true;
			}

			// The runs, with their abilities known by the server's numbers. What's left is one the server doesn't have.
			_runs.Clear();

			prediction.AddRunsAt(tick, PredictionScope, _runs);
			prediction.ForgetRunsBefore(floor);
			prediction.MatchRunsSince(_runs, tick, PredictionScope, _resolve);
			prediction.NoteShortRuns();
			prediction.RunsHeardTo = tick;

			if (prediction.FirstWrongRun(_runs, floor) is long wrong)
			{
				from = Math.Min(from, wrong);
				correct = true;
			}
		}

		ExceptionDispatchInfo? failure = null;

		if (!correct && AllAgree(checks, tick))
		{
			foreach (Prediction prediction in checks)
			{
				prediction.ConfirmedTick = tick;
				prediction.RunRetries.Clear();
				Confirmations++;
			}
		}
		else
		{
			failure = Correct(Math.Max(from, floor), tick, timeline.NewestTick!.Value, checks);
		}

		// Only now are the changes checked: a correction that failed part way leaves them for the next packet.
		foreach (Prediction prediction in checks)
		{
			prediction.ChangesCheckFrom = long.MaxValue;
			prediction.LostEffectAfter = null;
		}

		foreach (Prediction prediction in timeline.Members)
		{
			prediction.InputRewrittenAfter = null;
		}

		ReleaseUnreachable(ref failure);
		failure?.Throw();
	}

	// Whether the blocked tags a tick left the entity with here, whatever gives them, are the ones the server says.
	private bool BlocksAsServer(EntityTagsSnapshot blocked, HashSet<Tag> server)
	{
		TagsManager tags = _session.TagsManager;
		_blocked.Clear();

		foreach (Tag tag in blocked.BaseTags)
		{
			if (tags.GetNetIndexFromTag(tag) != tags.InvalidTagNetIndex)
			{
				_blocked.Add(tag);
			}
		}

		foreach (KeyValuePair<Tag, int> tag in blocked.ModifierTagCounts)
		{
			if (tag.Value > 0 && tags.GetNetIndexFromTag(tag.Key) != tags.InvalidTagNetIndex)
			{
				_blocked.Add(tag.Key);
			}
		}

		return _blocked.SetEquals(server);
	}

	// Whether every entity checked agrees with the server at the tick.
	private bool AllAgree(List<Prediction> checks, long tick)
	{
		foreach (Prediction prediction in checks)
		{
			if (!Agrees(prediction, prediction.History.SnapshotAt(tick)))
			{
				return false;
			}
		}

		return true;
	}

	// Whether the entity as a tick left it here is what the server said of that tick: the checksum of what the server
	// sends, and the body within a step.
	private bool Agrees(Prediction prediction, EntitySnapshot snapshot)
	{
		if (prediction.HasBody
			&& prediction.Body is QuantizedBody body
			&& snapshot.Body is BodyState ours
			&& !BodyCodec.WithinAStep(BodyCodec.Quantize(ours, _session.BodyPrecision), body, _session.BodyPrecision))
		{
			return false;
		}

		return EntitySimulation.PredictionChecksum(snapshot, PredictionScope) == prediction.Checksum;
	}

	// Rolls the timeline back to the earliest tick it has to change after, takes in at the tick each came after the
	// effects and runs that came from outside and that an entity lacks, runs the ticks to the packet's and makes each
	// entity the packet checked what the server says there, then runs the ticks since again. What the entities show
	// changes only by the net change. All of it happens even if a handler throws, and the first exception is handed
	// back. It comes out instead if the correction failed part way.
	private ExceptionDispatchInfo? Correct(long from, long tick, long newest, List<Prediction> checks)
	{
		PredictionTimeline timeline = Timeline;
		ExceptionDispatchInfo? failure = null;
		bool completes = false;

		// A frame submitted for a tick not simulated yet, as in a step the clock waited through, isn't in the history.
		List<WaitingFrame> waiting = WaitingFrame.Of(timeline.Members.Select(x => x.Entity));

		CorrectingFrom = from;

		foreach (Prediction prediction in timeline.Members)
		{
			BeginCorrecting(prediction);
		}

		try
		{
			failure = timeline.Rollback(from);

			// The rollback brought back the sources the tick had, which can have left, come or changed since. Copied,
			// since a handler can let go of an entity.
			foreach (Prediction prediction in timeline.Members.ToArray())
			{
				ExceptionDispatchInfo? following = FollowOwners(prediction.Entity, prediction);
				failure ??= following;

				foreach (ActiveEffect active in prediction.Entity.EffectsManager.ActiveEffects.ToArray())
				{
					// It may have ended since, and another taken in for it.
					if (active.ServerNumber is uint number)
					{
						prediction.Taken[number] = active;
					}

					ExceptionDispatchInfo? reading = active.ReadOthersAgain();
					failure ??= reading;
				}
			}

			_spawnKeys.ForgetAfter(from);
			long at = from;

			// What was taken in after the tick rolled back to went with the rollback, and goes back in at its tick, for
			// every entity the rollback took back, checked by the packet or not: the base blocks the server had lifted
			// by then first, so they refuse nothing a run starts, then the effects that came after a tick, then what's
			// left to make the abilities the server's, then the runs, then the blocks the server had from then on, so a
			// block an effect or run gives here isn't made a base tag too. Last, once a tick's are all in, each trigger
			// is told whether the server answered its tag. An input replayed meets them all, at the next tick.
			var members = timeline.Members.ToList();
			var takeIn = members
				.SelectMany((prediction, index) => prediction.Effects
					.Where(x => x.Value.FromOutside
						&& (!prediction.Taken.TryGetValue(x.Key, out ActiveEffect? taken) || !taken.Handle.IsValid))
					.Select(x => new Arrival(
						Math.Max(Math.Max(x.Value.AfterTick, prediction.JoinTick), from),
						ArrivalKind.Effect,
						index,
						x.Key))
					.Concat(prediction.Runs
						.Where(x => prediction.HasToStart(x.Key, from))
						.Select(x => new Arrival(
							Math.Max(Math.Max(x.Value.AfterTick, prediction.JoinTick), from),
							ArrivalKind.Run,
							index,
							x.Key)))
					.Concat(Enumerable.Range(0, (int)Math.Max(Math.Min(prediction.RunsHeardTo, tick) - from + 1, 0))
						.Select(x => new Arrival(from + x, ArrivalKind.RunEnds, index, 0)))
					.Concat(Enumerable.Range(0, prediction.BlockedChanges.Count)
						.Where(x => x + 1 == prediction.BlockedChanges.Count
							|| prediction.BlockedChanges[x + 1].After > from)
						.SelectMany(x => new[] { ArrivalKind.Unblock, ArrivalKind.Block }.Select(kind => new Arrival(
							Math.Max(Math.Max(prediction.BlockedChanges[x].After, prediction.JoinTick), from),
							kind,
							index,
							(uint)x))))
					.Concat(Enumerable.Range(0, prediction.AbilityChanges.Count)
						.Where(x => x + 1 == prediction.AbilityChanges.Count
							|| prediction.AbilityChanges[x + 1].After > from)
						.Select(x => new Arrival(
							Math.Max(Math.Max(prediction.AbilityChanges[x].After, prediction.JoinTick), from),
							ArrivalKind.Abilities,
							index,
							(uint)x))))
				.OrderBy(x => x.After)
				.ThenBy(x => x.Kind)
				.ThenBy(x => x.Member)
				.ThenBy(x => x.Key)
				.ToList();

			foreach (Arrival arrival in takeIn)
			{
				if (arrival.After > at)
				{
					SettleRuns(members, at, ref failure);
					ExceptionDispatchInfo? replaying = timeline.Replay(arrival.After);
					failure ??= replaying;
					at = arrival.After;
				}

				Prediction prediction = members[arrival.Member];

				if (prediction.State != PredictionState.InWorld)
				{
					continue;
				}

				if (arrival.Kind == ArrivalKind.Abilities)
				{
					SettleAbilities(prediction, arrival.After, ref failure);
					continue;
				}

				if (arrival.Kind is ArrivalKind.Unblock or ArrivalKind.Block)
				{
					Attempt(
						() => SettleTags(
							prediction.Entity.Abilities.BlockedAbilityTags,
							prediction.BlockedChanges[(int)arrival.Key].Value,
							adding: arrival.Kind == ArrivalKind.Block),
						ref failure);
					continue;
				}

				if (arrival.Kind == ArrivalKind.RunEnds)
				{
					EndRuns(prediction, arrival.After, ref failure);
					continue;
				}

				if (arrival.Kind == ArrivalKind.Run)
				{
					StartRun(prediction, arrival.Key, ref failure);
					continue;
				}

				prediction.Taken.Remove(arrival.Key);

				if (TakeIn(
					prediction.Entity,
					prediction.Effects[arrival.Key],
					arrival.After,
					fromOutside: true,
					ref failure) is ActiveEffect taken)
				{
					taken.ServerNumber = arrival.Key;
					prediction.Taken[arrival.Key] = taken;
				}
			}

			SettleRuns(members, at, ref failure);

			if (tick > at)
			{
				ExceptionDispatchInfo? replaying = timeline.Replay(tick);
				failure ??= replaying;
			}

			foreach (Prediction prediction in checks)
			{
				if (prediction.State == PredictionState.InWorld
					&& _byEntity.TryGetValue(prediction.Entity, out Mirror? mirror))
				{
					Settle(mirror, tick, ref failure);
				}
			}

			if (newest > tick)
			{
				ExceptionDispatchInfo? replaying = timeline.Replay(newest);
				failure ??= replaying;
			}
			else
			{
				timeline.RecordAgain();
			}

			timeline.ForgetUnmade(from);
			completes = true;
		}
		catch (Exception exception)
		{
			failure ??= ExceptionDispatchInfo.Capture(exception);
		}
		finally
		{
			foreach (WaitingFrame frame in waiting)
			{
				frame.PutBack();
			}

			foreach (IForgeEntity entity in _correcting.Select(x => x.Entity))
			{
				entity.Abilities.IsReplaying = false;
				ExceptionDispatchInfo? cueFailure = entity.CuesManager.EndCorrection();
				failure ??= cueFailure;
			}

			_correcting.Clear();
			CorrectingFrom = null;
		}

		// One that failed part way put nothing right to count or announce.
		if (!completes)
		{
			failure?.Throw();
		}

		Corrections++;
		LastCorrectionTicks = (int)(newest - from);

		foreach (Prediction prediction in checks)
		{
			prediction.ConfirmedTick = tick;
		}

		Attempt(() => Listeners.Raise(Replayed, from), ref failure);

		foreach (IForgeEntity entity in timeline.Live.ToArray())
		{
			Attempt(() => Listeners.Raise(Corrected, entity), ref failure);
		}

		return failure;
	}

	// An entity a correction runs ticks of again: what it shows changes only by the net change, and it shows nothing as
	// it executes.
	private void BeginCorrecting(Prediction prediction)
	{
		prediction.Entity.CuesManager.BeginCorrection(_timeline!.Shown);
		prediction.Entity.Abilities.IsReplaying = true;
		_correcting.Add(prediction);
	}

	// A spawn this client made that the server's packets reached the tick of without the server spawning it was never
	// made there: it goes to limbo, where the server's spawn of it, arriving late, finds it.
	private void ShelveUnconfirmed(long tick)
	{
		// Made only when one goes, and its own, so a callback that comes back in can't change it under the loop.
		List<Prediction>? shelved = null;

		foreach (Prediction prediction in _timeline!.Members)
		{
			if (!prediction.IsBound && !prediction.Unconfirmed && prediction.Key?.Tick <= tick)
			{
				shelved ??= [];
				shelved.Add(prediction);
			}
		}

		if (shelved is null)
		{
			return;
		}

		ExceptionDispatchInfo? failure = null;

		foreach (Prediction prediction in shelved)
		{
			try
			{
				_timeline.Shelve(prediction);
			}
			catch (Exception exception)
			{
				failure ??= ExceptionDispatchInfo.Capture(exception);
			}
		}

		failure?.Throw();
	}

	// Lets go for good of what no correction can reach anymore: a spawn this client made that the server didn't, once
	// the timeline no longer holds the tick it was made in, and the keys of the spawns the server despawned.
	private void ReleaseUnreachable(ref ExceptionDispatchInfo? failure)
	{
		if (_timeline?.OldestTick is not long oldest)
		{
			return;
		}

		// Made only when one goes, and its own, so a callback that comes back in can't change it under the loop.
		List<Prediction>? unreachable = null;

		foreach (Prediction prediction in _timeline.Members)
		{
			if (prediction.Unconfirmed && !prediction.IsBound && prediction.JoinTick < oldest)
			{
				unreachable ??= [];
				unreachable.Add(prediction);
			}
		}

		if (unreachable is not null)
		{
			foreach (Prediction prediction in unreachable)
			{
				Release(prediction, ref failure);
			}
		}

		ForgetEndedBefore(oldest);
		_spawnKeys.ForgetBefore(oldest);

		foreach (Prediction prediction in _timeline.Members)
		{
			prediction.Entity.Shots?.ForgetConfirmedBefore(oldest);
		}
	}

	// Forgets the keys of despawned spawns made before the tick. Apart from the method that calls it, so the lambda's
	// closure is made only when there is a key to forget.
	private void ForgetEndedBefore(long oldest)
	{
		foreach (SpawnKey key in _ended)
		{
			if (key.Tick < oldest)
			{
				RemoveEndedBefore(oldest);
				return;
			}
		}
	}

	private void RemoveEndedBefore(long oldest)
	{
		_ended.RemoveWhere(x => x.Tick < oldest);
	}

	// Hands an entity the timeline lets go of to the host to take away.
	private void Release(Prediction prediction, ref ExceptionDispatchInfo? failure)
	{
		_timeline!.Remove(prediction);
		MarkPredicted(prediction.Entity, predicted: false);
		HandOver(prediction.Entity, ref failure);
	}

	// The host takes the entity away even if a listener throws, since nothing here names it anymore.
	private void HandOver(IForgeEntity entity, ref ExceptionDispatchInfo? failure)
	{
		Attempt(() => Listeners.Raise(Despawned, entity), ref failure);
		Attempt(() => Host?.Despawn(entity), ref failure);
	}

	// An effect the server says is on the entity, taken in here after a tick, as the server had it then.
	private ActiveEffect? TakeIn(
		IForgeEntity entity,
		ServerEffect server,
		long after,
		bool fromOutside,
		ref ExceptionDispatchInfo? failure)
	{
		var effect = new Effect(server.Data, Ownership(server.OwnerId, server.SourceId), server.Level);
		effect.RestoreSnapshot(server.Level, server.SetByCallers);
		effect.TakenIn = server;
		Attempt(() => entity.EffectsManager.ApplyServerEffect(effect, server.Context, fromOutside), ref failure);
		effect.TakenIn = null;

		// Found rather than returned, since one a handler threw for as it landed is on the entity all the same.
		ActiveEffect? taken = entity.EffectsManager.ActiveEffects.FirstOrDefault(x => x.Effect == effect);

		taken?.FollowServer(server);
		ExceptionDispatchInfo? settling = taken?.TakeServerState(
			server,
			after,
			_session.Clock.FixedDeltaTime,
			taken.ExecutionCount);
		failure ??= settling;

		return taken;
	}

	// Starts a run of the server's here as the server did.
	private void StartRun(Prediction prediction, uint id, ref ExceptionDispatchInfo? failure)
	{
		Prediction.ServerRun server = prediction.Runs[id];
		prediction.TakenRuns.Remove(id);
		Ability? ability = AbilityFor(prediction, server.AbilityNumber, ref failure);

		// The server had no other run of an ability with one at a time as it started this one, so what runs here is a
		// start it refused. One granted for that run alone goes with it, and the server's is granted instead.
		if (ability?.AbilityData.InstancingPolicy == AbilityInstancingPolicy.PerEntity)
		{
			Attempt(ability.CancelAllInstances, ref failure);
			ability = AbilityFor(prediction, server.AbilityNumber, ref failure);
		}

		AbilityInstance? run = null;
		ExceptionDispatchInfo? raising = null;
		prediction.Entity.Abilities.IsStartingOwnRun = !server.IsFromOutside;
		Attempt(
			() => run = ability?.ActivateForServer(
				_resolve(new NetworkEntityId(server.TargetId ?? 0)),
				server.Level,
				server.Magnitude,
				server.Data?.ToActivation(),
				ref raising),
			ref failure);
		failure ??= raising;
		prediction.Entity.Abilities.IsStartingOwnRun = false;

		if (run is not null)
		{
			// Written again from what was read, it can differ.
			run.Data = server.Data;
			prediction.TakenRuns[id] = run;
			prediction.StartedRuns.Add(id);
		}
		else if (server.End is not null)
		{
			prediction.Runs.Remove(id);
		}
	}

	// The ability a run the server started is of. One granted in the tick that started the run is granted now, before
	// that tick runs here, so the run goes through it as on the server. A handler that throws as it hears of the grant
	// doesn't keep the run from starting.
	private Ability? AbilityFor(Prediction prediction, uint serverNumber, ref ExceptionDispatchInfo? failure)
	{
		if (prediction.AbilityOf(serverNumber) is Ability ability)
		{
			return ability;
		}

		if (prediction.GrantOf(serverNumber) is not ServerChanges<AbilityState[]>.Change grant)
		{
			return null;
		}

		AbilityState state = Array.Find(grant.Value, x => x.Number == serverNumber);

		if (MatchHere(prediction.Entity.Abilities, [state])[0] is null)
		{
			Attempt(() => Grant(prediction.Entity.Abilities, state, grant.After), ref failure);
		}

		return prediction.AbilityOf(serverNumber);
	}

	private void Grant(EntityAbilities abilities, AbilityState state, long? grantTick = null)
	{
		abilities.GrantForServer(
			_session.Registry.Get<AbilityData>(AssetKind.Ability, state.Asset),
			state.Number,
			state.Level,
			state.IsInhibited,
			state.Grants,
			Ownership(0, state.SourceId) with { HasUnnamedSource = state.HasUnnamedSource },
			grantTick);
	}

	// Makes the entity's abilities the ones the server says a tick left, for a tick it has told of: one it doesn't have
	// goes with its runs, one that's missing is granted, and each stands as it does there. One the registry doesn't
	// list is this client's own.
	private void SettleAbilities(Prediction prediction, long tick, ref ExceptionDispatchInfo? failure)
	{
		if (prediction.AbilitiesAt(tick) is not AbilityState[] server)
		{
			return;
		}

		EntityAbilities abilities = prediction.Entity.Abilities;
		int rounds = 0;

		// A handler that hears of one can change another, so this goes on until all stand as on the server. A handler
		// that never leaves them so gets as many rounds as putting one more ability right in each takes.
		do
		{
			SettleOnce(prediction, server, ref failure);
			rounds++;
		}
		while (rounds <= server.Length && !StandAsOnServer(prediction, server));

		Ability?[] matches = MatchHere(abilities, server);
		ExceptionDispatchInfo? ordering =
			abilities.OrderGrants([.. matches.OfType<Ability>().Where(x => x.Handle.IsValid)]);
		failure ??= ordering;
	}

	private void SettleOnce(Prediction prediction, AbilityState[] server, ref ExceptionDispatchInfo? failure)
	{
		EntityAbilities abilities = prediction.Entity.Abilities;
		Ability?[] matches = MatchHere(abilities, server);

		foreach (AbilityHandle handle in abilities.GrantOrder.ToArray())
		{
			if (handle.Ability is Ability ability
				&& PredictionScope.Lists(ability)
				&& !matches.Contains(ability)
				&& !prediction.RunsAlready(ability))
			{
				Attempt(() => abilities.ClearAbility(handle), ref failure);
			}
		}

		// The end of a run can take others away.
		matches = MatchHere(abilities, server);

		for (int i = 0; i < server.Length; i++)
		{
			AbilityState state = server[i];

			// A handler that hears of one before it can take it away or grant it, and one that hears of the grant can
			// take it away again.
			if (matches[i] is not { Handle.IsValid: true })
			{
				matches = MatchHere(abilities, server);
			}

			if (matches[i] is null)
			{
				Attempt(() => Grant(abilities, state), ref failure);
			}
		}

		// Only once all are granted, as a handler that hears of a grant can have granted an earlier one anew.
		matches = MatchHere(abilities, server);

		for (int i = 0; i < server.Length; i++)
		{
			AbilityState state = server[i];

			if (matches[i] is { Handle.IsValid: true } ability)
			{
				Attempt(
					() => abilities.TakeServerState(
						ability,
						state.Level,
						state.IsInhibited,
						state.RunsInhibited,
						state.Grants),
					ref failure);
			}
		}
	}

	private bool StandAsOnServer(Prediction prediction, AbilityState[] server)
	{
		EntityAbilities abilities = prediction.Entity.Abilities;
		Ability?[] matches = MatchHere(abilities, server);

		return abilities.GrantOrder.All(x => !PredictionScope.Lists(x.Ability!)
				|| matches.Contains(x.Ability)
				|| prediction.RunsAlready(x.Ability!))
			&& server.Zip(matches).All(x => x.Second is Ability ability
				&& ability.Level == x.First.Level
				&& ability.IsInhibited == x.First.IsInhibited
				&& (x.First.Grants.IsLeaving || abilities.IsGrantedAs(ability, x.First.Grants)));
	}

	private Ability?[] MatchHere(EntityAbilities abilities, AbilityState[] server)
	{
		return Prediction.MatchAbilities(
			server,
			[.. abilities.GrantOrder.Select(x => x.Ability!)],
			PredictionScope,
			_resolve);
	}

	// Makes the entity, as the packet's tick left it here, what the server says: its body, unless within a step, its
	// values and ranges, and the effects that came from outside, the ones gone going, as the runs it took in that the
	// server ended do. A handler that throws doesn't keep the rest from being settled, and the first exception is kept.
	private void Settle(Mirror mirror, long tick, ref ExceptionDispatchInfo? failure)
	{
		Prediction prediction = mirror.Prediction!;
		IForgeEntity entity = mirror.Entity;

		if (prediction.HasBody && prediction.Body is QuantizedBody body && entity.Mover is IEntityMover mover
			&& !BodyCodec.WithinAStep(
				BodyCodec.Quantize(mover.CaptureState(), _session.BodyPrecision),
				body,
				_session.BodyPrecision))
		{
			Attempt(() => mover.RestoreState(BodyCodec.Dequantize(body, _session.BodyPrecision)), ref failure);
		}

		for (int i = 0; i < mirror.Attributes.Length; i++)
		{
			EntityAttribute attribute = mirror.Attributes[i];

			if (prediction.Attributes[i] is Prediction.ServerAttribute server
				&& (attribute.BaseValue != server.BaseValue || attribute.Min != server.Min
					|| attribute.Max != server.Max))
			{
				Attempt(() => attribute.TakeServerValues(server.BaseValue, server.Min, server.Max), ref failure);
			}
		}

		SettleOwnEffects(mirror, tick, ref failure);

		foreach (KeyValuePair<uint, ActiveEffect> taken in prediction.Taken.ToArray())
		{
			if (!prediction.Effects.TryGetValue(taken.Key, out ServerEffect? server))
			{
				prediction.Taken.Remove(taken.Key);

				if (taken.Value.Handle.IsValid)
				{
					Attempt(
						() => entity.EffectsManager.RemoveEffect(taken.Value.Handle, forceRemoval: true),
						ref failure);
				}

				continue;
			}

			taken.Value.FollowServer(server);
			ExceptionDispatchInfo? following =
				taken.Value.FollowServerOwner(server, Ownership(server.OwnerId, server.SourceId));
			failure ??= following;

			// Handing it over can end it here, as a requirement its new source meets, though the server still has it.
			if (!taken.Value.Handle.IsValid)
			{
				prediction.Taken.Remove(taken.Key);

				if (TakeIn(entity, server, tick, fromOutside: true, ref failure) is ActiveEffect again)
				{
					again.ServerNumber = taken.Key;
					prediction.Taken[taken.Key] = again;
				}

				continue;
			}

			ExceptionDispatchInfo? settling = taken.Value.TakeServerState(
				server,
				tick,
				_session.Clock.FixedDeltaTime,
				server.ExecutionCount);
			failure ??= settling;
		}

		EndRuns(prediction, tick, ref failure);

		prediction.NoteEndedRuns(tick);
		SettleAbilities(prediction, tick, ref failure);
		Attempt(() => SettleTags(entity.Tags, prediction.Tags), ref failure);
		Attempt(
			() => SettleTags(entity.Abilities.BlockedAbilityTags, prediction.BlockedAbilityTags),
			ref failure);
		prediction.SettleRuns(tick, ref failure);
		SettleValues(mirror, ref failure);
	}

	// Ends the runs that the server had ended by the tick, and the ones it never had.
	private void EndRuns(Prediction prediction, long tick, ref ExceptionDispatchInfo? failure)
	{
		_runs.Clear();

		foreach (AbilityHandle handle in prediction.Entity.Abilities.GrantOrder)
		{
			if (PredictionScope.Lists(handle.Ability!))
			{
				handle.Ability!.AddRunsOnOwner(_runs);
			}
		}

		prediction.MatchRuns(_runs, _resolve);

		foreach (AbilityInstance run in prediction.WrongRuns(_runs, tick))
		{
			Attempt(run.Cancel, ref failure);
		}
	}

	// With its effects and runs as the server has them, a tag the server has that nothing gives the entity here is a
	// base tag, as one the server's own code added, and a base tag the server lacks goes. So are the tags blocking its
	// abilities, which a ServerOnly ability's run gives on the server alone. Not adding, only the base tags go.
	private void SettleTags(EntityTags tags, HashSet<Tag> server, bool adding = true)
	{
		TagsManager tagsManager = _session.TagsManager;
		_added.Clear();
		_removed.Clear();

		foreach (Tag tag in server)
		{
			if (adding && !tags.AllTags.HasTagExact(tag))
			{
				_added.Add(tag);
			}
		}

		foreach (Tag tag in tags.BaseTags.InternalTags)
		{
			if (!server.Contains(tag)
				&& tagsManager.GetNetIndexFromTag(tag) != tagsManager.InvalidTagNetIndex)
			{
				_removed.Add(tag);
			}
		}

		tags.MirrorTags(_added, _removed);
	}

	// The effects the entity's own ticks applied that this client hears of, matched in the order they were applied with
	// the server's by what they are and whose, and put as the server has them: one the server has and this client lacks
	// is taken in, one this client predicted that the server never applied goes, and the rest take the server's state.
	private void SettleOwnEffects(Mirror mirror, long tick, ref ExceptionDispatchInfo? failure)
	{
		Prediction prediction = mirror.Prediction!;
		IForgeEntity entity = mirror.Entity;
		var own = entity.EffectsManager.ActiveEffects
			.Where(x => !x.IsFromOutside && PredictionScope.HeardByOwner(x))
			.ToList();
		ServerEffect[] there =
			[.. prediction.Effects.OrderBy(x => x.Key).Select(x => x.Value).Where(x => !x.FromOutside)];
		var matches = new ActiveEffect?[there.Length];
		Match(IsFrom);
		Match(CanBeFrom);

		for (int i = 0; i < there.Length; i++)
		{
			ServerEffect server = there[i];

			matches[i]?.FollowServer(server);

			if (matches[i] is ActiveEffect handed
				&& (!IsFrom(handed, server) || handed.Handovers != server.Handovers))
			{
				ExceptionDispatchInfo? following =
					handed.FollowServerOwner(server, Ownership(server.OwnerId, server.SourceId));
				failure ??= following;
			}

			// Taking one in can end another here that the server applied after it, and so can handing it over.
			if (matches[i] is not { Handle.IsValid: true } match)
			{
				matches[i] = TakeIn(entity, server, tick, fromOutside: false, ref failure);
				continue;
			}

			ExceptionDispatchInfo? settling = match.TakeServerState(
				server,
				tick,
				_session.Clock.FixedDeltaTime,
				server.ExecutionCount);
			failure ??= settling;
		}

		foreach (ActiveEffect effect in own)
		{
			if (!matches.Contains(effect) && effect.Handle.IsValid)
			{
				Attempt(() => entity.EffectsManager.RemoveEffect(effect.Handle, forceRemoval: true), ref failure);
			}
		}

		static bool IsFrom(ActiveEffect effect, ServerEffect server)
		{
			EffectOwnership ownership = effect.Effect.Ownership;
			return ownership.OwnerId.Value == server.OwnerId && ownership.SourceId.Value == server.SourceId;
		}

		void Match(Func<ActiveEffect, ServerEffect, bool> isSame)
		{
			for (int i = 0; i < there.Length; i++)
			{
				ServerEffect server = there[i];

				if (matches[i] is null
					&& own.Find(x => x.EffectData.Equals(server.Data) && !matches.Contains(x) && isSame(x, server))
						is ActiveEffect match)
				{
					matches[i] = match;
				}
			}
		}
	}

	// Whether an effect here can be the server's though its owner or source has another id: a stack can hand it to
	// another owner, and a spawn this client made has no id until the server confirms it.
	private bool CanBeFrom(ActiveEffect effect, ServerEffect server)
	{
		EffectOwnership ownership = effect.Effect.Ownership;

		return server.Data.StackingData?.OwnerOverridePolicy == StackOwnerOverridePolicy.Override
			|| (CanBe(ownership.Owner, ownership.OwnerId, server.OwnerId)
				&& CanBe(ownership.Source, ownership.SourceId, server.SourceId));

		bool CanBe(IForgeEntity? entity, NetworkEntityId id, uint serverId)
		{
			return id.Value == serverId
				|| (entity is not null && !id.IsValid && _resolve(new NetworkEntityId(serverId)) is null);
		}
	}

	// After every packet: what's left of each effect follows the newest state, so it hears nothing to count down, and
	// the owner and source of an effect, and the source of an ability, are whatever this client has of them now.
	// Each one follows even if one before it throws, and the first exception is handed back.
	private ExceptionDispatchInfo? FollowEffects()
	{
		foreach (Mirror mirror in _mirrors.Values)
		{
			foreach (MirroredEffect effect in mirror.Effects.Values)
			{
				effect.Active.RemainingDuration = RemainingDuration(effect.State, _shownTick);
			}
		}

		if (!_effectOwnersStale)
		{
			return null;
		}

		_effectOwnersStale = false;
		ExceptionDispatchInfo? failure = null;

		// Copied, since a handler can bind or forget an entity, which the next packet follows.
		foreach (Mirror mirror in _mirrors.Values.ToArray())
		{
			ActiveEffect[] taken = [.. mirror.Prediction?.Taken.Values.Where(x => x.Handle.IsValid) ?? []];
			ExceptionDispatchInfo? following = FollowOwners(mirror.Entity, mirror.Prediction);
			failure ??= following;

			// One that ends here as its source comes or goes is still the server's: the next packet takes it in again.
			if (taken.Any(x => !x.Handle.IsValid))
			{
				mirror.Prediction!.LostEffectAfter ??= _timeline?.NewestTick;
			}
		}

		return failure;
	}

	private ExceptionDispatchInfo? FollowOwners(IForgeEntity entity, Prediction? prediction)
	{
		ExceptionDispatchInfo? failure = null;

		// Copied, as the effects are, since a cooldown that follows its source can end effects and take grants away.
		foreach (AbilityHandle handle in entity.Abilities.GrantOrder.ToArray())
		{
			if (handle.Ability is Ability ability)
			{
				ExceptionDispatchInfo? following = ability.ChangeOwnership(
					WithEntitiesHere(prediction?.OwnershipOf(ability) ?? ability.Ownership));
				failure ??= following;
			}
		}

		foreach (ActiveEffect active in entity.EffectsManager.ActiveEffects.ToArray())
		{
			ExceptionDispatchInfo? following =
				active.Effect.ChangeOwnership(WithEntitiesHere(active.Effect.Ownership));
			failure ??= following;
		}

		return failure;
	}

	private Tag TagAt(ushort index)
	{
		TagsManager tagsManager = _session.TagsManager;
		return Tag.RequestTag(tagsManager, tagsManager.GetTagKeyFromNetIndex(index));
	}

	// Binds an entity to its id. One this client predicts joins the timeline as the packet is reconciled, unless it's
	// one this client made, which is on it already.
	private Mirror Bind(
		IForgeEntity entity,
		PeerId owner,
		bool placed,
		RemoteBody? body = null,
		Prediction? made = null,
		SpawnKey? key = null,
		long? startTick = null)
	{
		bool predicted = !placed && owner == _session.LocalPeer;

		if (!predicted)
		{
			EntitySimulation.Teardown(entity);
			entity.Tags.MirrorClear();
			entity.EffectsManager.MirrorPresenter = _presenter;

			if (entity.Shots is EntityShots shots)
			{
				shots.IsMirrored = true;
			}
		}

		var mirror = new Mirror(entity, owner, placed, body ?? new RemoteBody());

		if (made is null)
		{
			entity.EffectsManager.Spawn = key is SpawnKey spawnKey ? new PredictedSpawn(owner, spawnKey) : null;
		}

		if (predicted)
		{
			mirror.Prediction = made;

			if (made is null)
			{
				mirror.Prediction = new Prediction(
					entity,
					mirror.Attributes.Length,
					Timeline.Capacity,
					Timeline.FixedDeltaTime,
					key)
				{
					IsBound = true,
					StartTick = startTick,
				};

				MarkPredicted(entity, predicted: true);
				_unjoined.Add(mirror.Prediction);
			}
		}

		_mirrors[entity.NetworkId] = mirror;
		_byEntity[entity] = mirror;
		_entities.Add(entity);
		_effectOwnersStale = true;
		return mirror;
	}

	// Lets go of a mirror. What it shows goes first, each part even if one before it throws, and it's let go of all the
	// same, so nothing keeps an entity its host took away: the first exception comes out after.
	private void Unbind(Mirror mirror, bool despawn)
	{
		ExceptionDispatchInfo? failure = null;

		foreach (Action letGo in (Action[])[
			mirror.RemoveAllGraphs,
			mirror.RemoveAllCues,
			() => WithdrawPredictedCues(mirror.Entity),
			mirror.RemoveAllEffects,
			.. mirror.Attributes.Select<EntityAttribute, Action>(x => x.ForgetServerValue),
		])
		{
			try
			{
				letGo();
			}
			catch (Exception exception)
			{
				failure ??= ExceptionDispatchInfo.Capture(exception);
			}
		}

		if (mirror.Prediction is Prediction prediction)
		{
			_timeline?.Remove(prediction);
			_unjoined.Remove(prediction);
			MarkPredicted(mirror.Entity, predicted: false);

			// A correction running the tick it was made in again doesn't make it again.
			if (despawn && prediction.Key is SpawnKey key)
			{
				_ended.Add(key);
			}
		}

		_mirrors.Remove(mirror.Entity.NetworkId);
		_byEntity.Remove(mirror.Entity);
		_entities.Remove(mirror.Entity);
		_effectOwnersStale = true;

		if (despawn)
		{
			HandOver(mirror.Entity, ref failure);
		}

		failure?.Throw();
	}

	// What a run this client predicts applies to an entity it mirrors, refused there: its cues show early.
	private void PresentRefused(IForgeEntity target, Effect effect, EffectApplicationContext? applicationContext)
	{
		EffectData data = effect.EffectData;

		// The ticks a correction runs again showed their cues once already.
		if (data.Cues.Length == 0
			|| _correcting.Count > 0
			|| !_byEntity.ContainsKey(target)
			|| !(IsPredictedHere(effect.Ownership.Owner) || IsPredictedHere(effect.Ownership.Source)))
		{
			return;
		}

		bool instant = data.DurationData.DurationType == DurationType.Instant;
		var evaluated = new EffectEvaluatedData(effect, target, applicationContext: applicationContext);
		int[] magnitudes = new int[data.Cues.Length];

		if (!CuesManager.TryCaptureCueMagnitudes(
			in evaluated,
			instant ? CueTriggerRequirement.OnExecute : CueTriggerRequirement.OnApply,
			PredictedChanges(evaluated, instant),
			magnitudes))
		{
			return;
		}

		for (int i = 0; i < data.Cues.Length; i++)
		{
			CueData cue = data.Cues[i];

			if (cue.CueTags is null
				|| !(cue.PredictOnOthers == CuePrediction.Always
					|| (instant && cue.PredictOnOthers == CuePrediction.Default && PredictCuesOnOthers)))
			{
				continue;
			}

			CueParameters parameters = CuesManager.ParametersOf(in evaluated, cue, magnitudes[i]);

			foreach (Tag cueTag in cue.CueTags)
			{
				var predicted = new PredictedCue(
					target,
					cueTag,
					effect.Ownership.Source,
					_session.Clock.Tick,
					!instant);
				_predictedCues.Add(predicted);

				if (instant)
				{
					target.CuesManager.ExecuteCue(cueTag, target, parameters);
				}
				else
				{
					target.CuesManager.ApplyCue(cueTag, target, parameters, predicted);
				}
			}
		}
	}

	// The server's cue for what this client showed early: it isn't shown again. Its source counts when it's still here:
	// a shot is gone by the time its hit's cue arrives, as often as not.
	private PredictedCue? TakePredictedCue(IForgeEntity target, Tag cueTag, CueParameters? parameters, bool persistent)
	{
		int index = _predictedCues.FindIndex(
			x => x.Persistent == persistent
				&& x.CueTag == cueTag
				&& ReferenceEquals(x.Target, target)
				&& (parameters?.Source is not IForgeEntity source || ReferenceEquals(x.Source, source)));

		if (index < 0)
		{
			return null;
		}

		PredictedCue taken = _predictedCues[index];
		_predictedCues.RemoveAt(index);
		return taken;
	}

	// What this client showed early on an entity it lets go of goes with it.
	private void WithdrawPredictedCues(IForgeEntity target)
	{
		Withdraw([.. _predictedCues.Where(x => ReferenceEquals(x.Target, target))])?.Throw();
	}

	// Lets go of cues shown early, each even if one before it throws, as long as what that set off didn't already: a
	// persistent one is withdrawn while its target is here. The first exception is returned.
	private ExceptionDispatchInfo? Withdraw(PredictedCue[] cues)
	{
		ExceptionDispatchInfo? failure = null;

		foreach (PredictedCue predicted in cues)
		{
			if (!_predictedCues.Remove(predicted) || !predicted.Persistent || !_byEntity.ContainsKey(predicted.Target))
			{
				continue;
			}

			try
			{
				predicted.Target.CuesManager.RemoveCue(
					predicted.CueTag,
					predicted.Target,
					interrupted: true,
					predicted);
			}
			catch (Exception exception)
			{
				failure ??= ExceptionDispatchInfo.Capture(exception);
			}
		}

		return failure;
	}

	private void ExpireMirroredShots(double shownTick)
	{
#pragma warning disable S3267 // Loops should be simplified with "LINQ" expressions
		foreach (Mirror mirror in _mirrors.Values)
		{
			if (mirror.Prediction is null)
			{
				mirror.Entity.Shots?.ExpireShown(shownTick, _session.Clock.FixedDeltaTime);
			}
		}
#pragma warning restore S3267 // Loops should be simplified with "LINQ" expressions
	}

	// A cue shown early that the server's word didn't follow by the time its tick was shown and then some: an executed
	// one is let go, a persistent one withdrawn.
	private ExceptionDispatchInfo? ExpirePredictedCues(double shownTick)
	{
		double expired = shownTick - _session.Clock.TicksIn(PredictedCueMarginSeconds);

		foreach (PredictedCue cue in _predictedCues)
		{
			if (cue.Tick < expired)
			{
				return WithdrawBefore(expired);
			}
		}

		return null;
	}

	// Apart from the method that calls it, so the lambda's closure is made only when there is a cue to withdraw.
	private ExceptionDispatchInfo? WithdrawBefore(double expired)
	{
		return Withdraw([.. _predictedCues.Where(x => x.Tick < expired)]);
	}

	private sealed class MirrorPresenter(ReplicationClient client) : IMirrorPresenter
	{
		public void Refused(IForgeEntity target, Effect effect, EffectApplicationContext? applicationContext)
		{
			client.PresentRefused(target, effect, applicationContext);
		}
	}

	// A cue this client showed early on an entity it mirrors, until the server's follows or its time is up.
	private sealed class PredictedCue(IForgeEntity target, Tag cueTag, IForgeEntity? source, long tick, bool persistent)
	{
		public IForgeEntity Target { get; } = target;

		public Tag CueTag { get; } = cueTag;

		public IForgeEntity? Source { get; } = source;

		public long Tick { get; } = tick;

		public bool Persistent { get; } = persistent;
	}

	private sealed class Mirror(IForgeEntity entity, PeerId owner, bool placed, RemoteBody body)
	{
		private readonly Dictionary<uint, AppliedCue> _cues = [];

		public IForgeEntity Entity { get; } = entity;

		public PeerId Owner { get; set; } = owner;

		public bool Placed { get; } = placed;

		public EntityAttribute[] Attributes { get; } = [.. entity.Attributes];

		public RemoteBody Body { get; } = body;

		// Set for an entity this client predicts, which the server's word checks rather than sets.
		public Prediction? Prediction { get; set; }

		public uint LastEvent { get; set; }

		public Dictionary<uint, MirroredEffect> Effects { get; } = [];

		// The server's graph runs, with nothing for a run this machine can't follow.
		public Dictionary<uint, RemoteGraph?> Graphs { get; } = [];

		// The runs the server ended, by the tick of the packet that said so, kept while a copy of that packet's record,
		// sent again until it's acknowledged, could still bring their actions.
		public Dictionary<uint, long> EndedGraphs { get; } = [];

		// A launch or an end the server sent: shown on an entity this client mirrors; on one it predicts, which
		// launched its own already, an end ends the flight where the server did.
		public void ShowFlight(in ProjectileFlight flight)
		{
			if (Entity.Shots is not EntityShots shots)
			{
				return;
			}

			if (flight.IsFlying)
			{
				shots.ShowLaunch(flight);
				return;
			}

			shots.ShowEnd(flight);
		}

		public void ForgetEndedGraphs(long before)
		{
			List<uint>? forgotten = null;

			foreach (KeyValuePair<uint, long> ended in EndedGraphs)
			{
				if (ended.Value >= before)
				{
					continue;
				}

				forgotten ??= [];
				forgotten.Add(ended.Key);
			}

			forgotten?.ForEach(x => EndedGraphs.Remove(x));
		}

		public void RemoveGraph(uint instance)
		{
			if (Graphs.Remove(instance, out RemoteGraph? graph))
			{
				graph?.End(Entity);
			}
		}

		public void RemoveAllGraphs()
		{
			LetGoOfAll(Graphs, x => x?.End(Entity));
		}

		public void RemoveEffect(uint instance, EffectRemovalReason reason)
		{
			if (Effects.Remove(instance, out MirroredEffect? effect))
			{
				Entity.EffectsManager.RemoveMirrorEffect(effect.Active, reason);
			}
		}

		public void RemoveAllEffects()
		{
			LetGoOfAll(Effects, x => Entity.EffectsManager.RemoveMirrorEffect(x.Active, EffectRemovalReason.Destroyed));
		}

		public bool HasCue(uint instance)
		{
			return _cues.ContainsKey(instance);
		}

		// A cue this client showed early keeps being the one shown: what follows of it is for that application.
		public void ApplyCue(uint instance, Tag cueTag, CueParameters? parameters, object? shownAs = null)
		{
			if (_cues.TryGetValue(instance, out AppliedCue? applied))
			{
				// The server sends a cue again until it's acknowledged, which is no update unless it changed.
				if (!CuesManager.SameParameters(applied.Parameters, parameters))
				{
					applied.Parameters = parameters;
					Entity.CuesManager.UpdateCue(cueTag, Entity, parameters, applied.Application);
				}

				return;
			}

			applied = new AppliedCue(cueTag, parameters) { ShownAs = shownAs };
			_cues[instance] = applied;

			if (shownAs is not null)
			{
				Entity.CuesManager.UpdateCue(cueTag, Entity, parameters, applied.Application);
				return;
			}

			Entity.CuesManager.ApplyCue(cueTag, Entity, parameters, applied.Application);
		}

		public void RemoveCue(uint instance, bool interrupted)
		{
			if (_cues.Remove(instance, out AppliedCue? applied))
			{
				Entity.CuesManager.RemoveCue(applied.CueTag, Entity, interrupted, applied.Application);
			}
		}

		public void RemoveAllCues()
		{
			LetGoOfAll(_cues, x => Entity.CuesManager.RemoveCue(x.CueTag, Entity, interrupted: true, x.Application));
		}

		// Lets go of each, even if one before it throws, and forgets them all: the first exception comes out after.
		private static void LetGoOfAll<TKey, TValue>(Dictionary<TKey, TValue> all, Action<TValue> letGo)
			where TKey : notnull
		{
			ExceptionDispatchInfo? failure = null;

			foreach (TValue value in all.Values)
			{
				try
				{
					letGo(value);
				}
				catch (Exception exception)
				{
					failure ??= ExceptionDispatchInfo.Capture(exception);
				}
			}

			all.Clear();
			failure?.Throw();
		}

		// The application a replicated persistent cue is applied for on this machine: one object per instance.
		private sealed class AppliedCue(Tag cueTag, CueParameters? parameters)
		{
			public Tag CueTag { get; } = cueTag;

			public CueParameters? Parameters { get; set; } = parameters;

			public object? ShownAs { get; init; }

			// What the cue manager knows the application by.
			public object Application => ShownAs ?? this;
		}
	}

	// A mirror's copy of a graph run of the server's: the behavior running it here, and which activation of the
	// server's each state clients run is running as.
	private sealed class RemoteGraph(GraphAbilityBehavior behavior, AbilityBehaviorContext context)
	{
		public GraphAbilityBehavior Behavior { get; } = behavior;

		public AbilityBehaviorContext Context { get; } = context;

		public GraphNetworkTable Table { get; } = behavior.Processor.Graph.NetworkTable;

		public Dictionary<int, ulong> Applied { get; } = [];

		public uint LastEvent { get; set; }

		// What it still shows ends in the mirror's next presentation pass.
		public void End(IForgeEntity entity)
		{
			Behavior.OnEnded(Context);
			entity.Abilities.RemoveRemoteBehavior(Behavior);
		}
	}

	// An effect the server says is active on a mirror, with what the server last said of it.
	private sealed class MirroredEffect(ActiveEffect active, EffectState state)
	{
		public ActiveEffect Active { get; } = active;

		public EffectState State { get; set; } = state;
	}

	// What a spawn is, with the body the server's entity had as it was registered and the key a graph spawned it under,
	// for the client that predicts it.
	private readonly record struct SpawnFields(
		bool Placed,
		int SceneIndex,
		ulong Owner,
		int AttributeCount,
		BodyState? Body,
		SpawnKey? Key,
		long StartTick);

	// A packet waiting to be shown, with where each of its entries starts.
	private readonly record struct HeldPacket(long Tick, byte[] Data, List<int> Entries);

	// What a correction takes in after a tick: the server's blocked tags, or an effect or a run by the server's
	// instance, of one of the timeline's members.
	private readonly record struct Arrival(long After, ArrivalKind Kind, int Member, uint Key);

	// What a graph run is, as the server sent it once: its ability and that activation's context.
	// A run, with the tick it started after for one this client takes in.
	private readonly record struct GraphCreation(
		int Ability,
		uint Target,
		uint Source,
		int Level,
		float Magnitude);

	// A state clients run, running on the server as an activation it numbered, for some ticks before the packet's.
	private readonly record struct RunningState(int State, ulong Activation, int Ticks);

	// An action clients run, executed on the server after the activation numbered.
	private readonly record struct GraphAction(uint Sequence, int Action, ulong AfterActivation);

	// When an effect ends within its last tick and next executes, as of a tick.
	private readonly record struct EffectClock(long Tick, float EndEarly, long? NextTick, float NextEarly);

	private readonly record struct EffectState(
		int Level,
		int EffectLevel,
		int StackCount,
		bool IsInhibited,
		float Duration,
		bool IsTimed,
		long EndTick,
		uint OwnerId,
		uint SourceId);
}
