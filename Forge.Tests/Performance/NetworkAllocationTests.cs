// Copyright © Gamesmiths Guild.

using System.Numerics;
using FluentAssertions;
using Gamesmiths.Forge.Core;
using Gamesmiths.Forge.Cues;
using Gamesmiths.Forge.Effects;
using Gamesmiths.Forge.Events;
using Gamesmiths.Forge.Networking;
using Gamesmiths.Forge.Networking.Replication;
using Gamesmiths.Forge.Statescript;
using Gamesmiths.Forge.Tags;
using Gamesmiths.Forge.Tests.Helpers;
using Xunit.Abstractions;

namespace Gamesmiths.Forge.Tests.Performance;

/// <summary>
/// Guards a steady session against allocating per tick. A server with four clients, each predicting the player it owns
/// from held input and interpolating the others and two entities of the world's, warms up; from then on what a tick
/// of the server and of every client allocates is the entity snapshots it takes and nothing else: one per owned entity
/// per send on the server, for the prediction checksum, and one per predicted tick on a client, for its history. A
/// game runs these calls 30 to 60 times a second for as long as a match lasts, so anything else they allocated would be
/// a steady stream of garbage collections.
/// </summary>
/// <remarks>
/// <para>Snapshots are left to <see cref="SteadyStateAllocationTests"/>, which keeps them steady. What one costs
/// depends on the entity's state, its input held or not among it, so each is priced where the session takes it: right
/// after, outside what's counted, by taking one more of the same entity. Allocating anything else fails the test.
/// </para>
/// <para>Allocation is read per thread, and the suite runs serially (see <c>AssemblyInfo.cs</c>), so other tests don't
/// count.</para>
/// </remarks>
/// <param name="output">Where the measured bytes are written, for a failing run.</param>
public class NetworkAllocationTests(ITestOutputHelper output)
{
	private const int TickRate = 60;

	private const double TickLength = 1.0 / TickRate;

	private const int ClientCount = 4;

	private const int WorldEntities = 2;

	private const int TicksPerWindow = 64;

	private static readonly InputActionSet _actions = new(["right"]);

	[Fact]
	[Trait("Performance", "Allocation")]
	public void A_steady_session_allocates_nothing_per_tick_but_the_snapshots_it_keeps()
	{
		var rig = new Rig();
		rig.Connect();

		// Warm up: first-call allocations (lazily built lists, tiered JIT, pooled buffers) don't count, and the buffers
		// that fill to a set size, as the bodies kept for lag compensation and interpolation do, reach it.
		rig.Run(TickRate * 4);

		long corrections = rig.Corrections;
		var beyond = new List<(long Server, long Clients)>();

		for (int i = 0; i < 3; i++)
		{
			rig.Server.Reset();
			rig.Clients.Reset();
			rig.Run(TicksPerWindow);

			beyond.Add((rig.Server.Beyond, rig.Clients.Beyond));
			output.WriteLine($"window {i}: server {rig.Server}; clients {rig.Clients}");
		}

		beyond.Should().OnlyContain(
			x => x.Server <= 0 && x.Clients <= 0,
			"a tick allocates nothing but the snapshots it keeps");

		// A correction records the ticks it runs again, snapshots nothing priced: the session must be steady.
		rig.Corrections.Should().Be(corrections, "a steady session predicts every tick right");
	}

	private static NetworkAssetRegistry Registry()
	{
		var registry = new NetworkAssetRegistry();
		registry.Register(AssetKind.Scene, "uid://walker", "walker");
		registry.Seal();
		return registry;
	}

	// What a side allocated in the session's calls, and what the snapshots those calls took cost.
	private sealed class Allocations
	{
		private long _start;

		public long Bytes { get; private set; }

		public long Snapshots { get; private set; }

		public long SnapshotBytes { get; private set; }

		public long Beyond => Bytes - SnapshotBytes;

		public void Reset()
		{
			Bytes = 0;
			Snapshots = 0;
			SnapshotBytes = 0;
		}

