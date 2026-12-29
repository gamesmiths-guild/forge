// Copyright © Gamesmiths Guild.

namespace Gamesmiths.Forge.Networking.Replication;

// A spawn made on the server and by the client that owns it, and the key both know it by.
internal readonly record struct PredictedSpawn(PeerId Owner, SpawnKey Key);
