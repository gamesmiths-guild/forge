// Copyright © Gamesmiths Guild.

using System.Runtime.ExceptionServices;
using Gamesmiths.Forge.Abilities;
using Gamesmiths.Forge.Core;

namespace Gamesmiths.Forge.Effects.Components;

/// <summary>
/// Grant an ability to the target when the effect is applied.
/// </summary>
/// <remarks>
/// This component maintains per-effect-instance state (granted abilities, inhibition state).
/// When used in <see cref="EffectData"/>, each effect application will create its own instance
/// via <see cref="CreateInstance"/> to isolate state between different effect applications.
/// </remarks>
/// <param name="grantAbilityConfigs">Configurations for the abilities to be granted.</param>
public class GrantAbilityEffectComponent(GrantAbilityConfig[] grantAbilityConfigs) : IEffectComponent
{
	private readonly GrantAbilityConfig[] _grantAbilityConfigs = grantAbilityConfigs;

	private readonly AbilityHandle[] _grantedAbilities = new AbilityHandle[grantAbilityConfigs.Length];
	private readonly IAbilityGrantSource[] _grantSources = new IAbilityGrantSource[grantAbilityConfigs.Length];

	private bool _hasGrantedAbilities;
	private bool _isInhibited;

	/// <summary>
	/// Gets a read-only list of the granted abilities.
	/// </summary>
	public IReadOnlyList<AbilityHandle> GrantedAbilities => _grantedAbilities;

	/// <inheritdoc/>
	public IEffectComponent CreateInstance()
	{
		// Create a new instance for each effect application to isolate state
		return new GrantAbilityEffectComponent(_grantAbilityConfigs);
	}

	/// <inheritdoc/>
	public void OnEffectExecuted(IForgeEntity target, in EffectEvaluatedData effectEvaluatedData)
	{
		if (_hasGrantedAbilities)
		{
			return;
		}

		GrantAbilitiesPermanently(target, effectEvaluatedData);
	}

	/// <inheritdoc/>
	public bool OnActiveEffectAdded(IForgeEntity target, in ActiveEffectEvaluatedData activeEffectEvaluatedData)
	{
		GrantAbilities(target, activeEffectEvaluatedData);

		return true;
	}

	/// <inheritdoc/>
	public void OnPostActiveEffectAdded(IForgeEntity target, in ActiveEffectEvaluatedData activeEffectEvaluatedData)
	{
		if (activeEffectEvaluatedData.ActiveEffectHandle.IsInhibited)
		{
			_isInhibited = activeEffectEvaluatedData.ActiveEffectHandle.IsInhibited;
			InhibitGrantedAbilities(target);
			return;
		}

		TryActivateAll(x => x.TryActivateOnGrant);
	}

	/// <inheritdoc/>
	public void OnActiveEffectUnapplied(
		IForgeEntity target,
		in ActiveEffectEvaluatedData activeEffectEvaluatedData,
		bool removed,
		EffectRemovalReason reason)
	{
		if (removed)
		{
			RemoveGrantedAbilities(target);
		}
	}

	/// <inheritdoc/>
	public void OnActiveEffectChanged(IForgeEntity target, in ActiveEffectEvaluatedData activeEffectEvaluatedData)
	{
		if (_isInhibited != activeEffectEvaluatedData.ActiveEffectHandle.IsInhibited)
		{
			_isInhibited = activeEffectEvaluatedData.ActiveEffectHandle.IsInhibited;
			InhibitGrantedAbilities(target);

			if (!_isInhibited)
			{
				TryActivateAll(x => x.TryActivateOnEnable);
			}
		}
	}

	/// <inheritdoc/>
	public object? CaptureSnapshot()
	{
		return new Snapshot([.. _grantedAbilities], [.. _grantSources], _hasGrantedAbilities, _isInhibited);
	}

