// Copyright © Gamesmiths Guild.

using System.Runtime.ExceptionServices;
using Gamesmiths.Forge.Abilities;
using Gamesmiths.Forge.Cues;
using Gamesmiths.Forge.Effects;

namespace Gamesmiths.Forge.Core;

/// <summary>
/// Advances an entity's simulation by one fixed tick, in the order every host and every machine must agree on.
/// </summary>
/// <remarks>
/// <para>A tick runs, in order:</para>
/// <list type="number">
/// <item><description>The entity's <see cref="IForgeEntity.Random"/>, if any, restarts for the tick.</description>
/// </item>
/// <item><description>The input stage, for an entity with an <see cref="IForgeEntity.Input"/>: the frame submitted for
/// the tick becomes current, its input events are raised on the entity, and abilities bound to an input action that
/// was pressed or released try to activate.</description></item>
/// <item><description>The movement stage, for an entity with an <see cref="IForgeEntity.Mover"/>: the mover moves the
/// body by the fixed step, seeing the abilities the input stage just activated.</description></item>
/// <item><description>Effects advance by the fixed step: durations count down, periods execute, expired effects
/// end.</description></item>
/// <item><description>Abilities advance their fixed-rail behaviors, so graphs react to the effects as they stand after
/// this tick's expirations.</description></item>
/// <item><description>The entity's <see cref="IForgeEntity.Shots"/>, if any, fly a stretch: each projectile launched
/// before the tick has its stretch of path tested.</description></item>
/// </list>
/// <para>Call it once per tick from the host's fixed callback, with the same tick number and step on every machine
/// that simulates the entity. The frame rail stays separate: call <see cref="EntityAbilities.UpdateAbilities"/> from
/// the frame callback.</para>
/// <para>Something that throws in a stage, such as an event listener, an ability or the mover, keeps neither the
/// stages after it nor the other entities from running, so the tick is over for all of them, and the first exception is
/// rethrown after.</para>
/// <para>Entities that affect each other must all begin the tick before any of them advances, or a roll one entity
/// makes on another, such as a <see cref="Effects.Components.ChanceToApplyEffectComponent"/>, would draw from the
/// other's previous tick, and a graph reading another entity's input would see its previous frame.
/// <see cref="Tick(IReadOnlyList{IForgeEntity}, long, double)"/> does that for a list; a host that advances each entity
/// from its own callback calls <see cref="BeginTick"/> for all of them first, then <see cref="Advance"/> for each.
/// </para>
/// </remarks>
public static class EntitySimulation
{
	[ThreadStatic]
	private static StateChecksum? _predictionChecksum;

	// The abilities of the entity whose tick runs now.
	[field: ThreadStatic]
	internal static EntityAbilities? Advancing { get; private set; }

	/// <summary>
	/// Advances the entity by one fixed tick.
	/// </summary>
	/// <param name="entity">The entity to advance.</param>
	/// <param name="tick">The number of the tick being simulated.</param>
	/// <param name="fixedDeltaTime">The length of the fixed step, in seconds.</param>
	public static void Tick(IForgeEntity entity, long tick, double fixedDeltaTime)
	{
		BeginTick(entity, tick);
		Advance(entity, fixedDeltaTime);
	}

	/// <summary>
	/// Advances the entities by one fixed tick, restarting every entity's random before any of them advances.
	/// </summary>
	/// <param name="entities">The entities to advance, in the order they advance.</param>
	/// <param name="tick">The number of the tick being simulated.</param>
	/// <param name="fixedDeltaTime">The length of the fixed step, in seconds.</param>
	public static void Tick(IReadOnlyList<IForgeEntity> entities, long tick, double fixedDeltaTime)
	{
		ExceptionDispatchInfo? failure = null;
		Tick(entities, tick, fixedDeltaTime, ref failure);
		failure?.Throw();
	}