		public void Begin()
		{
			_start = GC.GetAllocatedBytesForCurrentThread();
		}

		public void End()
		{
			Bytes += GC.GetAllocatedBytesForCurrentThread() - _start;
		}

		// Prices the snapshot the session just took of the entity by taking one more, uncounted.
		public void Snapshot(IForgeEntity entity)
		{
			long start = GC.GetAllocatedBytesForCurrentThread();
			EntitySimulation.CaptureSnapshot(entity);
			SnapshotBytes += GC.GetAllocatedBytesForCurrentThread() - start;
			Snapshots++;
		}

		public override string ToString()
		{
			return $"{Bytes} B, {Snapshots} snapshots of {SnapshotBytes} B, {Beyond} B beyond";
		}
	}

	// Walks along X while right is held, or in a circle when it's the world's.
	private sealed class Walker : IForgeEntity, IEntityMover
	{
		private BodyState _body = new(Vector3.Zero, Quaternion.Identity, Vector3.Zero, Grounded: true);
		private double _angle;

		public NetworkEntityId NetworkId { get; set; }

		public EntityAttributes Attributes { get; }

		public EntityTags Tags { get; }

		public EffectsManager EffectsManager { get; }

		public CuesManager CuesManager { get; }

		public EntityAbilities Abilities { get; }

		public EventManager Events { get; } = new();

		public Variables SharedVariables { get; } = new();

		public EntityInput? Input { get; }

		public bool Circles { get; init; }

		IEntityMover? IForgeEntity.Mover => this;

		public Walker(TagsManager tags, CuesManager cues)
		{
			Attributes = new EntityAttributes(this, new TestAttributeSet());
			Tags = new EntityTags(new TagContainer(tags));
			EffectsManager = new EffectsManager(this, cues);
			CuesManager = cues;
			Abilities = new EntityAbilities(this);
			Input = new EntityInput(_actions);
		}

		public void Move(double fixedDeltaTime)
		{
			if (Circles)
			{
				_angle += fixedDeltaTime;
				var position = new Vector3((float)Math.Cos(_angle) * 5, 0, (float)Math.Sin(_angle) * 5);
				_body = _body with
				{
					Velocity = (position - _body.Position) / (float)fixedDeltaTime,
					Position = position,
				};
				return;
			}

			var velocity = new Vector3(Input!.IsHeld("right") ? 2f : 0f, 0, 0);
			_body = _body with { Position = _body.Position + (velocity * (float)fixedDeltaTime), Velocity = velocity };
		}

		public BodyState CaptureState()
		{
			return _body;
		}

		public void RestoreState(in BodyState state)
		{
			_body = state;
		}
	}

	private sealed class Peer : IReplicationHost
	{
		private readonly ClockDilation _dilation = new();

		public NetworkSession Session { get; }

		public TagsManager Tags { get; } = new(["test.none"]);

		public CuesManager Cues { get; } = new();

		public Walker? Player { get; private set; }

		public Peer(INetworkTransport transport)
		{
			Session = new NetworkSession(transport, new SimulationClock(TickRate), Registry(), Tags, _actions);
			Session.Mirror!.Host = this;
		}

		public IForgeEntity? Spawn(NetworkEntityId id, int sceneIndex, PeerId owner)
		{
			var walker = new Walker(Tags, Cues) { NetworkId = id };

			if (owner == Session.LocalPeer)
			{
				Player = walker;
			}

			return walker;
		}

		public void Despawn(IForgeEntity entity)
		{
			if (entity == Player)
			{
				Player = null;
			}
		}

