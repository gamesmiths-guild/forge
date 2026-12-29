// Copyright © Gamesmiths Guild.

using Gamesmiths.Forge.Core;

namespace Gamesmiths.Forge.Abilities;

// The data the server started a run with, for the client predicting the owner to start it with too.
internal interface IServerActivation
{
	object? Data { get; }

	AbilityInstance? Activate(
		Ability ability,
		IForgeEntity? abilityTarget,
		float magnitude,
		out AbilityActivationFailures failureFlags);
}
