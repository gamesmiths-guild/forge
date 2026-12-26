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
				&& (granted.State.TriggerTagState == Ability.TriggerTagState.Appeared)
					!= Waits(granted.Ability, abilities, waiting))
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
			if (handle.Ability is { FollowsTag: true } ability)
			{
				ability.TakeServerTriggerTag(waits: waiting is not null && Waits(ability, abilities, waiting));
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

	// Whether the server says the ability waits, one of those the entity had. What the server says of a source nothing
	// here has the id of goes to one granted by a spawn it has yet to confirm, before one without a source, which may
	// have one there that this client lacks.
	private static bool Waits(Ability ability, IEnumerable<Ability> abilities, HashSet<WaitingAbility> waiting)
	{
		var here = WaitingAbility.Of(ability);

		if (waiting.Contains(here))
		{
			return true;
		}

		if (here.SourceId != 0)
		{
			return false;
		}

		int unknown = waiting.Count(x => x.Ability == here.Ability && !abilities.Any(y => WaitingAbility.Of(y) == x));
		int unconfirmed = abilities.Count(x => x.SourceEntity is not null && WaitingAbility.Of(x) == here);
		return unknown > (ability.SourceEntity is null ? unconfirmed : 0);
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
