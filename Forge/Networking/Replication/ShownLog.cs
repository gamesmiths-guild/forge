// Copyright © Gamesmiths Guild.

using Gamesmiths.Forge.Core;
using Gamesmiths.Forge.Tags;

namespace Gamesmiths.Forge.Networking.Replication;

// What the ticks of the entities a client predicts showed once as they ran: the cues they executed and the presentation
// actions of their graphs. A correction runs ticks again, and shows only what they have more of than they showed.
internal sealed class ShownLog(PredictionTimeline timeline)
{
	private readonly List<Shown> _shown = [];

	// Notes a cue that executes. Returns whether it plays: as its tick runs again, not when it already did.
	public bool Shows(Tag cue, IForgeEntity? target, bool again)
	{
		return Shows(new Shown(cue, null, 0, target), again);
	}

	// Notes an action that executes in a run of the entity's ability, by its node's index: each run can have a graph of
	// its own. Returns whether it shows.
	public bool Shows(string ability, int action, IForgeEntity entity, bool again)
	{
		return Shows(new Shown(default, ability, action, entity), again);
	}

	// After a rollback to the tick, what the ticks since showed can be what they show now.
	public void Rewind(long tick)
	{
		for (int i = 0; i < _shown.Count; i++)
		{
			_shown[i] = _shown[i] with { IsOpen = _shown[i].Tick > tick };
		}
	}

	private bool Shows(Shown shown, bool again)
	{
		shown = shown with { Tick = timeline.Advancing ?? (timeline.CurrentTick + 1) };

		// It can come in another tick than the first time, as with a press the server got later.
		for (int i = 0; again && i < _shown.Count; i++)
		{
			if (_shown[i].IsOpen && _shown[i].IsSame(shown))
			{
				_shown[i] = shown;
				return false;
			}
		}

		while (_shown.Count > 0 && _shown[0].Tick < timeline.OldestTick)
		{
			_shown.RemoveAt(0);
		}

		_shown.Add(shown);
		return true;
	}

	private readonly record struct Shown(
		Tag Cue,
		string? Ability,
		int Action,
		IForgeEntity? Entity,
		long Tick = 0,
		bool IsOpen = false)
	{
		public bool IsSame(Shown other)
		{
			return Cue == other.Cue
				&& Ability == other.Ability
				&& Action == other.Action
				&& Entity == other.Entity;
		}
	}
}
