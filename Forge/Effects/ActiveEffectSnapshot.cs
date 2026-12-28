// Copyright © Gamesmiths Guild.

using Gamesmiths.Forge.Cues;
using Gamesmiths.Forge.Tags;

namespace Gamesmiths.Forge.Effects;

// An active effect as an entity snapshot took it: its timing, stacks and inhibition, a copy of its evaluation, the
// ownership, level and set by caller values of the effect it applies, what each component instance captured, and what
// its applied cues were shown with.
internal sealed record ActiveEffectSnapshot(
	double RemainingDuration,
	double NextPeriodicTick,
	double InternalTime,
	int ExecutionCount,
	int Handovers,
	int StackCount,
	bool IsInhibited,
	EffectEvaluatedData EffectEvaluatedData,
	EffectOwnership EffectOwnership,
	int EffectLevel,
	KeyValuePair<Tag, float>[] EffectDataTags,
	object?[] Components,
	CueParameters[]? AppliedCues);