	/// <summary>
	/// Restarts the entity's <see cref="IForgeEntity.Random"/>, if any, for the tick, and makes the frame submitted to
	/// its <see cref="IForgeEntity.Input"/>, if any, current.
	/// </summary>
	/// <remarks>
	/// The frame becomes current here rather than when the entity advances, so a graph on another entity that reads
	/// this one's input sees the same tick's frame whichever entity advances first. Calling it again before the entity
	/// advances changes nothing.
	/// </remarks>
	/// <param name="entity">The entity about to be advanced.</param>
	/// <param name="tick">The number of the tick being simulated.</param>
	public static void BeginTick(IForgeEntity entity, long tick)
	{
		if (entity.Random is DeterministicRandom random)
		{
			random.Effects = entity.EffectsManager;
			random.BeginTick(tick);
		}

		entity.Input?.BeginTick(tick);
		entity.EffectsManager.BeginTick(tick);
	}

	/// <summary>
	/// Gives the tick an entity was last begun at: the one it simulates while it advances, a replay's included.
	/// </summary>
	/// <param name="entity">The entity.</param>
	/// <returns>The tick, or -1 before the entity's first.</returns>
	public static long TickOf(IForgeEntity entity)
	{
		return entity.EffectsManager.Tick;
	}

	/// <summary>
	/// Runs the entity's input and movement stages, then advances its effects and fixed-rail abilities by one fixed
	/// step, without restarting its random.
	/// </summary>
	/// <remarks>
	/// The input stage makes the submitted frame current unless <see cref="BeginTick"/> already did for this tick, then
	/// raises its input events and activates the abilities bound to input.
	/// </remarks>
	/// <param name="entity">The entity to advance.</param>
	/// <param name="fixedDeltaTime">The length of the fixed step, in seconds.</param>
	public static void Advance(IForgeEntity entity, double fixedDeltaTime)
	{
		ExceptionDispatchInfo? failure = null;
		RunStages(entity, fixedDeltaTime, ref failure);
		failure?.Throw();
	}

	/// <summary>
	/// Takes a snapshot of the entity's simulation, to put it back later with <see cref="RestoreSnapshot"/>.
	/// </summary>
	/// <remarks>
	/// <para>The snapshot holds the entity's attributes, tags, active effects, granted abilities with their running
	/// instances and graphs, shared variables, input, random source, body, through its
	/// <see cref="IForgeEntity.Mover"/>, its projectiles in flight, through its <see cref="IForgeEntity.Shots"/>, and
	/// state kept outside Forge, through its <see cref="IForgeEntity.StateHook"/>. See <see cref="EntitySnapshot"/>.
	/// </para>
	/// <para>An ability's run is in it when its behavior is an <see cref="ISnapshotAbilityBehavior"/>, as Statescript
	/// graphs are. Any other run is left out, and a restore leaves it as it is.</para>
	/// <para>Take it from the host, between ticks, rather than from inside an ability, an effect or a graph, where the
	/// entity is part way through changing.</para>
	/// </remarks>
	/// <param name="entity">The entity to take the snapshot of.</param>
	/// <returns>The snapshot.</returns>
	/// <exception cref="InvalidOperationException">Thrown while the entity's abilities, effects or attributes are
	/// changing.</exception>
	public static EntitySnapshot CaptureSnapshot(IForgeEntity entity)
	{
		ThrowIfChanging(entity, "taken");

		return new EntitySnapshot(entity);
	}

	/// <summary>
	/// Puts the entity's simulation back as it was when <see cref="CaptureSnapshot"/> took <paramref name="snapshot"/>,
	/// silently: no event, callback or graph node runs, and no cue executes.
	/// </summary>
	/// <remarks>
	/// <para>Active effects, abilities and ability instances come back as the same objects, so the handles that point
	/// at them are valid again, and ones added since the snapshot go, with their handles freed and none of their
	/// removal or end callbacks run. The presentation pass after the restore shows only what changed.</para>
	/// <para>Persistent cues follow the restore. Those of active effects and running Cue nodes the restore takes away
	/// are removed, as interrupted, those of ones it brings back are applied with the parameters they were last shown
	/// with, and those of ones it keeps are updated when their parameters changed.</para>
	/// <para>The restore happens in three steps. Everything on the entity that holds something outside itself - each
	/// active effect and its components, each granted ability's trigger, each running state node of its graphs - lets
	/// go of it, newest first. Then the state is put back. Then everything takes hold again, oldest first, in the order
	/// it first did across the entity's effects, abilities and graphs, so handlers that share an event run in the same
	/// order as before. A hook that throws keeps neither the others from running nor the restore from completing, and
	/// the first exception is rethrown after.</para>
	/// <para>Restore it from the host, between ticks, like <see cref="CaptureSnapshot"/>.</para>
	/// </remarks>
	/// <param name="entity">The entity to restore.</param>
	/// <param name="snapshot">A snapshot taken from <paramref name="entity"/>.</param>
	/// <exception cref="ArgumentException">Thrown when the snapshot was taken from another entity.</exception>
	/// <exception cref="InvalidOperationException">Thrown while the entity's abilities, effects or attributes are
	/// changing.</exception>
	public static void RestoreSnapshot(IForgeEntity entity, EntitySnapshot snapshot)
	{
		if (snapshot.Entity != entity)
		{
			throw new ArgumentException("The snapshot was taken from another entity.", nameof(snapshot));
		}

		ThrowIfCannotRestore([entity], [snapshot]);
		RestoreSnapshots([entity], [snapshot])?.Throw();
	}

