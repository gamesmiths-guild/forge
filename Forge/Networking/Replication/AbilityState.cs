// Copyright © Gamesmiths Guild.

using Gamesmiths.Forge.Abilities;

namespace Gamesmiths.Forge.Networking.Replication;

// What the server tells an entity's owner of one of its abilities: a number of its own on that entity, its index in the
// asset registry, the id of what granted it or whether that has none, its level, whether it's inhibited and still runs,
// whether it goes once its run ends, and whether it waits to answer its trigger's tag.
internal readonly record struct AbilityState(
	uint Number,
	int Asset,
	uint SourceId,
	bool HasUnnamedSource,
	int Level,
	bool IsInhibited,
	bool RunsInhibited,
	bool IsLeaving,
	bool Waits)
{
	public static AbilityState Of(Ability ability, int asset)
	{
		uint sourceId = ability.Ownership.SourceId.Value;

		return new AbilityState(
			ability.Number,
			asset,
			sourceId,
			sourceId == 0 && ability.SourceEntity is not null,
			ability.Level,
			ability.IsInhibited,
			ability.IsInhibited && ability.IsActive,
			ability.Owner.Abilities.IsLeaving(ability),
			ability.WaitsForTag);
	}

	// Whether it's the same ability from the same source.
	public bool Describes(in AbilityState other)
	{
		return Number == other.Number
			&& Asset == other.Asset
			&& SourceId == other.SourceId
			&& HasUnnamedSource == other.HasUnnamedSource;
	}
}
