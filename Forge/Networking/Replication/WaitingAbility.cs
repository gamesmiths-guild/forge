// Copyright © Gamesmiths Guild.

using Gamesmiths.Forge.Abilities;

namespace Gamesmiths.Forge.Networking.Replication;

// An ability that waits to answer its trigger's tag, as the server names it to the entity's owner: by a hash of its
// name, as a spawn's key does, and the id of the entity that granted it.
internal readonly record struct WaitingAbility(uint Ability, uint SourceId)
{
	public static WaitingAbility Of(Ability ability)
	{
		return new WaitingAbility(
			(uint)Fnv64.Add(Fnv64.Offset, ability.AbilityData.Name),
			ability.SourceEntity?.NetworkId.Value ?? 0);
	}
}
