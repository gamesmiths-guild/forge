// Copyright © Gamesmiths Guild.

using Gamesmiths.Forge.Effects;

namespace Gamesmiths.Forge.Statescript.Properties;

// An entity resolver that knows of an entity even where this client doesn't have it: what it resolves is the source of
// the ownership, which keeps the id the server gives for it.
internal interface ISourceResolver
{
	EffectOwnership ResolveSource(GraphContext graphContext);
}
