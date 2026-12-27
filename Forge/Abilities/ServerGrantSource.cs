// Copyright © Gamesmiths Guild.
namespace Gamesmiths.Forge.Abilities;

// Grants what the server says an entity has, on the client predicting the entity, whatever grants it there.
internal sealed class ServerGrantSource(bool isInhibited) : IAbilityGrantSource
{
	public bool IsInhibited { get; } = isInhibited;

	public AbilityDeactivationPolicy RemovalPolicy => AbilityDeactivationPolicy.CancelImmediately;

	public AbilityDeactivationPolicy InhibitionPolicy => AbilityDeactivationPolicy.CancelImmediately;
}
