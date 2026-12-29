// Copyright © Gamesmiths Guild.

using Gamesmiths.Forge.Core;

namespace Gamesmiths.Forge.Abilities;

// Untyped data is an event's that was raised without its type, which the behavior finds only in its context.
internal sealed class ServerActivation<TData>(TData data, bool isTyped) : IServerActivation
{
	public object? Data => data;

	public AbilityInstance? Activate(
		Ability ability,
		IForgeEntity? abilityTarget,
		float magnitude,
		out AbilityActivationFailures failureFlags)
	{
		return isTyped
			? ability.Activate(abilityTarget, data, magnitude, true, out failureFlags)
			: ability.Activate(abilityTarget, magnitude, data, true, out failureFlags);
	}
}