	/// <summary>
	/// Hashes the entity's simulation into 64 bits that come out the same on every machine whose copy of the entity is
	/// in the same state: a cheap way for a client and a server to check that they agree about an entity at a tick.
	/// </summary>
	/// <remarks>
	/// <para>It covers what <see cref="CaptureSnapshot"/> captures: attributes, tags, active effects, granted abilities
	/// with their running graphs, shared variables, input, random, body to a thousandth of a unit, and outside state.
	/// Another entity that an effect or a variable points at counts by its <see cref="IForgeEntity.NetworkId"/>, or
	/// as local when it has none, so two machines agree as long as they name entities the same. For a whole world,
	/// where entities without ids can count by their place, see <see cref="WorldHistory.ChecksumAt"/>.</para>
	/// <para>Take it from the host, between ticks, like <see cref="CaptureSnapshot"/>.</para>
	/// </remarks>
	/// <param name="entity">The entity to hash.</param>
	/// <returns>The checksum.</returns>
	/// <exception cref="InvalidOperationException">Thrown while the entity's abilities, effects or attributes are
	/// changing.</exception>
	public static ulong Checksum(IForgeEntity entity)
	{
		EntitySnapshot snapshot = CaptureSnapshot(entity);
		var checksum = new StateChecksum([]);

		checksum.Open("Entity");
		snapshot.Write(checksum);
		checksum.Close();

		return checksum.Value;
	}

	/// <summary>
	/// Ends the entity for good, as when the object that hosts it is destroyed: it lets go of everything it holds, and
	/// everything that holds it lets go of it.
	/// </summary>
	/// <remarks>
	/// <para>In order: every ability is cleared, its running instances cancelled and its triggers no longer listening;
	/// every active effect is removed the way a removal through <see cref="EffectsManager"/> removes it, with
	/// <see cref="EffectRemovalReason.Destroyed"/>, so its components, the manager's events and its persistent cues, as
	/// interrupted, all learn it ended; and its <see cref="IForgeEntity.Input"/> lets go of every action, for another
	/// entity reading it.</para>
	/// <para>From then on no effect applies to the entity and no ability is granted to it, so a completion effect a
	/// removal applies or an ability an ending one grants doesn't outlive the teardown; a grant returns an invalid
	/// handle. Every effect a removal callback removes meanwhile ends as destroyed too. Effects it applied to other
	/// entities keep running on them. Its mover and state hook are the host's to drop.</para>
	/// <para>A shared <see cref="Effect"/> holds every application of it that is still active, so an entity dropped
	/// with effects still on it stays reachable through them unless it's torn down. Don't tear down an entity a
	/// <see cref="WorldHistory"/> keeps in limbo: it has let go of everything already, and its cues ended then.</para>
	/// <para>Tear it down from the host, between ticks, like <see cref="CaptureSnapshot"/>. A listener that throws does
	/// not keep the rest from ending, and the first exception is rethrown after.</para>
	/// </remarks>
	/// <param name="entity">The entity to tear down.</param>
	/// <exception cref="InvalidOperationException">Thrown while the entity's abilities, effects or attributes are
	/// changing.</exception>
	public static void Teardown(IForgeEntity entity)
	{
		if (entity.Abilities.IsChanging || entity.EffectsManager.IsChanging || entity.Attributes.IsChanging)
		{
			throw new InvalidOperationException(
				"An entity cannot be torn down while its abilities, effects or attributes are changing. Tear it down " +
				"from the host, between ticks.");
		}

		ExceptionDispatchInfo? failure = null;

		try
		{
			entity.Abilities.Teardown();
		}
		catch (Exception exception)
		{
			failure = ExceptionDispatchInfo.Capture(exception);
		}

		try
		{
			entity.EffectsManager.Teardown();
		}
		catch (Exception exception)
		{
			failure ??= ExceptionDispatchInfo.Capture(exception);
		}

		entity.Input?.Clear();
		failure?.Throw();
	}

