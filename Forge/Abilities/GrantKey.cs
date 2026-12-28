// Copyright © Gamesmiths Guild.

namespace Gamesmiths.Forge.Abilities;

// Tells a grant the entity's own tick made, or its setup, which has tick -1, from the others of the same ability: the
// server and the client predicting the entity both make it, in the same tick and order.
internal readonly record struct GrantKey(long Tick, int Sequence);