	/// <inheritdoc/>
	public void RestoreSnapshot(object? snapshot)
	{
		var restored = (Snapshot)snapshot!;
		Array.Copy(restored.GrantedAbilities, _grantedAbilities, _grantedAbilities.Length);
		Array.Copy(restored.GrantSources, _grantSources, _grantSources.Length);
		_hasGrantedAbilities = restored.HasGrantedAbilities;
		_isInhibited = restored.IsInhibited;
	}

	// Takes a step for each of the abilities. One that a handler throws in doesn't keep the others from following, and
	// the first exception comes out.
	private void ForEachAbility(Action<int> step)
	{
		ExceptionDispatchInfo? failure = null;

		for (int i = 0; i < _grantAbilityConfigs.Length; i++)
		{
			try
			{
				step(i);
			}
			catch (Exception exception)
			{
				failure ??= ExceptionDispatchInfo.Capture(exception);
			}
		}

		failure?.Throw();
	}

	private void GrantAbilitiesPermanently(IForgeEntity target, EffectEvaluatedData effectEvaluatedData)
	{
		_hasGrantedAbilities = true;

		ForEachAbility(i =>
		{
			GrantAbilityConfig config = _grantAbilityConfigs[i];

			_grantedAbilities[i] = target.Abilities.GrantPermanently(
				config.AbilityData,
				config.ScalableLevel.GetValue(effectEvaluatedData.Level),
				config.LevelOverridePolicy,
				effectEvaluatedData.Effect.Ownership);
		});

		// Try to activate on grant for permanent abilities
		TryActivateAll(x => x.TryActivateOnGrant);
	}

	private void GrantAbilities(IForgeEntity target, ActiveEffectEvaluatedData activeEffectEvaluatedData)
	{
		ForEachAbility(i =>
		{
			// A listener that hears of a grant can end the effect, which takes away the ones before it.
			if (!activeEffectEvaluatedData.ActiveEffectHandle.IsValid)
			{
				return;
			}

			GrantAbilityConfig config = _grantAbilityConfigs[i];

			var grantSource = new EffectGrantSource(
				activeEffectEvaluatedData.ActiveEffectHandle,
				config.RemovalPolicy,
				config.InhibitionPolicy);
			_grantSources[i] = grantSource;

			try
			{
				_grantedAbilities[i] = target.Abilities.GrantAbility(
					config.AbilityData,
					config.ScalableLevel.GetValue(activeEffectEvaluatedData.EffectEvaluatedData.Level),
					config.LevelOverridePolicy,
					grantSource,
					activeEffectEvaluatedData.EffectEvaluatedData.Effect.Ownership);
			}
			finally
			{
				// One whose listener threw is granted all the same.
				_grantedAbilities[i] ??= target.Abilities.GrantedBy(grantSource);

				if (!activeEffectEvaluatedData.ActiveEffectHandle.IsValid)
				{
					target.Abilities.RemoveGrantedAbility(_grantedAbilities[i], grantSource);
				}
			}
		});

		_hasGrantedAbilities = true;
	}

	private void TryActivateAll(Func<GrantAbilityConfig, bool> isWanted)
	{
		ForEachAbility(i =>
		{
			if (isWanted(_grantAbilityConfigs[i]))
			{
				_grantedAbilities[i].TryActivate(out _);
			}
		});
	}

	private void RemoveGrantedAbilities(IForgeEntity target)
	{
		_hasGrantedAbilities = false;
		ForEachAbility(i => target.Abilities.RemoveGrantedAbility(_grantedAbilities[i], _grantSources[i]));
	}

	private void InhibitGrantedAbilities(IForgeEntity target)
	{
		ForEachAbility(i => target.Abilities.InhibitGrantedAbility(_grantedAbilities[i], _grantSources[i]));
	}

	private sealed record Snapshot(
		AbilityHandle[] GrantedAbilities,
		IAbilityGrantSource[] GrantSources,
		bool HasGrantedAbilities,
		bool IsInhibited);
}
