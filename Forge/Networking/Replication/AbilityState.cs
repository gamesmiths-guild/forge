// Copyright © Gamesmiths Guild.

using Gamesmiths.Forge.Abilities;
using Gamesmiths.Forge.Core;

namespace Gamesmiths.Forge.Networking.Replication;

// What the server tells an entity's owner of one of its abilities: a number of its own on that entity, its index in the
// asset registry, the id of what granted it or whether that has none, the key of the owner's own spawn that did or,
// from another source, of the grant, its level, whether it's inhibited and still runs, whether it has a permanent
// grant, whether what else grants it is inhibited, or null for nothing, and whether it waits to answer its trigger's
// tag.
internal readonly record struct AbilityState(
	uint Number,
	int Asset,
	uint SourceId,
	bool HasUnnamedSource,
	SpawnKey? SourceKey,
	GrantKey? GrantKey,
	int Level,
	bool IsInhibited,
	bool RunsInhibited,
	bool IsPermanent,
	bool? IsRestInhibited,
	bool Waits)
{
	// Whether it goes once its run ends.
	public bool IsLeaving => !IsPermanent && IsRestInhibited is null;

	public static AbilityState Of(Ability ability, int asset, PeerId owner)
	{
		uint sourceId = ability.Ownership.SourceId.Value;

		// Another player's stays the server's to know, as the spawn's random is seeded with it.
		SpawnKey? sourceKey = sourceId != 0
			&& ability.SourceEntity?.EffectsManager.Spawn is PredictedSpawn spawn
			&& spawn.Owner == owner
				? spawn.Key
				: null;

		// The entity itself is known to its owner by its id.
		bool needsKey = sourceKey is null && ability.SourceEntity is not null && ability.SourceEntity != ability.Owner;

		EntityAbilities abilities = ability.Owner.Abilities;

		return new AbilityState(
			ability.Number,
			asset,
			sourceId,
			sourceId == 0 && ability.SourceEntity is not null,
			sourceKey,
			needsKey ? ability.GrantKey : null,
			ability.Level,
			ability.IsInhibited,
			ability.IsInhibited && ability.IsActive,
			abilities.IsPermanent(ability),
			abilities.IsRestInhibited(ability),
			ability.WaitsForTag);
	}

	// Whether it's the same ability from the same source.
	public bool Describes(in AbilityState other)
	{
		return Number == other.Number
			&& Asset == other.Asset
			&& SourceId == other.SourceId
			&& HasUnnamedSource == other.HasUnnamedSource
			&& SourceKey == other.SourceKey
			&& GrantKey == other.GrantKey;
	}
}