		// What a client does in a frame: hears the server, steers its clock and predicts the ticks the step simulates,
		// each recording a snapshot of its player.
		public void Step(double time, ulong held, Allocations allocations)
		{
			allocations.Begin();
			Session.Update(time);

			DilatedStep step = Session.State == SessionState.Ready
				? _dilation.Steer(Session.Clock.Tick, Session.ClockSync, time, Session.ServerInputDepth)
				: new DilatedStep(Session.Clock.Tick, 1);

			Session.Clock.Set(step.FirstTick);

			if (Session.Input.NewestTick > Session.Clock.Tick)
			{
				Session.Input.Clear();
			}

			Player?.Input!.Submit(new InputFrame { Held = held });
			allocations.End();

			for (int i = 0; i < step.Ticks; i++)
			{
				if (Player is not null)
				{
					long tick = Session.Clock.Tick;
					allocations.Begin();
					Session.Mirror!.Predict(tick, TickLength);
					allocations.End();
					allocations.Snapshot(Player);

					allocations.Begin();
					Session.SendInput(new InputCommand(tick, Player.Input!.Current));
					allocations.End();
				}

				Session.Clock.Advance();
			}
		}
	}

	private sealed class Rig
	{
		private readonly NetworkSession _server;
		private readonly TagsManager _tags = new(["test.none"]);
		private readonly CuesManager _cues = new();
		private readonly List<IForgeEntity> _entities = [];
		private readonly List<IForgeEntity> _owned = [];
		private readonly Peer[] _peers = new Peer[ClientCount];
		private double _time;
		private long _tick;

		public Allocations Server { get; } = new();

		public Allocations Clients { get; } = new();

		public long Corrections => _peers.Sum(x => x.Session.Mirror!.Corrections);

		public Rig()
		{
			var network = new LoopbackNetwork();
			_server = new NetworkSession(
				network.Server,
				new SimulationClock(TickRate, 100),
				Registry(),
				_tags,
				_actions);

			for (int i = 0; i < ClientCount; i++)
			{
				_peers[i] = new Peer(network.Connect());
			}
		}

		public void Connect()
		{
			for (int i = 0; i < 240 && Array.Exists(_peers, x => x.Session.State != SessionState.Ready); i++)
			{
				Step();
			}

			_peers.Should().OnlyContain(x => x.Session.State == SessionState.Ready);

			foreach (NetworkPeer peer in _server.Peers)
			{
				_owned.Add(Register(new Walker(_tags, _cues), peer.Id));
			}

			for (int i = 0; i < WorldEntities; i++)
			{
				Register(new Walker(_tags, _cues) { Circles = true }, PeerId.None);
			}

			for (int i = 0; i < 240 && Array.Exists(_peers, x => x.Player is null); i++)
			{
				Step();
			}

			Array.TrueForAll(_peers, x => x.Player is not null).Should().BeTrue();
		}

		public void Run(int ticks)
		{
			for (int i = 0; i < ticks; i++)
			{
				Step();
			}
		}

		private Walker Register(Walker walker, PeerId owner)
		{
			walker.NetworkId = _server.Replication!.AllocateId();
			_server.Replication.Register(walker, 0, owner);
			_entities.Add(walker);
			return walker;
		}

		// One frame on every machine. The input held flips every second, so predictions see presses and releases.
		private void Step()
		{
			_time += TickLength;
			_tick++;
			ulong held = (_tick / TickRate) % 2 == 0 ? 1UL : 0UL;

			foreach (Peer peer in _peers)
			{
				peer.Step(_time, held, Clients);
			}

			ReplicationServer replication = _server.Replication!;
			long tick = _server.Clock.Tick;
			long lastSend = replication.LastSendTick;

			Server.Begin();
			_server.Update(_time);
			replication.Send(tick - 1);
			Server.End();

			// A send takes a snapshot of every owned entity, for its owner's prediction checksum.
			if (replication.LastSendTick != lastSend)
			{
				foreach (IForgeEntity entity in _owned)
				{
					Server.Snapshot(entity);
				}
			}

			Server.Begin();
			_server.TakeInput(tick);
			EntitySimulation.Tick(_entities, tick, TickLength);
			_server.Clock.Advance();
			Server.End();
		}
	}
}
