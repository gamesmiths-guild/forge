// Copyright © Gamesmiths Guild.

using Gamesmiths.Forge.Effects;
using Gamesmiths.Forge.Tags;

namespace Gamesmiths.Forge.Networking.Replication;

// An effect the server says is on a predicted entity, as it last said, with when it landed for one from outside.
internal sealed class ServerEffect(
	EffectData data,
	EffectApplicationContext? context,
	bool knowsContext,
	bool fromOutside,
	long afterTick)
{
	public EffectData Data { get; } = data;

	public EffectApplicationContext? Context { get; } = context;

	// Whether that's what it was applied with. If not, it was with data the server can't send.
	public bool KnowsContext { get; } = knowsContext;

	public bool FromOutside { get; } = fromOutside;

	// The tick the effect landed after, for one from outside.
	public long AfterTick { get; } = afterTick;

	public int Level { get; set; }

	// The level of the effect itself, which the level it's applied at doesn't always follow.
	public int EffectLevel { get; set; }

	public int StackCount { get; set; }

	public bool IsInhibited { get; set; }

	public bool IsTimed { get; set; }

	public long EndTick { get; set; }

	// How long before that tick's end it ends.
	public float EndEarly { get; set; }

	// The tick a periodic effect next executes in as of another, and how long before that tick's end it's due.
	public long? NextTick { get; set; }

	public float NextEarly { get; set; }

	public long ClockTick { get; set; }

	public uint OwnerId { get; set; }

	public uint SourceId { get; set; }

	// How many times a stack handed it to another owner, since one that isn't networked has no id to tell it by.
	public int Handovers { get; set; }

	public int ExecutionCount { get; set; }

	public KeyValuePair<Tag, float>[] SetByCallers { get; set; } = [];

	// The values the application keeps that its effect's changed from since.
	public KeyValuePair<Tag, float>[] KeptSetByCallers { get; set; } = [];

	// The values the application keeps of the attributes it took a snapshot of.
	public KeyValuePair<AttributeSnapshotKey, int>[] KeptAttributes { get; set; } = [];

	// Whether both can be applications of the same effect.
	public bool CanShareEffectWith(ServerEffect other)
	{
		return EffectLevel == other.EffectLevel
			&& OwnerId == other.OwnerId
			&& SourceId == other.SourceId
			&& (OwnerId != 0 || Handovers == other.Handovers)
			&& SetByCallers.Length == other.SetByCallers.Length
			&& Array.TrueForAll(SetByCallers, x => Array.IndexOf(other.SetByCallers, x) >= 0);
	}
}
