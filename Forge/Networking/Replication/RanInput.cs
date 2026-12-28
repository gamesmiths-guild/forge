// Copyright © Gamesmiths Guild.

using Gamesmiths.Forge.Core;

namespace Gamesmiths.Forge.Networking.Replication;

// Ticks in a row that an entity ran with other input than its owner's command for each, and the frame the first of them
// had. The others held it, with no presses, releases or events of their own.
internal readonly record struct RanInput(long First, long Last, InputFrame Frame)
{
	public InputFrame At(long tick)
	{
		return tick == First ? Frame : Frame.WithoutEdges();
	}

	public RanInput From(long tick)
	{
		return tick <= First ? this : new RanInput(tick, Last, Frame.WithoutEdges());
	}
}
