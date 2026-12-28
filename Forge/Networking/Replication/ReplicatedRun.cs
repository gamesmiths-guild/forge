// Copyright © Gamesmiths Guild.

using Gamesmiths.Forge.Abilities;

namespace Gamesmiths.Forge.Networking.Replication;

// A run of an ability an entity's owner predicts. The owner runs it too, so it hears only of its start and its end: it
// takes in one it didn't start itself, and ends one the server doesn't have.
internal sealed class ReplicatedRun(uint id, AbilityInstance run, int dataCodec, long tick)
{
	public uint Id { get; } = id;

	public AbilityInstance Run { get; } = run;

	// Whether it started from outside the entity's ticks, where the owner can't have started it.
	public bool IsFromOutside { get; } = run.IsFromOutside;

	// The number of the ability it's a run of.
	public uint AbilityNumber { get; } = run.AbilityNumber;

	public bool HasTarget { get; } = run.Target is not null;

	// None for a target that isn't networked.
	public uint TargetId { get; private set; } = run.TargetId;

	public int Level { get; } = run.Level;

	public float Magnitude { get; } = run.Magnitude;

	// What its behavior started with, or null when it has none.
	public AbilityBehaviorContext? Context { get; } = run.Context;

	// The index of the codec its activation data travels by, in the registry's ActivationData kind, or -1.
	public int DataCodec { get; set; } = dataCodec;

	// The tick before the first that updated the run.
	public long AfterTick { get; } = run.AfterTick;

	// The tick that first ended with it, or with an id for its target, which the owner then hears of as a start again.
	public long StartedStamp { get; private set; } = tick;

	// The tick it was seen gone as over, which it's kept from until the owner has heard.
	public long? EndedStamp { get; private set; }

	// The tick it ended after, or in.
	public long EndedAfterTick { get; private set; }

	public void FollowTarget(long tick)
	{
		if (TargetId != Run.TargetId)
		{
			TargetId = Run.TargetId;
			StartedStamp = tick;
		}
	}

	public void End(long tick)
	{
		EndedStamp = tick;
		EndedAfterTick = Math.Min(Run.EndedAfterTick ?? tick, tick);
	}
}