	// Puts several entities back as one. Every hold of the detaching entities lets go, newest first across all of them,
	// each snapshot puts its entity's state back, then every hold of the snapshots' entities takes hold again, oldest
	// first across all of them, so handlers sharing an event run in the order they first took hold in, whichever entity
	// they belong to. With no snapshots, the detaching entities only let go. The persistent cues held then follow what
	// changed; a forgotten entity's go with it, untouched, since its host object may be gone. Callers check the
	// entities first with ThrowIfCannotRestore, and the first exception a hook or a cue handler threw is handed back.
	internal static ExceptionDispatchInfo? RestoreSnapshots(
		IReadOnlyList<IForgeEntity> detaching,
		IReadOnlyList<EntitySnapshot> snapshots,
		IReadOnlyCollection<IForgeEntity>? forgotten = null)
	{
		ExceptionDispatchInfo? failure = null;
		List<EntityHold> holds = [];

		foreach (IForgeEntity entity in detaching)
		{
			if (forgotten?.Contains(entity) != true)
			{
				AddHolds(entity, holds);
			}
		}

		holds.Sort(static (x, y) => x.Order.CompareTo(y.Order));
		List<PersistentCue> cuesBefore = PersistentCues(holds);

		foreach (IForgeEntity entity in forgotten ?? [])
		{
			AddHolds(entity, holds);
		}

		holds.Sort(static (x, y) => x.Order.CompareTo(y.Order));

		for (int i = holds.Count - 1; i >= 0; i--)
		{
			try
			{
				holds[i].Detach();
			}
			catch (Exception exception)
			{
				failure ??= ExceptionDispatchInfo.Capture(exception);
			}
		}

		holds.Clear();

		foreach (EntitySnapshot snapshot in snapshots)
		{
			try
			{
				ExceptionDispatchInfo? stateFailure = snapshot.RestoreState();
				failure ??= stateFailure;
			}
			catch (Exception exception)
			{
				// What came back still takes hold again.
				failure ??= ExceptionDispatchInfo.Capture(exception);
			}

			AddHolds(snapshot.Entity, holds);
		}

		holds.Sort(static (x, y) => x.Order.CompareTo(y.Order));

		foreach (EntityHold hold in holds)
		{
			try
			{
				hold.Attach();
			}
			catch (Exception exception)
			{
				failure ??= ExceptionDispatchInfo.Capture(exception);
			}
		}

		List<PersistentCue> cuesAfter = PersistentCues(holds);

		if (cuesBefore.Count > 0 || cuesAfter.Count > 0)
		{
			ExceptionDispatchInfo? cueFailure = CuesManager.Reconcile(cuesBefore, cuesAfter);
			failure ??= cueFailure;
		}

		return failure;
	}

	// Advances the entities by one fixed tick. The first exception of it is kept, after one kept already.
	internal static void Tick(
		IReadOnlyList<IForgeEntity> entities,
		long tick,
		double fixedDeltaTime,
		ref ExceptionDispatchInfo? failure)
	{
		// An array or a list is walked without boxing an enumerator, as it is every tick; a list still throws if it
		// changes while it's walked, as through the interface.
		if (entities is IForgeEntity[] array)
		{
			foreach (IForgeEntity entity in array)
			{
				BeginTick(entity, tick);
			}

			foreach (IForgeEntity entity in array)
			{
				RunStages(entity, fixedDeltaTime, ref failure);
			}

			return;
		}

		if (entities is List<IForgeEntity> list)
		{
			foreach (IForgeEntity entity in list)
			{
				BeginTick(entity, tick);
			}

			foreach (IForgeEntity entity in list)
			{
				RunStages(entity, fixedDeltaTime, ref failure);
			}

			return;
		}

		foreach (IForgeEntity entity in entities)
		{
			BeginTick(entity, tick);
		}

		foreach (IForgeEntity entity in entities)
		{
			RunStages(entity, fixedDeltaTime, ref failure);
		}
	}

