// Copyright © Gamesmiths Guild.

using Gamesmiths.Forge.Core;

namespace Gamesmiths.Forge.Networking;

// Ticks in a row that the server ran without the client's command, and the frame it held through them.
internal readonly record struct MissedInput(long First, long Last, InputFrame Held);
