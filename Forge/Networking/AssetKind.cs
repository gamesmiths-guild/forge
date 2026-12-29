// Copyright © Gamesmiths Guild.

namespace Gamesmiths.Forge.Networking;

/// <summary>
/// The kinds of asset a session refers to by index rather than by name.
/// </summary>
public enum AssetKind : byte
{
	/// <summary>
	/// An effect's data.
	/// </summary>
	Effect = 0,

	/// <summary>
	/// An ability's data.
	/// </summary>
	Ability = 1,

	/// <summary>
	/// A Statescript graph.
	/// </summary>
	Graph = 2,

	/// <summary>
	/// A scene a networked entity spawns from.
	/// </summary>
	Scene = 3,

	/// <summary>
	/// How the custom data of a type effects are applied with travels: a
	/// <see cref="Replication.EffectContextCodec"/>.
	/// </summary>
	EffectContext = 4,

	/// <summary>
	/// A kind of lightweight projectile: a <see cref="Shots.ProjectileData"/>.
	/// </summary>
	Projectile = 5,

	/// <summary>
	/// How the activation data of a type travels: a <see cref="Replication.ActivationDataCodec"/>.
	/// </summary>
	ActivationData = 6,
}