	// Throws if one of the entities can't let go, or one of the snapshots can't be put back, so a caller can act
	// between the check and the restore.
	internal static void ThrowIfCannotRestore(
		IReadOnlyList<IForgeEntity> detaching,
		IReadOnlyList<EntitySnapshot> snapshots)
	{
		foreach (IForgeEntity entity in detaching)
		{
			ThrowIfChanging(entity, "restored");
		}

		foreach (EntitySnapshot snapshot in snapshots)
		{
			ThrowIfChanging(snapshot.Entity, "restored");
		}
	}

	// What a predicting client and the server compare of the entity, hashed the same way on both: see PredictionScope.
	internal static ulong PredictionChecksum(EntitySnapshot snapshot, PredictionScope scope)
	{
		// Taken every tick on both machines, so one checksum per thread is reused. It's out of its slot while in use,
		// so a checksum taken meanwhile makes its own.
		StateChecksum checksum = _predictionChecksum ?? new StateChecksum([]);
		_predictionChecksum = null;
		checksum.Reset();
		checksum.Open("Entity");
		snapshot.Write(checksum, scope);
		checksum.Close();
		ulong value = checksum.Value;
		_predictionChecksum = checksum;
		return value;
	}

	// The persistent cues the entity's effects and running Cue nodes hold applied.
	internal static List<PersistentCue> PersistentCues(IForgeEntity entity)
	{
		List<EntityHold> holds = [];
		AddHolds(entity, holds);
		return PersistentCues(holds);
	}

	private static void RunStages(IForgeEntity entity, double fixedDeltaTime, ref ExceptionDispatchInfo? failure)
	{
		EffectsManager effects = entity.EffectsManager;
		bool advancing = effects.IsAdvancing;
		EntityAbilities? outer = Advancing;
		effects.IsAdvancing = true;
		Advancing = entity.Abilities;

		if (entity.Input is EntityInput input)
		{
			input.BeginInputStage();
			RunStage(static (x, raised) => raised.RaiseEvents(x), entity, input, ref failure);
			RunStage(static (x, bound) => x.Abilities.ActivateBoundAbilities(bound), entity, input, ref failure);
		}

		RunStage(static (x, step) => x.Mover?.Move(step), entity, fixedDeltaTime, ref failure);
		RunStage(static (x, step) => x.EffectsManager.UpdateEffects(step), entity, fixedDeltaTime, ref failure);
		RunStage(static (x, step) => x.Abilities.FixedUpdateAbilities(step), entity, fixedDeltaTime, ref failure);
		RunStage(static (x, step) => x.Shots?.Advance(step), entity, fixedDeltaTime, ref failure);
		effects.EndAdvance();
		effects.IsAdvancing = advancing;
		Advancing = outer;
	}

	private static void RunStage<TArgument>(
		Action<IForgeEntity, TArgument> stage,
		IForgeEntity entity,
		TArgument argument,
		ref ExceptionDispatchInfo? failure)
	{
		try
		{
			stage(entity, argument);
		}
		catch (Exception exception)
		{
			failure ??= ExceptionDispatchInfo.Capture(exception);
		}
	}

	private static void ThrowIfChanging(IForgeEntity entity, string action)
	{
		if (entity.Abilities.IsChanging || entity.EffectsManager.IsChanging || entity.Attributes.IsChanging)
		{
			throw new InvalidOperationException(
				$"An entity snapshot cannot be {action} while the entity's abilities, effects or attributes are " +
				"changing. Take and restore snapshots from the host, between ticks.");
		}
	}

	private static void AddHolds(IForgeEntity entity, List<EntityHold> holds)
	{
		entity.EffectsManager.AddHolds(holds);
		entity.Abilities.AddHolds(holds);
	}

	private static List<PersistentCue> PersistentCues(List<EntityHold> holds)
	{
		List<PersistentCue> cues = [];

		foreach (EntityHold hold in holds)
		{
			hold.AddPersistentCues(cues);
		}

		return cues;
	}
}
