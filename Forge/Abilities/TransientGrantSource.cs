// Copyright © Gamesmiths Guild.
namespace Gamesmiths.Forge.Abilities;

internal sealed class TransientGrantSource(bool isFromOutside) : IAbilityGrantSource
{
	// Whether it came from outside the entity's own tick, where the client predicting the entity activates nothing.
	public bool IsFromOutside { get; } = isFromOutside;

	public bool IsInhibited => false;

	public AbilityDeactivationPolicy RemovalPolicy => AbilityDeactivationPolicy.RemoveOnEnd;

	public AbilityDeactivationPolicy InhibitionPolicy => AbilityDeactivationPolicy.Ignore;
}
