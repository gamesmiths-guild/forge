// Copyright © Gamesmiths Guild.

using Gamesmiths.Forge.Effects.Magnitudes;

namespace Gamesmiths.Forge.Networking.Replication;

// The value an effect keeps of an attribute it took a snapshot of, by the capture's number among the effect's.
internal readonly record struct KeptAttribute(
	int Capture,
	AttributeCalculationType CalculationType,
	int FinalChannel,
	int Value);
