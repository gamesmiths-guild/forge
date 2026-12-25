// Copyright © Gamesmiths Guild.

using Gamesmiths.Forge.Core;
using Gamesmiths.Forge.Tags;

namespace Gamesmiths.Forge.Abilities;

/// <summary>
/// Represents a single activation/execution of an Ability.
/// Responsible for per-activation state (activation-owned tags, blocking tags).
/// </summary>
internal sealed class AbilityInstance
{
	private readonly Ability _ability;

	internal bool IsActive { get; private set; }

	// Whether the instance is giving its tags back, still active.
	internal bool IsEnding { get; private set; }

	internal IForgeEntity? Target { get; }

	internal AbilityInstanceHandle Handle { get; }

	// Whether the activation came from outside the owner's own tick: from another entity, the host between ticks or
	// what the owner doesn't predict. The client predicting the owner takes such a run in from the server.
	internal bool IsFromOutside { get; private set; }

	// The tick the owner had last advanced through when the activation came, which it came after.
	internal long AfterTick { get; private set; } = -1;

	internal AbilityInstance(Ability ability, IForgeEntity? target)
	{
		_ability = ability;
		Target = target;
		Handle = new AbilityInstanceHandle(this);
	}

	internal void Start(float magnitude = 0f, object? payload = null)
	{
		if (IsActive)
		{
			return;
		}

		IsFromOutside = _ability.Owner.EffectsManager.FromOutside;
		AfterTick = _ability.Owner.EffectsManager.AdvancedTick;
		ApplyActivationState();
		IsActive = true;
		_ability.OnInstanceStarted(this, magnitude, payload);
	}

	internal void Start<TData>(TData data, float magnitude = 0f)
	{
		if (IsActive)
		{
			return;
		}

		IsFromOutside = _ability.Owner.EffectsManager.FromOutside;
		AfterTick = _ability.Owner.EffectsManager.AdvancedTick;
		ApplyActivationState();
		IsActive = true;
		_ability.OnInstanceStarted(this, data, magnitude);
	}

	internal void End()
	{
		EndInstance(wasCanceled: false);
	}

	internal void Cancel()
	{
		EndInstance(wasCanceled: true);
	}

	// An entity restore brings the instance back running. The tags it owns come back with the entity's tags.
	internal void Restore()
	{
		IsActive = true;
		Handle.Restore(this);
	}

	// An entity restore takes the instance away without ending it: nothing is notified, and the tags it owned go with
	// the entity's tags.
	internal void Drop()
	{
		IsActive = false;
		Handle.Free();
	}

	private void EndInstance(bool wasCanceled)
	{
		// Losing its tags may cancel the instance again while it ends.
		if (!IsActive || IsEnding)
		{
			return;
		}

		IsEnding = true;
		EntityAbilities abilities = _ability.Owner.Abilities;
		abilities.BeginChange();

		try
		{
			// Remove activation-owned tags.
			if (_ability.AbilityData.ActivationOwnedTags is not null)
			{
				_ability.Owner.Tags.RemoveModifierTags(_ability.AbilityData.ActivationOwnedTags);
			}

			// Unblock abilities with tags for this instance.
			TagContainer? blockTags = _ability.AbilityData.BlockAbilitiesWithTag;
			if (blockTags is not null)
			{
				abilities.BlockedAbilityTags.RemoveModifierTags(blockTags);
			}

			IsActive = false;
			_ability.OnInstanceEnded(this, wasCanceled);
		}
		finally
		{
			IsEnding = false;
			abilities.EndChange();
		}
	}

	private void ApplyActivationState()
	{
		// Apply activation-owned tags.
		if (_ability.AbilityData.ActivationOwnedTags is not null)
		{
			_ability.Owner.Tags.AddModifierTags(_ability.AbilityData.ActivationOwnedTags);
		}

		// Block abilities with tags while this instance is active.
		TagContainer? blockTags = _ability.AbilityData.BlockAbilitiesWithTag;
		if (blockTags is not null)
		{
			_ability.Owner.Abilities.BlockedAbilityTags.AddModifierTags(blockTags);
		}
	}
}
