// Copyright © Gamesmiths Guild.

using System.Runtime.ExceptionServices;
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
	public ServerChanges<HashSet<Tag>> BlockedChanges { get; } = new((x, y) => x.SetEquals(y));

	// The server's changes to the entity's abilities, each with all of them in the order they were granted.
	public ServerChanges<AbilityState[]> AbilityChanges { get; } = new((x, y) => x.SequenceEqual(y));

	// How many of those the server made up to the newest heard of.
	public uint AbilityChangesHeard { get; private set; }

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

	// Whether the abilities a tick left here are the ones the server says, standing as they do there.
	public static bool HasAbilitiesAsServer(
		EntitySnapshot snapshot,
		AbilityState[] server,
		PredictionScope scope,
		Func<NetworkEntityId, IForgeEntity?> resolve)
	{
		GrantedAbilitySnapshot[] here = Array.FindAll(snapshot.Abilities.Abilities, x => scope.Lists(x.Ability));
		Ability?[] matches = MatchAbilities(server, [.. here.Select(x => x.Ability)], scope, resolve);

		if (here.Length != server.Length)
		{
			return false;
		}

		for (int i = 0; i < here.Length; i++)
		{
			Ability ability = here[i].Ability;
			Ability.Snapshot state = here[i].State;

			if (matches[i] != ability
				|| state.Level != server[i].Level
				|| state.IsInhibited != server[i].IsInhibited
				|| !EntityAbilities.AreGrantsAs(here[i].GrantSources, server[i].Grants)
				|| (ability.FollowsTag
					&& ability.IsPredictable()
					&& state.TriggerTagState != Ability.TriggerTagState.Absent
					&& (state.TriggerTagState == Ability.TriggerTagState.Appeared) != server[i].Waits))
			{
				return false;
			}
		}

		return true;
	}

	// The ability here that each of the server's is, or null for one that isn't here. Each is known by the server's
	// number for it from the first time it's matched, by what it is and what granted it.
	public static Ability?[] MatchAbilities(
		AbilityState[] server,
		IReadOnlyList<Ability> here,
		PredictionScope scope,
		Func<NetworkEntityId, IForgeEntity?> resolve)
	{
		var matches = new Ability?[server.Length];
		Match((state, ability) => ability.ServerNumber == state.Number);
		Match((state, ability) => ability.ServerNumber == 0
			&& ability.Ownership.SourceId.Value == state.SourceId
			&& (state.SourceId != 0 || (!HasUnnamedSource(ability) && !state.HasUnnamedSource)));

		// One granted by a spawn this client made, whose id it may have yet to hear.
		Match((state, ability) => ability.ServerNumber == 0
			&& state.SourceKey is not null
			&& state.SourceKey == KeyOf(ability));

		// One from a source with no id here, nor on the server or only there, by the grant.
		Match((state, ability) => ability.ServerNumber == 0
			&& HasUnnamedSource(ability)
			&& state.GrantKey == ability.GrantKey
			&& (state.HasUnnamedSource
				|| (state.SourceId != 0
					&& state.SourceKey is null
					&& KeyOf(ability) is null
					&& resolve(new NetworkEntityId(state.SourceId)) is null)));
		return matches;

		void Match(Func<AbilityState, Ability, bool> isSame)
		{
			for (int i = 0; i < server.Length; i++)
			{
				AbilityState state = server[i];

				if (matches[i] is null
					&& here.FirstOrDefault(x => scope.IndexOf(x) == state.Asset
						&& isSame(state, x)
						&& !matches.Contains(x)) is Ability ability)
				{
					matches[i] = ability;
					ability.ServerNumber = state.Number;
				}
			}
		}

		static SpawnKey? KeyOf(Ability ability)
		{
			return ability.SourceEntity?.EffectsManager.Spawn?.Key;
		}

		static bool HasUnnamedSource(Ability ability)
		{
			return !ability.Ownership.SourceId.IsValid
				&& (ability.SourceEntity is not null || ability.Ownership.HasUnnamedSource);
		}
	}

	public void NoteBlocked(ServerChanges<HashSet<Tag>>.Change change)
	{
		if (!BlockedChanges.Note(change))
		{
			return;
		}

		ChangesCheckFrom = Math.Min(ChangesCheckFrom, change.After);

		BlockedAbilityTags.Clear();
		BlockedAbilityTags.UnionWith(BlockedChanges[^1].Value);
	}

	public void NoteAbilities(uint sequence, ServerChanges<AbilityState[]>.Change change)
	{
		AbilityChangesHeard = sequence + 1;

		if (AbilityChanges.Note(change))
		{
			ChangesCheckFrom = Math.Min(ChangesCheckFrom, change.After);
		}
	}

	// The abilities the server says a tick left, or null for a tick it hasn't told of. A packet with the entity's state
	// tells of any the server has, so with none heard of there are none.
	public AbilityState[]? AbilitiesAt(long tick)
	{
		if (tick > StateTick)
		{
			return null;
		}

		return AbilityChanges.Count > 0 ? AbilityChanges.At(tick) : [];
	}

	// The ability's ownership, with the source the server names for it when the one it has here has no id, unless
	// that's a spawn this client still predicts, which gets the server's id as the server confirms it.
	public EffectOwnership OwnershipOf(Ability ability)
	{
		if (ability.SourceEntity is null or { NetworkId.IsValid: false, EffectsManager.IsPredicted: false }
			&& ability.ServerNumber != 0
			&& AbilityChanges.Count > 0
			&& Array.Find(AbilityChanges[^1].Value, x => x.Number == ability.ServerNumber) is { SourceId: not 0 } state)
		{
			return ability.Ownership with
			{
				Source = null,
				MissingSource = new NetworkEntityId(state.SourceId),
				HasUnnamedSource = false,
			};
		}

		return ability.Ownership;
	}

	public Ability? AbilityOf(uint serverNumber)
	{
		return Entity.Abilities.GrantOrder.Find(x => x.Ability!.ServerNumber == serverNumber)?.Ability;
	}

	// The change that granted the ability on the server, of the ones the timeline can go back to.
	public ServerChanges<AbilityState[]>.Change? GrantOf(uint serverNumber)
	{
		for (int i = 0; i < AbilityChanges.Count; i++)
		{
			if (Array.Exists(AbilityChanges[i].Value, x => x.Number == serverNumber))
			{
				return AbilityChanges[i];
			}
		}

		return null;
	}

	// Whether a run the server still has is of the ability. One it didn't have yet as a tick was over, it granted in
	// the next, which started the run.
	public bool RunsAlready(Ability ability)
	{
		return Runs.Values.Any(x => x.AbilityNumber == ability.ServerNumber);
	}

	// Has the abilities stand with their runs and tags as the server's did once the tick was over, for a tick it has
	// told of: one it leaves to finish its run goes after it here too, and each trigger has answered its tag or not. A
	// tag that isn't here yet has nothing to answer. A handler that throws doesn't keep the rest from it.
	public void SettleRuns(long tick, ref ExceptionDispatchInfo? failure)
	{
		if (State != PredictionState.InWorld)
		{
			return;
		}

		foreach (AbilityState server in AbilitiesAt(tick) ?? [])
		{
			if (AbilityOf(server.Number) is not Ability ability)
			{
				continue;
			}

			ability.TakeServerTriggerTag(server.Waits);

			if (server.Grants.IsLeaving)
			{
				try
				{
					Entity.Abilities.LeaveForServer(ability);
				}
				catch (Exception exception)
				{
					failure ??= ExceptionDispatchInfo.Capture(exception);
				}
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

	public readonly record struct ServerAttribute(int CurrentValue, int BaseValue, int Min, int Max);

	// A run the server started from outside the entity's ticks, after the tick it started after.
	public readonly record struct ServerRun(
		uint AbilityNumber,
		uint TargetId,
		int Level,
		float Magnitude,
		long AfterTick);
}
