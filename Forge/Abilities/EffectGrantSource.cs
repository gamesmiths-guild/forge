// Copyright © Gamesmiths Guild.
using Gamesmiths.Forge.Effects;

namespace Gamesmiths.Forge.Abilities;

internal sealed class EffectGrantSource(
	ActiveEffectHandle effectHandle,
	AbilityDeactivationPolicy removalPolicy,
	AbilityDeactivationPolicy inhibitionPolicy) : IAbilityGrantSource
{
	public ActiveEffectHandle EffectHandle { get; init; } = effectHandle;

	// Known once the effect is over too, which the handle isn't.
	public ActiveEffect Effect { get; } = effectHandle.ActiveEffect!;

	public bool IsInhibited => EffectHandle.IsInhibited;

	public AbilityDeactivationPolicy RemovalPolicy { get; init; } = removalPolicy;

	public AbilityDeactivationPolicy InhibitionPolicy { get; init; } = inhibitionPolicy;
}
