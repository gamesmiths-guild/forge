// Copyright © Gamesmiths Guild.

using Gamesmiths.Forge.Core;
using Gamesmiths.Forge.Effects;

namespace Gamesmiths.Forge.Abilities;

/// <summary>
/// Runtime context for a single ability activation.
/// </summary>
public class AbilityBehaviorContext
{
	// Both are read as they are now: a client may get the source or the target after the run starts, or lose it.
	private readonly Func<EffectOwnership> _ownership;
	private readonly Func<IForgeEntity?>? _remoteTarget;

	/// <summary>
	/// Gets the owner of this ability.
	/// </summary>
	public IForgeEntity Owner { get; }

	/// <summary>
	/// Gets the source entity that granted this ability.
	/// </summary>
	public IForgeEntity? Source => Ownership.Source;

	/// <summary>
	/// Gets the target entity of this ability instance.
	/// </summary>
	public IForgeEntity? Target => InstanceHandle.IsValid ? InstanceHandle.Target : _remoteTarget?.Invoke();

	/// <summary>
	/// Gets the level of the ability at the time of execution.
	/// </summary>
	public int Level
	{
		get => AbilityHandle.IsValid ? AbilityHandle.Level : field;
		internal set;
	}

	/// <summary>
	/// Gets the ownership configuration derived from the current ability activation.
	/// </summary>
	public EffectOwnership Ownership => _ownership();

	/// <summary>
	/// Gets the handle to the ability being executed (ability-level operations).
	/// </summary>
	public AbilityHandle AbilityHandle { get; }

	/// <summary>
	/// Gets the per-instance handle for this execution (end/cancel this instance).
	/// </summary>
	public AbilityInstanceHandle InstanceHandle { get; }

	/// <summary>
	/// Gets the magnitude associated with the activation of this ability, if applicable.
	/// </summary>
	public float Magnitude { get; }

	/// <summary>
	/// Gets the type of the activation data carried by <see cref="AbilityBehaviorContext{TData}"/>, or
	/// <see langword="null"/> when the ability was activated without data.
	/// </summary>
	public virtual Type? DataType => null;

	/// <summary>
	/// Gets the activation data without its type: the data of an <see cref="AbilityBehaviorContext{TData}"/>, or the
	/// payload of the event that triggered an ability whose event trigger takes any payload. <see langword="null"/>
	/// when there is neither.
	/// </summary>
	/// <remarks>
	/// A run a client takes in from the server has it when the registry has an
	/// <see cref="Networking.Replication.ActivationDataCodec"/> for its type. One a client follows on an entity it
	/// mirrors has none.
	/// </remarks>
	public virtual object? UntypedData { get; }

	internal AbilityBehaviorContext(Ability ability, AbilityInstance instance, float magnitude, object? payload = null)
	{
		UntypedData = payload;
		AbilityHandle = ability.Handle;
		InstanceHandle = instance.Handle;
		Owner = ability.Owner;
		_ownership = () => ability.Ownership;
		Magnitude = magnitude;
	}

	// The activation the server ran, for the copy of its graph a client runs on the server's entity, where the entity
	// has no ability of its own.
	internal AbilityBehaviorContext(
		IForgeEntity owner,
		Func<EffectOwnership> ownership,
		Func<IForgeEntity?> target,
		int level,
		float magnitude)
	{
		AbilityHandle = new AbilityHandle(null);
		InstanceHandle = new AbilityInstanceHandle();
		Owner = owner;
		Magnitude = magnitude;
		_ownership = ownership;
		_remoteTarget = target;
		Level = level;
	}

	internal virtual TResult AcceptData<TResult>(IActivationDataVisitor<TResult> visitor)
	{
		return default!;
	}
}
