// Copyright © Gamesmiths Guild.

using Gamesmiths.Forge.Abilities;
using Gamesmiths.Forge.Core;
using Gamesmiths.Forge.Effects;
using Gamesmiths.Forge.Tags;

namespace Gamesmiths.Forge.Networking.Replication;

// Where an entity a client predicts is on the client's timeline.
internal enum PredictionState
{
	// Advancing with the timeline.
	InWorld = 0,

	// Freed in the tick being simulated, or since the last one, and out of the simulation once it's recorded.
	Leaving = 1,

	// Out of the simulation, having let go of everything, until something brings it back.
	Limbo = 2,
}

// An entity a client predicts, on the client's timeline: one the server spawned for this client's peer, or one this
// client spawned ahead of the server. It keeps the ticks the client simulated, and what the server last said of the
// entity, which a packet's tick is checked against.
internal sealed class Prediction(
	IForgeEntity entity,
	int attributeCount,
	int capacity,
	double fixedDeltaTime,
	SpawnKey? key)
{
	public IForgeEntity Entity { get; } = entity;

	public EntityHistory History { get; } = new EntityHistory(entity, capacity, fixedDeltaTime);

	// What the server's spawn of one this client made ahead of it is found by.
	public SpawnKey? Key { get; } = key;

	// Gives one this client made the id of the server's spawn of it.
	public Action<NetworkEntityId>? Bind { get; init; }

	// Whether the server spawned it, or its spawn of one this client made arrived.
	public bool IsBound { get; set; }

	public PredictionState State { get; set; }

	// The first tick recorded with it on the timeline, or -1 before it's recorded.
	public long JoinTick { get; set; } = -1;

	// The tick a spawn of the server's began from there, which it joins the timeline at.
	public long? StartTick { get; init; }

	// The first tick recorded without it after it was freed.
	public long? LeaveTick { get; set; }

	// Made by this client and no longer what its timeline makes: no rollback brings it back, but the server's spawn of
	// it does.
	public bool Unconfirmed { get; set; }

	// The base value, minimum and maximum of each attribute, as the server last sent them.
	public ServerAttribute?[] Attributes { get; } = new ServerAttribute?[attributeCount];

	// The tags the server says the entity has.
	public HashSet<Tag> Tags { get; } = [];

	// The tags the server says block the entity's abilities.
	public HashSet<Tag> BlockedAbilityTags { get; } = [];

	// The server's changes to those tags.
	public ServerChanges<Tag> BlockedChanges { get; } = new();

	// The server's changes to the abilities that wait to answer their trigger's tag.
	public ServerChanges<WaitingAbility> WaitingChanges { get; } = new();

	// The oldest tick among the changes heard of since the last check: a correction put the ones before in already,
	// and what it couldn't put right there, checking them again won't.
	public long ChangesCheckFrom { get; set; } = long.MaxValue;

	// The newest tick there was as an effect from outside ended here between ticks, its source coming or going, if one
	// did since the last check.
	public long? LostEffectAfter { get; set; }

	// The effects the server says are on the entity, by instance, for the ones it heard of.
	public Dictionary<uint, ServerEffect> Effects { get; } = [];

	// This machine's copies of the effects that landed on the server's entity from outside its ticks.
	public Dictionary<uint, ActiveEffect> Taken { get; } = [];

	// The runs the server started from outside the entity's ticks, by instance, while they run there.
	public Dictionary<uint, ServerRun> Runs { get; } = [];

	// This machine's runs started for those.
	public Dictionary<uint, AbilityInstance> TakenRuns { get; } = [];

	public QuantizedBody? Body { get; set; }

	public bool HasBody { get; set; }

	public ulong Checksum { get; set; }

	// The tick of the last packet read with the entity's state, or -1 before any.
	public long StateTick { get; set; } = -1;

	// The newest tick the server agreed with, or -1 before any.
	public long ConfirmedTick { get; set; } = -1;

	// Whether the abilities a tick left waiting to answer their trigger's tag here are the ones the server says.
	public static bool WaitsAsServer(EntitySnapshot snapshot, HashSet<WaitingAbility> waiting)
	{
		IEnumerable<Ability> abilities = snapshot.Abilities.Abilities.Select(x => x.Ability);

		foreach (GrantedAbilitySnapshot granted in snapshot.Abilities.Abilities)
		{
			if (granted.Ability.FollowsTag
				&& granted.Ability.IsPredictable()
				&& granted.State.TriggerTagState != Ability.TriggerTagState.Absent
				&& Waits(granted.Ability, abilities, waiting) is bool waits
				&& waits != (granted.State.TriggerTagState == Ability.TriggerTagState.Appeared))
			{
				return false;
			}
		}

		return true;
	}

	public void NoteBlocked(ServerChanges<Tag>.Change change)
	{
		if (!BlockedChanges.Note(change))
		{
			return;
		}

		ChangesCheckFrom = Math.Min(ChangesCheckFrom, change.After);

		BlockedAbilityTags.Clear();
		BlockedAbilityTags.UnionWith(BlockedChanges[^1].Values);
	}

	public void NoteWaiting(ServerChanges<WaitingAbility>.Change change)
	{
		if (WaitingChanges.Note(change))
		{
			ChangesCheckFrom = Math.Min(ChangesCheckFrom, change.After);
		}
	}

	// Has the triggers stand with their tags as the server's did once the tick was over, for a tick it has told of.
	// A tag that isn't here yet has nothing to answer.
	public void SettleTriggers(long tick)
	{
		if (State != PredictionState.InWorld || tick > StateTick)
		{
			return;
		}

		HashSet<WaitingAbility>? waiting = WaitingChanges.At(tick);
		IEnumerable<Ability> abilities = Entity.Abilities.GrantOrder.Select(x => x.Ability!);

		foreach (AbilityHandle handle in Entity.Abilities.GrantOrder)
		{
			if (handle.Ability is { FollowsTag: true } ability
				&& (waiting is null ? false : Waits(ability, abilities, waiting)) is bool waits)
			{
				ability.TakeServerTriggerTag(waits);
			}
		}
	}

	// Whether a rollback to the tick has it come back as the tick left it.
	public bool WasIn(long tick)
	{
		return !Unconfirmed
			&& JoinTick >= 0
			&& JoinTick <= tick
			&& (LeaveTick is null || tick < LeaveTick)
			&& History.Holds(tick);
	}

	// Whether the server says the ability waits, one of those the entity had. Null where there's no telling: it has no
	// source's id to go by, as from a spawn the server has yet to confirm, and what the server says of an id nothing
	// here has may be about it.
	private static bool? Waits(Ability ability, IEnumerable<Ability> abilities, HashSet<WaitingAbility> waiting)
	{
		var here = WaitingAbility.Of(ability);

		if (waiting.Contains(here))
		{
			return true;
		}

		return here.SourceId == 0
			&& waiting.Any(x => x.Ability == here.Ability && !abilities.Any(y => WaitingAbility.Of(y) == x))
				? null
				: false;
	}

	public readonly record struct ServerAttribute(int BaseValue, int Min, int Max);

	// A run the server started from outside the entity's ticks, after the tick it started after.
	public readonly record struct ServerRun(
		AbilityData Data,
		uint TargetId,
		uint SourceId,
		float Magnitude,
		long AfterTick);
}
