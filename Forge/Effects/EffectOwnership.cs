// Copyright © Gamesmiths Guild.

using Gamesmiths.Forge.Core;
using Gamesmiths.Forge.Effects.Components;
using Gamesmiths.Forge.Effects.Magnitudes;

namespace Gamesmiths.Forge.Effects;

/// <summary>
/// The context of the effect, representing who caused the effect using what.
/// </summary>
/// <param name="Owner">Who triggered the action that caused the effect.</param>
/// <param name="Source">What object or entity actually caused the effect.</param>
public readonly record struct EffectOwnership(IForgeEntity? Owner, IForgeEntity? Source)
{
	// What the server says the owner and source are, on a client that has no entity of that id.
	internal NetworkEntityId MissingOwner { get; init; }

	internal NetworkEntityId MissingSource { get; init; }

	// Whether the server says there is a source, but one that isn't networked, which a client can't tell from another.
	internal bool HasUnnamedSource { get; init; }

	// The ids every machine knows the owner and source by, none for an entity that isn't networked.
	internal NetworkEntityId OwnerId => Owner?.NetworkId ?? MissingOwner;

	internal NetworkEntityId SourceId => Source?.NetworkId ?? MissingSource;

	// Whether there is an owner or a source that this client has no entity of.
	internal bool IsOwnerMissing => Owner is null && MissingOwner.IsValid;

	internal bool IsSourceMissing => Source is null && MissingSource.IsValid;

	internal NetworkEntityId MissingId(AttributeCaptureSource source)
	{
		return source switch
		{
			AttributeCaptureSource.Source when Source is null => MissingSource,
			AttributeCaptureSource.Owner when Owner is null => MissingOwner,
			_ => default,
		};
	}

	internal bool IsMissing(OwnershipEntity entity)
	{
		return entity == OwnershipEntity.Owner ? IsOwnerMissing : IsSourceMissing;
	}

	internal bool HasSameOwner(EffectOwnership other)
	{
		return OwnerId == other.OwnerId && (OwnerId.IsValid || Owner == other.Owner);
	}

	internal bool HasSameSource(EffectOwnership other)
	{
		return SourceId == other.SourceId
			&& (SourceId.IsValid || (Source == other.Source && !HasUnnamedSource && !other.HasUnnamedSource));
	}
}
