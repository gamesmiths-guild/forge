// Copyright © Gamesmiths Guild.
namespace Gamesmiths.Forge.Abilities;

// Grants what the server says an entity has, on the client predicting the entity: for what only the server has, or in
// the place of what the client should have too and doesn't, until that comes.
internal sealed class ServerGrantSource(bool isInhibited, bool standsIn) : IAbilityGrantSource
{
	public bool StandsIn { get; } = standsIn;

	public bool IsInhibited { get; } = isInhibited;

	public AbilityDeactivationPolicy RemovalPolicy => AbilityDeactivationPolicy.CancelImmediately;

	public AbilityDeactivationPolicy InhibitionPolicy => AbilityDeactivationPolicy.CancelImmediately;
}
