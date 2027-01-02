// Copyright © Gamesmiths Guild.

using System.Numerics;

namespace Gamesmiths.Forge.Core;

/// <summary>
/// Implemented by an entity's <see cref="IForgeEntity.Mover"/> to take a push from outside its own movement, such as a
/// blast's.
/// </summary>
/// <remarks>
/// Implementing this interface is optional; without it, a push doesn't move the entity.
/// </remarks>
public interface IKnockbackReceiver
{
	/// <summary>
	/// Called when something pushes the entity, in the tick of whoever caused it. Add the push to the velocity that
	/// <see cref="IEntityMover.CaptureState"/> captures, so a rollback takes it back with the tick.
	/// </summary>
	/// <remarks>
	/// A caller skips the entities a client mirrors: the server's push arrives with the body.
	/// </remarks>
	/// <param name="impulse">The velocity to add, in units per second, in global space. A 2D body's is on X and Y.
	/// </param>
	void Knockback(Vector3 impulse);
}
