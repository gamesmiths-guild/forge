// Copyright © Gamesmiths Guild.

using Gamesmiths.Forge.Core;

namespace Gamesmiths.Forge.Abilities;

// The data the server started a run with, for the client predicting the owner to start it with too.
internal interface IServerActivation
{
	// Whether a run here started with the same data, as it travels: what arrived can be rounded, or of a type without
	// an equality of its own.
	bool HasDataOf(AbilityBehaviorContext? context);

	AbilityInstance? Activate(
		Ability ability,
		IForgeEntity? abilityTarget,
		float magnitude,
		out AbilityActivationFailures failureFlags);
}
