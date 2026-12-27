// Copyright © Gamesmiths Guild.

using Gamesmiths.Forge.Abilities;
using Gamesmiths.Forge.Core;
using Gamesmiths.Forge.Effects;

namespace Gamesmiths.Forge.Statescript.Properties;

/// <summary>
/// Resolves the source entity from the current <see cref="AbilityBehaviorContext"/>.
/// </summary>
public class AbilitySourceResolver : ObjectResolver<IForgeEntity>, IEntityResolver, ISourceResolver
{
	/// <inheritdoc/>
	public override IForgeEntity? Resolve(GraphContext graphContext)
	{
		return ((ISourceResolver)this).ResolveSource(graphContext).Source;
	}

	EffectOwnership ISourceResolver.ResolveSource(GraphContext graphContext)
	{
		return EffectResolverUtilities.ResolveOwnership(graphContext, null);
	}
}
