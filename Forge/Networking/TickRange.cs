// Copyright © Gamesmiths Guild.

namespace Gamesmiths.Forge.Networking;

// Some ticks in a row, from the first to the last.
internal readonly record struct TickRange(long First, long Last);
