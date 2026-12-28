// Copyright © Gamesmiths Guild.

using FluentAssertions;
using Gamesmiths.Forge.Abilities;
using Gamesmiths.Forge.Core;
using Gamesmiths.Forge.Cues;
using Gamesmiths.Forge.Effects;
using Gamesmiths.Forge.Effects.Components;
using Gamesmiths.Forge.Effects.Duration;
using Gamesmiths.Forge.Effects.Magnitudes;
using Gamesmiths.Forge.Effects.Modifiers;
using Gamesmiths.Forge.Effects.Periodic;
using Gamesmiths.Forge.Events;
using Gamesmiths.Forge.Tags;
using Gamesmiths.Forge.Tests.Core;
using Gamesmiths.Forge.Tests.Helpers;

namespace Gamesmiths.Forge.Tests.Abilities;

public class AbilitiesTests(TagsAndCuesFixture tagsAndCuesFixture) : IClassFixture<TagsAndCuesFixture>
{
	private readonly TagsManager _tagsManager = tagsAndCuesFixture.TagsManager;
	private readonly CuesManager _cuesManager = tagsAndCuesFixture.CuesManager;

	[Fact]
	[Trait("Grant ability", null)]
	public void Ability_is_granted_successfully()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);

		AbilityData abilityData = CreateAbilityData(
			"Fireball",
			[new ScalableFloat(3f)],
			["simple.tag"],
			"TestAttributeSet.Attribute90",
			new ScalableFloat(-1));

		AbilityHandle? abilityHandle = SetupAbility(
			entity,
			abilityData,
			new ScalableInt(1),
			out _);

		abilityHandle.Should().NotBeNull();
		entity.Abilities.GrantedAbilities.Should().ContainSingle();

		abilityHandle.TryActivate(out AbilityActivationFailures failureFlags).Should().BeTrue();
		failureFlags.Should().Be(AbilityActivationFailures.None);
		abilityHandle.IsActive.Should().BeTrue();
	}

	[Fact]
	[Trait("Remove ability", null)]
	public void Removed_ability_is_deactivated_immediately()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);

		AbilityData abilityData = CreateAbilityData(
			"Fireball",
			[new ScalableFloat(3f)],
			["simple.tag"],
			"TestAttributeSet.Attribute90",
			new ScalableFloat(-1));

		AbilityHandle? abilityHandle = SetupAbility(
			entity,
			abilityData,
			new ScalableInt(1),
			out ActiveEffectHandle? effectHandle);

		abilityHandle.Should().NotBeNull();
		effectHandle.Should().NotBeNull();
		entity.Abilities.GrantedAbilities.Should().ContainSingle();

		abilityHandle.TryActivate(out AbilityActivationFailures failureFlags).Should().BeTrue();
		failureFlags.Should().Be(AbilityActivationFailures.None);
		abilityHandle.IsActive.Should().BeTrue();

		entity.EffectsManager.RemoveEffect(effectHandle);

		entity.Abilities.GrantedAbilities.Should().BeEmpty();
		abilityHandle.IsActive.Should().BeFalse();

		abilityHandle.TryActivate(out failureFlags).Should().BeFalse();
		failureFlags.Should().Be(AbilityActivationFailures.InvalidHandler);
	}

	[Fact]
	[Trait("Remove ability", null)]
	public void Ability_is_removed_only_after_deactivation_when_granted_with_RemoveOnEnd()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);

		AbilityData abilityData = CreateAbilityData(
			"Fireball",
			[new ScalableFloat(3f)],
			["simple.tag"],
			"TestAttributeSet.Attribute90",
			new ScalableFloat(-1));

		AbilityHandle? abilityHandle = SetupAbility(
			entity,
			abilityData,
			new ScalableInt(1),
			out ActiveEffectHandle? effectHandle,
			AbilityDeactivationPolicy.RemoveOnEnd,
			AbilityDeactivationPolicy.RemoveOnEnd);

		abilityHandle.Should().NotBeNull();
		effectHandle.Should().NotBeNull();
		entity.Abilities.GrantedAbilities.Should().ContainSingle();

		abilityHandle.TryActivate(out AbilityActivationFailures failureFlags).Should().BeTrue();
		failureFlags.Should().Be(AbilityActivationFailures.None);
		abilityHandle.IsActive.Should().BeTrue();

		entity.EffectsManager.RemoveEffect(effectHandle);

		entity.Abilities.GrantedAbilities.Should().ContainSingle();

		abilityHandle.Cancel();

		entity.Abilities.GrantedAbilities.Should().BeEmpty();
		abilityHandle.IsActive.Should().BeFalse();
	}

	[Fact]
	[Trait("Remove ability", null)]
	public void Removing_the_grant_cancels_every_instance_of_a_per_execution_ability()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);

		var ownedTags = new TagContainer(_tagsManager, TestUtils.StringToTag(_tagsManager, ["tag"]));

		AbilityData abilityData = CreateAbilityData(
			"PerExecutionRemoval",
			[new ScalableFloat(3f)],
			["simple.tag"],
			"TestAttributeSet.Attribute5",
			new ScalableFloat(-1),
			instancingPolicy: AbilityInstancingPolicy.PerExecution,
			activationOwnedTags: ownedTags);

		AbilityHandle? abilityHandle = SetupAbility(
			entity,
			abilityData,
			new ScalableInt(1),
			out ActiveEffectHandle? effectHandle);

		abilityHandle.Should().NotBeNull();
		effectHandle.Should().NotBeNull();

		for (int i = 0; i < 3; i++)
		{
			abilityHandle.TryActivate(out AbilityActivationFailures failureFlags).Should().BeTrue();
			failureFlags.Should().Be(AbilityActivationFailures.None);
		}

		abilityHandle.IsActive.Should().BeTrue();
		entity.Tags.AllTags.HasAll(ownedTags).Should().BeTrue();

		entity.EffectsManager.RemoveEffect(effectHandle);

		entity.Abilities.GrantedAbilities.Should().BeEmpty();

		// Every instance must be cancelled, not just the most recent one. The ability is gone from the manager, so
		// nothing is left to end the survivors and their activation owned tags would sit on the entity forever.
		entity.Tags.AllTags.HasAny(ownedTags).Should().BeFalse();
	}

	[Fact]
	[Trait("Remove ability", null)]
	public void Removing_the_grant_reports_the_ability_as_canceled()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);

		AbilityData abilityData = CreateAbilityData(
			"Fireball",
			[new ScalableFloat(3f)],
			["simple.tag"],
			"TestAttributeSet.Attribute90",
			new ScalableFloat(-1));

		AbilityHandle? abilityHandle = SetupAbility(
			entity,
			abilityData,
			new ScalableInt(1),
			out ActiveEffectHandle? effectHandle);

		abilityHandle.Should().NotBeNull();

		AbilityEndedData? capturedData = null;
		entity.Abilities.OnAbilityEnded += x => capturedData = x;

		abilityHandle.TryActivate(out AbilityActivationFailures failureFlags).Should().BeTrue();
		failureFlags.Should().Be(AbilityActivationFailures.None);

		entity.EffectsManager.RemoveEffect(effectHandle!);

		// A grant removed under CancelImmediately tears the ability away rather than letting it finish, so listeners
		// have to be able to tell it apart from a natural ending.
		capturedData.Should().NotBeNull();
		capturedData.Value.WasCanceled.Should().BeTrue();
	}

	[Fact]
	[Trait("Remove ability", null)]
	public void Grants_with_different_remove_policies_work_independently()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);

		AbilityData abilityData = CreateAbilityData(
			"Fireball",
			[new ScalableFloat(3f)],
			["simple.tag"],
			"TestAttributeSet.Attribute90",
			new ScalableFloat(-1));

		AbilityHandle? abilityHandle = SetupAbility(
			entity,
			abilityData,
			new ScalableInt(1),
			out ActiveEffectHandle? effectHandle,
			AbilityDeactivationPolicy.RemoveOnEnd,
			AbilityDeactivationPolicy.RemoveOnEnd);

		AbilityHandle? abilityHandle2 = SetupAbility(
			entity,
			abilityData,
			new ScalableInt(1),
			out ActiveEffectHandle? effectHandle2,
			AbilityDeactivationPolicy.CancelImmediately,
			AbilityDeactivationPolicy.RemoveOnEnd);

		abilityHandle.Should().NotBeNull();
		abilityHandle2.Should().Be(abilityHandle);
		effectHandle.Should().NotBeNull();
		effectHandle2.Should().NotBeNull();
		entity.Abilities.GrantedAbilities.Should().ContainSingle();

		abilityHandle.TryActivate(out AbilityActivationFailures failureFlags).Should().BeTrue();
		failureFlags.Should().Be(AbilityActivationFailures.None);
		abilityHandle.IsActive.Should().BeTrue();

		entity.EffectsManager.RemoveEffect(effectHandle);
		entity.Abilities.GrantedAbilities.Should().ContainSingle();
		abilityHandle.IsActive.Should().BeTrue();

		entity.EffectsManager.RemoveEffect(effectHandle2);

		entity.Abilities.GrantedAbilities.Should().BeEmpty();
		abilityHandle.IsActive.Should().BeFalse();
	}

	[Fact]
	[Trait("Remove ability", null)]
	public void CancelImmediately_takes_precedence_and_removes_the_ability_immediately()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);

		AbilityData abilityData = CreateAbilityData(
			"Fireball",
			[new ScalableFloat(3f)],
			["simple.tag"],
			"TestAttributeSet.Attribute90",
			new ScalableFloat(-1));

		AbilityHandle? abilityHandle = SetupAbility(
			entity,
			abilityData,
			new ScalableInt(1),
			out ActiveEffectHandle? effectHandle,
			AbilityDeactivationPolicy.RemoveOnEnd,
			AbilityDeactivationPolicy.Ignore);

		AbilityHandle? abilityHandle2 = SetupAbility(
			entity,
			abilityData,
			new ScalableInt(1),
			out ActiveEffectHandle? effectHandle2,
			AbilityDeactivationPolicy.CancelImmediately,
			AbilityDeactivationPolicy.Ignore);

		abilityHandle.Should().NotBeNull();
		abilityHandle2.Should().Be(abilityHandle);
		effectHandle.Should().NotBeNull();
		effectHandle2.Should().NotBeNull();
		entity.Abilities.GrantedAbilities.Should().ContainSingle();

		abilityHandle.TryActivate(out AbilityActivationFailures failureFlags).Should().BeTrue();
		failureFlags.Should().Be(AbilityActivationFailures.None);
		abilityHandle.IsActive.Should().BeTrue();

		entity.EffectsManager.RemoveEffect(effectHandle);
		entity.EffectsManager.RemoveEffect(effectHandle2);
		entity.Abilities.GrantedAbilities.Should().BeEmpty();

		abilityHandle.IsActive.Should().BeFalse();
	}

	[Fact]
	[Trait("Inhibit ability", null)]
	public void Ability_gets_inhibited_temporarily_while_granting_effect_is_inhibited()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);

		AbilityData abilityData = CreateAbilityData(
			"Fireball",
			[new ScalableFloat(3f)],
			["simple.tag"],
			"TestAttributeSet.Attribute90",
			new ScalableFloat(-1));

		TagContainer? ignoreTags = Tag.RequestTag(_tagsManager, "Tag").GetSingleTagContainer();
		ignoreTags.Should().NotBeNull();

		AbilityHandle? abilityHandle = SetupAbility(
			entity,
			abilityData,
			new ScalableInt(1),
			out _,
			extraComponent: new TargetTagRequirementsEffectComponent(
				ongoingTagRequirements: new TagRequirements(
					IgnoreTags: ignoreTags)));

		abilityHandle.Should().NotBeNull();
		entity.Abilities.GrantedAbilities.Should().ContainSingle();

		abilityHandle.TryActivate(out AbilityActivationFailures failureFlags).Should().BeTrue();
		failureFlags.Should().Be(AbilityActivationFailures.None);
		abilityHandle.IsActive.Should().BeTrue();

		ActiveEffectHandle? tagEffectHandle = CreateAndApplyTagEffect(entity, ignoreTags);

		entity.Abilities.GrantedAbilities.Should().ContainSingle();

		abilityHandle.TryActivate(out failureFlags).Should().BeFalse();
		failureFlags.Should().Be(AbilityActivationFailures.Inhibited);
		abilityHandle.IsActive.Should().BeFalse();
		abilityHandle.IsInhibited.Should().BeTrue();

		entity.EffectsManager.RemoveEffect(tagEffectHandle!);

		entity.Abilities.GrantedAbilities.Should().ContainSingle();

		abilityHandle.TryActivate(out failureFlags).Should().BeTrue();
		failureFlags.Should().Be(AbilityActivationFailures.None);
		abilityHandle.IsActive.Should().BeTrue();
		abilityHandle.IsInhibited.Should().BeFalse();
	}

	[Fact]
	[Trait("Remove ability", null)]
	public void Granted_ability_is_not_removed_when_deactivation_policy_is_ignore()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);

		AbilityData abilityData = CreateAbilityData(
			"Fireball",
			[new ScalableFloat(3f)],
			["simple.tag"],
			"TestAttributeSet.Attribute90",
			new ScalableFloat(-1));

		AbilityHandle? abilityHandle = SetupAbility(
			entity,
			abilityData,
			new ScalableInt(1),
			out ActiveEffectHandle? effectHandle,
			AbilityDeactivationPolicy.Ignore,
			AbilityDeactivationPolicy.Ignore);

		abilityHandle.Should().NotBeNull();
		effectHandle.Should().NotBeNull();
		entity.Abilities.GrantedAbilities.Should().ContainSingle();

		abilityHandle.TryActivate(out AbilityActivationFailures failureFlags).Should().BeTrue();
		failureFlags.Should().Be(AbilityActivationFailures.None);
		abilityHandle.IsActive.Should().BeTrue();

		entity.EffectsManager.RemoveEffect(effectHandle);

		entity.Abilities.GrantedAbilities.Should().ContainSingle();

		abilityHandle.Cancel();

		entity.Abilities.GrantedAbilities.Should().ContainSingle();
		abilityHandle.IsActive.Should().BeFalse();
	}

	[Fact]
	[Trait("Revoke ability", null)]
	public void Revoking_a_permanent_grant_removes_the_ability()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);

		AbilityData abilityData = CreateAbilityData(
			"Fireball",
			[new ScalableFloat(3f)],
			["simple.tag"],
			"TestAttributeSet.Attribute90",
			new ScalableFloat(-1));

		AbilityHandle handle = entity.Abilities.GrantAbilityPermanently(
			abilityData,
			1,
			LevelComparison.None,
			sourceEntity: null);

		entity.Abilities.GrantedAbilities.Should().ContainSingle();

		entity.Abilities.RevokeAbility(handle).Should().BeTrue();

		entity.Abilities.GrantedAbilities.Should().BeEmpty();
		handle.IsValid.Should().BeFalse();
	}

	[Fact]
	[Trait("Revoke ability", null)]
	public void Revoking_removes_every_permanent_grant_in_a_single_call()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);

		AbilityData abilityData = CreateAbilityData(
			"Fireball",
			[new ScalableFloat(3f)],
			["simple.tag"],
			"TestAttributeSet.Attribute90",
			new ScalableFloat(-1));

		// Repeat permanent grants stack a source each, but revoking is an unlock-style operation: one call takes the
		// ability away rather than decrementing a counter the caller never sees.
		AbilityHandle handle = entity.Abilities.GrantAbilityPermanently(
			abilityData,
			1,
			LevelComparison.None,
			sourceEntity: null);
		entity.Abilities.GrantAbilityPermanently(abilityData, 1, LevelComparison.None, sourceEntity: null);
		entity.Abilities.GrantAbilityPermanently(abilityData, 1, LevelComparison.None, sourceEntity: null);

		entity.Abilities.GrantedAbilities.Should().ContainSingle();

		entity.Abilities.RevokeAbility(handle).Should().BeTrue();

		entity.Abilities.GrantedAbilities.Should().BeEmpty();
	}

	[Fact]
	[Trait("Revoke ability", null)]
	public void Revoking_leaves_an_ability_an_effect_is_still_granting()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);

		AbilityData abilityData = CreateAbilityData(
			"Fireball",
			[new ScalableFloat(3f)],
			["simple.tag"],
			"TestAttributeSet.Attribute90",
			new ScalableFloat(-1));

		AbilityHandle? abilityHandle = SetupAbility(
			entity,
			abilityData,
			new ScalableInt(1),
			out ActiveEffectHandle? effectHandle);

		abilityHandle.Should().NotBeNull();

		entity.Abilities.GrantAbilityPermanently(abilityData, 1, LevelComparison.None, sourceEntity: null);
		entity.Abilities.GrantedAbilities.Should().ContainSingle();

		// The permanent share goes, the effect's grant stays.
		entity.Abilities.RevokeAbility(abilityHandle).Should().BeTrue();

		entity.Abilities.GrantedAbilities.Should().ContainSingle();
		abilityHandle.IsValid.Should().BeTrue();

		entity.EffectsManager.RemoveEffect(effectHandle!);

		entity.Abilities.GrantedAbilities.Should().BeEmpty();
		abilityHandle.IsValid.Should().BeFalse();
	}

	[Fact]
	[Trait("Revoke ability", null)]
	public void Revoking_an_ability_without_a_permanent_grant_reports_failure_and_changes_nothing()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);

		AbilityData abilityData = CreateAbilityData(
			"Fireball",
			[new ScalableFloat(3f)],
			["simple.tag"],
			"TestAttributeSet.Attribute90",
			new ScalableFloat(-1));

		AbilityHandle? abilityHandle = SetupAbility(entity, abilityData, new ScalableInt(1), out _);
		abilityHandle.Should().NotBeNull();

		entity.Abilities.RevokeAbility(abilityHandle).Should().BeFalse();

		entity.Abilities.GrantedAbilities.Should().ContainSingle();
		abilityHandle.IsValid.Should().BeTrue();
	}

	[Fact]
	[Trait("Revoke ability", null)]
	public void Revoking_an_invalid_handle_reports_failure()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);

		AbilityData abilityData = CreateAbilityData(
			"Fireball",
			[new ScalableFloat(3f)],
			["simple.tag"],
			"TestAttributeSet.Attribute90",
			new ScalableFloat(-1));

		AbilityHandle handle = entity.Abilities.GrantAbilityPermanently(
			abilityData,
			1,
			LevelComparison.None,
			sourceEntity: null);

		entity.Abilities.RevokeAbility(handle).Should().BeTrue();

		// The handle is now freed; revoking it again must not throw or resurrect anything.
		entity.Abilities.RevokeAbility(handle).Should().BeFalse();
		entity.Abilities.GrantedAbilities.Should().BeEmpty();
	}

	[Fact]
	[Trait("Revoke ability", null)]
	public void Revoking_a_handle_granted_on_another_entity_reports_failure()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);
		TestEntity otherEntity = new(_tagsManager, _cuesManager);

		AbilityData abilityData = CreateAbilityData(
			"Fireball",
			[new ScalableFloat(3f)],
			["simple.tag"],
			"TestAttributeSet.Attribute90",
			new ScalableFloat(-1));

		AbilityHandle otherHandle = otherEntity.Abilities.GrantAbilityPermanently(
			abilityData,
			1,
			LevelComparison.None,
			sourceEntity: null);

		entity.Abilities.RevokeAbility(otherHandle).Should().BeFalse();

		otherEntity.Abilities.GrantedAbilities.Should().ContainSingle();
		otherHandle.IsValid.Should().BeTrue();
	}

	[Fact]
	[Trait("Revoke ability", null)]
	public void Revoked_ability_with_RemoveOnEnd_is_removed_only_after_deactivation()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);

		AbilityData abilityData = CreateAbilityData(
			"Fireball",
			[new ScalableFloat(3f)],
			["simple.tag"],
			"TestAttributeSet.Attribute90",
			new ScalableFloat(-1));

		AbilityHandle handle = entity.Abilities.GrantAbilityPermanently(
			abilityData,
			1,
			LevelComparison.None,
			sourceEntity: null);

		handle.TryActivate(out AbilityActivationFailures failureFlags).Should().BeTrue();
		failureFlags.Should().Be(AbilityActivationFailures.None);

		entity.Abilities.RevokeAbility(handle, AbilityDeactivationPolicy.RemoveOnEnd).Should().BeTrue();

		entity.Abilities.GrantedAbilities.Should().ContainSingle();
		handle.IsActive.Should().BeTrue();

		handle.Cancel();

		entity.Abilities.GrantedAbilities.Should().BeEmpty();
	}

	[Fact]
	[Trait("Revoke ability", null)]
	public void Revoking_cancels_every_instance_of_a_per_execution_ability()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);

		var ownedTags = new TagContainer(_tagsManager, TestUtils.StringToTag(_tagsManager, ["tag"]));

		AbilityData abilityData = CreateAbilityData(
			"PerExecutionRevoke",
			[new ScalableFloat(3f)],
			["simple.tag"],
			"TestAttributeSet.Attribute5",
			new ScalableFloat(-1),
			instancingPolicy: AbilityInstancingPolicy.PerExecution,
			activationOwnedTags: ownedTags);

		AbilityHandle handle = entity.Abilities.GrantAbilityPermanently(
			abilityData,
			1,
			LevelComparison.None,
			sourceEntity: null);

		for (int i = 0; i < 3; i++)
		{
			handle.TryActivate(out AbilityActivationFailures failureFlags).Should().BeTrue();
			failureFlags.Should().Be(AbilityActivationFailures.None);
		}

		entity.Tags.AllTags.HasAll(ownedTags).Should().BeTrue();

		entity.Abilities.RevokeAbility(handle).Should().BeTrue();

		entity.Abilities.GrantedAbilities.Should().BeEmpty();
		entity.Tags.AllTags.HasAny(ownedTags).Should().BeFalse();
	}

	[Fact]
	[Trait("Clear ability", null)]
	public void Clearing_removes_an_ability_that_only_an_effect_was_granting()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);

		AbilityData abilityData = CreateAbilityData(
			"Fireball",
			[new ScalableFloat(3f)],
			["simple.tag"],
			"TestAttributeSet.Attribute90",
			new ScalableFloat(-1));

		AbilityHandle? abilityHandle = SetupAbility(
			entity,
			abilityData,
			new ScalableInt(1),
			out ActiveEffectHandle? effectHandle);

		abilityHandle.Should().NotBeNull();

		// RevokeAbility would not touch this grant; ClearAbility drops it regardless of who owns it.
		entity.Abilities.RevokeAbility(abilityHandle).Should().BeFalse();
		entity.Abilities.ClearAbility(abilityHandle).Should().BeTrue();

		entity.Abilities.GrantedAbilities.Should().BeEmpty();
		abilityHandle.IsValid.Should().BeFalse();

		// The granting effect still believes it owns the ability. Its removal must be a quiet no-op rather than a
		// throw or a resurrected entry, and it must not grant the ability back.
		entity.EffectsManager.RemoveEffect(effectHandle!);

		entity.Abilities.GrantedAbilities.Should().BeEmpty();
	}

	[Fact]
	[Trait("Clear ability", null)]
	public void Clearing_drops_permanent_and_effect_grants_together()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);

		AbilityData abilityData = CreateAbilityData(
			"Fireball",
			[new ScalableFloat(3f)],
			["simple.tag"],
			"TestAttributeSet.Attribute90",
			new ScalableFloat(-1));

		AbilityHandle? abilityHandle = SetupAbility(entity, abilityData, new ScalableInt(1), out _);
		abilityHandle.Should().NotBeNull();

		entity.Abilities.GrantAbilityPermanently(abilityData, 1, LevelComparison.None, sourceEntity: null);
		entity.Abilities.GrantedAbilities.Should().ContainSingle();

		entity.Abilities.ClearAbility(abilityHandle).Should().BeTrue();

		entity.Abilities.GrantedAbilities.Should().BeEmpty();
	}

	[Fact]
	[Trait("Clear ability", null)]
	public void Reapplying_the_granting_effect_grants_a_cleared_ability_again()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);

		AbilityData abilityData = CreateAbilityData(
			"Fireball",
			[new ScalableFloat(3f)],
			["simple.tag"],
			"TestAttributeSet.Attribute90",
			new ScalableFloat(-1));

		AbilityHandle? abilityHandle = SetupAbility(
			entity,
			abilityData,
			new ScalableInt(1),
			out ActiveEffectHandle? effectHandle);

		abilityHandle.Should().NotBeNull();

		entity.Abilities.ClearAbility(abilityHandle).Should().BeTrue();
		entity.Abilities.GrantedAbilities.Should().BeEmpty();

		// The orphaned application is inert: unapplying it neither throws nor resurrects anything.
		entity.EffectsManager.RemoveEffect(effectHandle!);
		entity.Abilities.GrantedAbilities.Should().BeEmpty();

		// Clearing orphans the grant, it does not disable the effect. A fresh application builds a fresh component
		// instance, so re-equipping the item that provides the ability brings it back.
		AbilityHandle? regrantedHandle = SetupAbility(entity, abilityData, new ScalableInt(1), out _);

		regrantedHandle.Should().NotBeNull();
		regrantedHandle.IsValid.Should().BeTrue();
		regrantedHandle.Should().NotBeSameAs(abilityHandle);
		entity.Abilities.GrantedAbilities.Should().ContainSingle();
	}

	[Fact]
	[Trait("Clear ability", null)]
	public void Clearing_overrides_a_removal_that_is_already_pending_on_end()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);

		AbilityData abilityData = CreateAbilityData(
			"Fireball",
			[new ScalableFloat(3f)],
			["simple.tag"],
			"TestAttributeSet.Attribute90",
			new ScalableFloat(-1));

		AbilityHandle? abilityHandle = SetupAbility(
			entity,
			abilityData,
			new ScalableInt(1),
			out ActiveEffectHandle? effectHandle,
			AbilityDeactivationPolicy.RemoveOnEnd,
			AbilityDeactivationPolicy.RemoveOnEnd);

		abilityHandle.Should().NotBeNull();

		abilityHandle.TryActivate(out AbilityActivationFailures failureFlags).Should().BeTrue();
		failureFlags.Should().Be(AbilityActivationFailures.None);

		// Removing the only grant under RemoveOnEnd leaves the ability registered with an empty source list, waiting
		// for its instances to finish.
		entity.EffectsManager.RemoveEffect(effectHandle!);
		entity.Abilities.GrantedAbilities.Should().ContainSingle();

		// A teardown asked for during that window has to win, not report "nothing to do" and leave it running.
		entity.Abilities.ClearAbility(abilityHandle).Should().BeTrue();

		entity.Abilities.GrantedAbilities.Should().BeEmpty();
		abilityHandle.IsValid.Should().BeFalse();
	}

	[Fact]
	[Trait("Clear ability", null)]
	public void ClearAllAbilities_also_removes_an_ability_pending_removal_on_end()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);

		AbilityData abilityData = CreateAbilityData(
			"Fireball",
			[new ScalableFloat(3f)],
			["simple.tag"],
			"TestAttributeSet.Attribute90",
			new ScalableFloat(-1));

		AbilityHandle? abilityHandle = SetupAbility(
			entity,
			abilityData,
			new ScalableInt(1),
			out ActiveEffectHandle? effectHandle,
			AbilityDeactivationPolicy.RemoveOnEnd,
			AbilityDeactivationPolicy.RemoveOnEnd);

		abilityHandle!.TryActivate(out _).Should().BeTrue();
		entity.EffectsManager.RemoveEffect(effectHandle!);

		entity.Abilities.ClearAllAbilities();

		entity.Abilities.GrantedAbilities.Should().BeEmpty();
	}

	[Fact]
	[Trait("Revoke ability", null)]
	public void Revoking_a_permanent_grant_inhibits_an_ability_whose_remaining_effect_is_inhibited()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);

		AbilityData abilityData = CreateAbilityData(
			"Fireball",
			[new ScalableFloat(3f)],
			["simple.tag"],
			"TestAttributeSet.Attribute90",
			new ScalableFloat(-1));

		// Granted by an effect that is inhibited while the entity carries color.red...
		AbilityHandle? abilityHandle = SetupAbility(
			entity,
			abilityData,
			new ScalableInt(1),
			out _,
			extraComponent: new TargetTagRequirementsEffectComponent(
				ongoingTagRequirements: new TagRequirements(IgnoreTags: TagsOf("color.red"))));

		abilityHandle.Should().NotBeNull();

		// ...and also granted permanently, which keeps it enabled because a permanent grant ignores inhibition.
		entity.Abilities.GrantAbilityPermanently(abilityData, 1, LevelComparison.None, sourceEntity: null);

		CreateAndApplyTagEffect(entity, TagsOf("color.red"));

		abilityHandle.IsInhibited.Should().BeFalse();

		int changedCount = 0;
		entity.Abilities.OnAbilityChanged += _ => changedCount++;

		// Revoking the permanent share leaves only the inhibited effect grant, so the ability must become inhibited.
		entity.Abilities.RevokeAbility(abilityHandle).Should().BeTrue();

		entity.Abilities.GrantedAbilities.Should().ContainSingle();
		abilityHandle.IsInhibited.Should().BeTrue();
		changedCount.Should().Be(1);

		abilityHandle.TryActivate(out AbilityActivationFailures failureFlags).Should().BeFalse();
		failureFlags.Should().Be(AbilityActivationFailures.Inhibited);
	}

	[Fact]
	[Trait("Clear ability", null)]
	public void Clearing_an_ability_that_is_not_granted_reports_failure()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);
		TestEntity otherEntity = new(_tagsManager, _cuesManager);

		AbilityData abilityData = CreateAbilityData(
			"Fireball",
			[new ScalableFloat(3f)],
			["simple.tag"],
			"TestAttributeSet.Attribute90",
			new ScalableFloat(-1));

		AbilityHandle otherHandle = otherEntity.Abilities.GrantAbilityPermanently(
			abilityData,
			1,
			LevelComparison.None,
			sourceEntity: null);

		entity.Abilities.ClearAbility(otherHandle).Should().BeFalse();

		otherEntity.Abilities.GrantedAbilities.Should().ContainSingle();
	}

	[Fact]
	[Trait("Clear ability", null)]
	public void ClearAllAbilities_removes_every_ability_including_active_ones()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);

		var ownedTags = new TagContainer(_tagsManager, TestUtils.StringToTag(_tagsManager, ["tag"]));

		AbilityData permanentData = CreateAbilityData(
			"Permanent",
			[new ScalableFloat(3f)],
			["simple.tag"],
			"TestAttributeSet.Attribute90",
			new ScalableFloat(-1),
			activationOwnedTags: ownedTags);

		AbilityData effectGrantedData = CreateAbilityData(
			"EffectGranted",
			[new ScalableFloat(3f)],
			["simple.tag"],
			"TestAttributeSet.Attribute5",
			new ScalableFloat(-1));

		AbilityHandle permanentHandle = entity.Abilities.GrantAbilityPermanently(
			permanentData,
			1,
			LevelComparison.None,
			sourceEntity: null);

		SetupAbility(entity, effectGrantedData, new ScalableInt(1), out _).Should().NotBeNull();

		entity.Abilities.GrantedAbilities.Should().HaveCount(2);

		permanentHandle.TryActivate(out AbilityActivationFailures failureFlags).Should().BeTrue();
		failureFlags.Should().Be(AbilityActivationFailures.None);
		entity.Tags.AllTags.HasAll(ownedTags).Should().BeTrue();

		entity.Abilities.ClearAllAbilities();

		entity.Abilities.GrantedAbilities.Should().BeEmpty();
		entity.Tags.AllTags.HasAny(ownedTags).Should().BeFalse();
	}

	[Fact]
	[Trait("Cooldown", null)]
	public void Cooldown_survives_a_revoke_and_regrant_and_is_reported_consistently()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);

		AbilityData abilityData = CreateAbilityData(
			"Fireball",
			[new ScalableFloat(3f)],
			["simple.tag"],
			"TestAttributeSet.Attribute90",
			new ScalableFloat(-1));

		AbilityHandle handle = entity.Abilities.GrantAbilityPermanently(
			abilityData,
			1,
			LevelComparison.None,
			sourceEntity: null);

		handle.TryActivate(out AbilityActivationFailures failureFlags).Should().BeTrue();
		failureFlags.Should().Be(AbilityActivationFailures.None);

		handle.TryCommitCooldown();
		handle.Cancel();

		entity.EffectsManager.UpdateEffects(1f);

		var simpleTag = Tag.RequestTag(_tagsManager, "simple.tag");
		handle.GetRemainingCooldownTime(simpleTag).Should().Be(2f);

		entity.Abilities.RevokeAbility(handle).Should().BeTrue();

		// The cooldown lives in an effect on the owner, so it outlives the grant. Re-granting must not hand back a
		// ready ability, and the reported time must agree with the refusal rather than reading as zero.
		AbilityHandle regrantedHandle = entity.Abilities.GrantAbilityPermanently(
			abilityData,
			1,
			LevelComparison.None,
			sourceEntity: null);

		regrantedHandle.TryActivate(out failureFlags).Should().BeFalse();
		failureFlags.Should().Be(AbilityActivationFailures.Cooldown);

		regrantedHandle.GetRemainingCooldownTime(simpleTag).Should().Be(2f);

		CooldownData[] cooldownData = regrantedHandle.GetCooldownData()!;
		cooldownData.Should().ContainSingle();
		cooldownData[0].TotalTime.Should().Be(3f);
		cooldownData[0].RemainingTime.Should().Be(2f);

		// Once it expires the ability is castable again through the new handle.
		entity.EffectsManager.UpdateEffects(2f);

		regrantedHandle.GetRemainingCooldownTime(simpleTag).Should().Be(0f);
		regrantedHandle.TryActivate(out failureFlags).Should().BeTrue();
		failureFlags.Should().Be(AbilityActivationFailures.None);
	}

	[Fact]
	[Trait("Grant ability", null)]
	public void Ability_granted_by_multiple_effects_is_removed_only_when_all_granting_effects_are_removed()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);

		AbilityData abilityData = CreateAbilityData(
			"Fireball",
			[new ScalableFloat(3f)],
			["simple.tag"],
			"TestAttributeSet.Attribute90",
			new ScalableFloat(-1));

		AbilityHandle? abilityHandle1 = SetupAbility(
			entity,
			abilityData,
			new ScalableInt(1),
			out ActiveEffectHandle? effectHandle1);

		AbilityHandle? abilityHandle2 = SetupAbility(
			entity,
			abilityData,
			new ScalableInt(1),
			out ActiveEffectHandle? effectHandle2);

		abilityHandle1.Should().NotBeNull();
		effectHandle1.Should().NotBeNull();
		abilityHandle2.Should().NotBeNull();
		effectHandle2.Should().NotBeNull();
		abilityHandle1.Should().Be(abilityHandle2);
		entity.Abilities.GrantedAbilities.Should().ContainSingle();

		entity.EffectsManager.RemoveEffect(effectHandle1);

		entity.Abilities.GrantedAbilities.Should().ContainSingle();

		entity.EffectsManager.RemoveEffect(effectHandle2);

		entity.Abilities.GrantedAbilities.Should().BeEmpty();
	}

	[Fact]
	[Trait("Grant ability", null)]
	public void Ability_is_not_granted_if_target_has_blocking_tags()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);

		AbilityData abilityData = CreateAbilityData(
			"Fireball",
			[new ScalableFloat(3f)],
			["simple.tag"],
			"TestAttributeSet.Attribute90",
			new ScalableFloat(-1));

		TagContainer? blockingTags = Tag.RequestTag(_tagsManager, "Tag").GetSingleTagContainer();
		blockingTags.Should().NotBeNull();

		var grantAbilityConfig = new GrantAbilityConfig(
			abilityData,
			new ScalableInt(1),
			AbilityDeactivationPolicy.CancelImmediately,
			AbilityDeactivationPolicy.CancelImmediately);

		var grantAbilityEffectData = new EffectData(
			"Grant Fireball",
			new DurationData(DurationType.Infinite),
			effectComponents:
			[
				new GrantAbilityEffectComponent([grantAbilityConfig]),
				new TargetTagRequirementsEffectComponent(
					applicationTagRequirements: new TagRequirements(IgnoreTags: blockingTags)),
			]);

		var grantAbilityEffect = new Effect(
			grantAbilityEffectData,
			new EffectOwnership(entity, null));

		CreateAndApplyTagEffect(entity, blockingTags);

		entity.EffectsManager.ApplyEffect(grantAbilityEffect);

		entity.Abilities.GrantedAbilities.Should().BeEmpty();
	}

	[Fact]
	[Trait("Grant ability", null)]
	public void Ability_granted_by_instant_effect_is_permanent()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);

		AbilityData abilityData = CreateAbilityData(
			"Fireball",
			[new ScalableFloat(3f)],
			["simple.tag"],
			"TestAttributeSet.Attribute90",
			new ScalableFloat(-1));

		// Grant ability with an instant effect, making it permanent.
		AbilityHandle? permanentAbilityHandle = SetupAbility(
			entity,
			abilityData,
			new ScalableInt(1),
			out _,
			durationData: new DurationData(DurationType.Instant));

		// Grant the same ability with a non-instant effect.
		AbilityHandle? temporaryAbilityHandle = SetupAbility(
			entity,
			abilityData,
			new ScalableInt(1),
			out ActiveEffectHandle? temporaryEffectHandle);

		permanentAbilityHandle.Should().NotBeNull();
		temporaryAbilityHandle.Should().NotBeNull();
		temporaryEffectHandle.Should().NotBeNull();
		permanentAbilityHandle.Should().Be(temporaryAbilityHandle);
		entity.Abilities.GrantedAbilities.Should().ContainSingle();

		// Remove the temporary effect.
		entity.EffectsManager.RemoveEffect(temporaryEffectHandle);

		// The ability should still be granted because of the initial permanent grant.
		entity.Abilities.GrantedAbilities.Should().ContainSingle();
	}

	[Fact]
	[Trait("Grant ability", null)]
	public void Ability_granted_by_same_EffectData_to_two_entities_are_different_instances()
	{
		TestEntity entity1 = new(_tagsManager, _cuesManager);
		TestEntity entity2 = new(_tagsManager, _cuesManager);

		AbilityData abilityData = CreateAbilityData(
			"Fireball",
			[new ScalableFloat(3f)],
			["simple.tag"],
			"TestAttributeSet.Attribute90",
			new ScalableFloat(-1));

		GrantAbilityConfig grantAbilityConfig = new(
			abilityData,
			new ScalableInt(1),
			AbilityDeactivationPolicy.CancelImmediately,
			AbilityDeactivationPolicy.CancelImmediately,
			false,
			false,
			LevelComparison.None);

		var grantAbilityEffectData = new EffectData(
			"GrantFireball",
			new DurationData(DurationType.Instant),
			effectComponents: [new GrantAbilityEffectComponent([grantAbilityConfig])]);

		var effect1 = new Effect(
			grantAbilityEffectData,
			new EffectOwnership(null, entity1));

		var effect2 = new Effect(
			grantAbilityEffectData,
			new EffectOwnership(null, entity2));

		entity1.EffectsManager.ApplyEffect(effect1);
		entity2.EffectsManager.ApplyEffect(effect2);

		entity1.Abilities.TryGetAbility(abilityData, out AbilityHandle? abilityHandle1, entity1);
		entity2.Abilities.TryGetAbility(abilityData, out AbilityHandle? abilityHandle2, entity2);

		abilityHandle1.Should().NotBeNull();
		abilityHandle2.Should().NotBeNull();
		abilityHandle1.Should().NotBe(abilityHandle2);
		entity1.Abilities.GrantedAbilities.Should().ContainSingle();
		entity2.Abilities.GrantedAbilities.Should().ContainSingle();
	}

	[Fact]
	[Trait("Grant ability", null)]
	public void TryGetAbility_without_source_finds_ability_granted_with_a_source()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);
		TestEntity sourceEntity = new(_tagsManager, _cuesManager);
		TestEntity otherEntity = new(_tagsManager, _cuesManager);

		AbilityData abilityData = CreateAbilityData(
			"Fireball",
			[new ScalableFloat(3f)],
			["simple.tag"],
			"TestAttributeSet.Attribute90",
			new ScalableFloat(-1));

		GrantAbilityConfig grantAbilityConfig = new(
			abilityData,
			new ScalableInt(1),
			AbilityDeactivationPolicy.CancelImmediately,
			AbilityDeactivationPolicy.CancelImmediately,
			false,
			false,
			LevelComparison.None);

		var grantAbilityEffectData = new EffectData(
			"GrantFireball",
			new DurationData(DurationType.Instant),
			effectComponents: [new GrantAbilityEffectComponent([grantAbilityConfig])]);

		var effect = new Effect(
			grantAbilityEffectData,
			new EffectOwnership(null, sourceEntity));

		entity.EffectsManager.ApplyEffect(effect);

		// Null source matches regardless of the granting source.
		entity.Abilities.TryGetAbility(abilityData, out AbilityHandle? anySourceHandle).Should().BeTrue();
		anySourceHandle.Should().NotBeNull();

		// An explicit source still filters the lookup.
		entity.Abilities.TryGetAbility(abilityData, out AbilityHandle? matchingSourceHandle, sourceEntity)
			.Should().BeTrue();
		matchingSourceHandle.Should().Be(anySourceHandle);

		entity.Abilities.TryGetAbility(abilityData, out AbilityHandle? wrongSourceHandle, otherEntity)
			.Should().BeFalse();
		wrongSourceHandle.Should().BeNull();
	}

	[Fact]
	[Trait("Grant ability", null)]
	public void TryGetAbility_with_exact_source_match_finds_the_sourceless_instance()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);
		TestEntity sourceEntity = new(_tagsManager, _cuesManager);

		AbilityData abilityData = CreateAbilityData(
			"Fireball",
			[new ScalableFloat(3f)],
			["simple.tag"],
			"TestAttributeSet.Attribute90",
			new ScalableFloat(-1));

		// The same data granted twice: once by a source entity and once without a source.
		AbilityHandle sourcedHandle = entity.Abilities.GrantAbilityPermanently(
			abilityData,
			1,
			LevelComparison.None,
			sourceEntity);
		AbilityHandle sourcelessHandle = entity.Abilities.GrantAbilityPermanently(
			abilityData,
			1,
			LevelComparison.None,
			sourceEntity: null);

		sourcelessHandle.Should().NotBe(sourcedHandle);
		entity.Abilities.GrantedAbilities.Should().HaveCount(2);

		// An exact match with a null source finds specifically the sourceless instance.
		entity.Abilities.TryGetAbility(
				abilityData,
				out AbilityHandle? exactSourcelessHandle,
				source: null,
				exactSourceMatch: true)
			.Should().BeTrue();
		exactSourcelessHandle.Should().Be(sourcelessHandle);

		// An exact match with a source entity behaves like the plain source filter.
		entity.Abilities.TryGetAbility(
				abilityData,
				out AbilityHandle? exactSourcedHandle,
				sourceEntity,
				exactSourceMatch: true)
			.Should().BeTrue();
		exactSourcedHandle.Should().Be(sourcedHandle);

		// Without the exact flag, a null source still matches any instance.
		entity.Abilities.TryGetAbility(abilityData, out AbilityHandle? anySourceHandle).Should().BeTrue();
		anySourceHandle.Should().NotBeNull();
	}

	[Theory]
	[Trait("Grant ability", null)]
	[InlineData(true)]
	[InlineData(false)]
	public void Permanent_grants_from_a_second_source_share_its_ability(bool hasEntity)
	{
		TestEntity entity = new(_tagsManager, _cuesManager);
		TestEntity? secondSource = hasEntity ? new(_tagsManager, _cuesManager) : null;

		AbilityData abilityData = CreateAbilityData(
			"Fireball",
			[new ScalableFloat(3f)],
			["simple.tag"],
			"TestAttributeSet.Attribute90",
			new ScalableFloat(-1));

		AbilityHandle first = Grant(entity);
		AbilityHandle second = Grant(secondSource);

		Grant(secondSource).Should().Be(second);
		entity.Abilities.GrantedAbilities.Should().BeEquivalentTo([first, second]);

		entity.Abilities.RevokeAbility(second).Should().BeTrue();
		entity.Abilities.GrantedAbilities.Should().Equal(first);

		AbilityHandle Grant(TestEntity? source)
		{
			return entity.Abilities.GrantAbilityPermanently(abilityData, 1, LevelComparison.None, source);
		}
	}

	[Theory]
	[Trait("Grant ability", null)]
	[InlineData(true)]
	[InlineData(false)]
	public void Effects_from_a_second_source_share_its_ability(bool hasEntity)
	{
		TestEntity entity = new(_tagsManager, _cuesManager);
		TestEntity? secondSource = hasEntity ? new(_tagsManager, _cuesManager) : null;

		AbilityData abilityData = CreateAbilityData(
			"Fireball",
			[new ScalableFloat(3f)],
			["simple.tag"],
			"TestAttributeSet.Attribute90",
			new ScalableFloat(-1));

		AbilityHandle? first = SetupAbility(entity, abilityData, new ScalableInt(1), out _, sourceEntity: entity);
		SetupAbility(
			entity,
			abilityData,
			new ScalableInt(1),
			out ActiveEffectHandle? second,
			sourceEntity: secondSource);
		SetupAbility(
			entity,
			abilityData,
			new ScalableInt(1),
			out ActiveEffectHandle? third,
			sourceEntity: secondSource);

		entity.Abilities.GrantedAbilities.Should().HaveCount(2);

		entity.EffectsManager.RemoveEffect(second!);
		entity.Abilities.GrantedAbilities.Should().HaveCount(2);

		entity.EffectsManager.RemoveEffect(third!);
		entity.Abilities.GrantedAbilities.Should().Equal(first!);
	}

	[Fact]
	[Trait("Grant ability", null)]
	public void Ability_granted_by_late_instant_effect_is_permanent()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);

		AbilityData abilityData = CreateAbilityData(
			"Fireball",
			[new ScalableFloat(3f)],
			["simple.tag"],
			"TestAttributeSet.Attribute90",
			new ScalableFloat(-1));

		// Grant the same ability with a non-instant effect.
		AbilityHandle? temporaryAbilityHandle = SetupAbility(
			entity,
			abilityData,
			new ScalableInt(1),
			out ActiveEffectHandle? temporaryEffectHandle);

		temporaryAbilityHandle.Should().NotBeNull();
		temporaryEffectHandle.Should().NotBeNull();
		entity.Abilities.GrantedAbilities.Should().ContainSingle();

		// Grant ability with an instant effect, making it permanent.
		AbilityHandle? permanentAbilityHandle = SetupAbility(
			entity,
			abilityData,
			new ScalableInt(1),
			out _,
			durationData: new DurationData(DurationType.Instant));

		permanentAbilityHandle.Should().Be(temporaryAbilityHandle);

		// Remove the temporary effect.
		entity.EffectsManager.RemoveEffect(temporaryEffectHandle);

		// The ability should still be granted because of the initial permanent grant.
		entity.Abilities.GrantedAbilities.Should().ContainSingle();
	}

	[Fact]
	[Trait("Inhibit ability", null)]
	public void Ability_granted_by_instant_effect_is_not_inhibited()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);

		AbilityData abilityData = CreateAbilityData(
			"Fireball",
			[new ScalableFloat(3f)],
			["simple.tag"],
			"TestAttributeSet.Attribute90",
			new ScalableFloat(-1));

		// Grant ability with an instant effect, making it permanent.
		AbilityHandle? abilityHandle = SetupAbility(
			entity,
			abilityData,
			new ScalableInt(1),
			out _,
			durationData: new DurationData(DurationType.Instant));

		TagContainer? ignoreTags = Tag.RequestTag(_tagsManager, "Tag").GetSingleTagContainer();
		ignoreTags.Should().NotBeNull();

		// Grant the same ability with a non-instant, inhibitable effect.
		SetupAbility(
			entity,
			abilityData,
			new ScalableInt(1),
			out _,
			extraComponent: new TargetTagRequirementsEffectComponent(
				ongoingTagRequirements: new TagRequirements(
					IgnoreTags: ignoreTags)));

		abilityHandle.Should().NotBeNull();
		entity.Abilities.GrantedAbilities.Should().ContainSingle();

		// Inhibit the temporary effect by adding the tag.
		CreateAndApplyTagEffect(entity, ignoreTags);

		// The ability should not be inhibited because it was granted permanently.
		abilityHandle.IsInhibited.Should().BeFalse();
	}

	[Fact]
	[Trait("Inhibit ability", null)]
	public void Ability_granted_by_late_instant_effect_is_not_inhibited()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);

		AbilityData abilityData = CreateAbilityData(
			"Fireball",
			[new ScalableFloat(3f)],
			["simple.tag"],
			"TestAttributeSet.Attribute90",
			new ScalableFloat(-1));

		TagContainer? ignoreTags = Tag.RequestTag(_tagsManager, "Tag").GetSingleTagContainer();
		ignoreTags.Should().NotBeNull();

		// Grant the same ability with a non-instant, inhibitable effect.
		AbilityHandle? abilityHandle = SetupAbility(
			entity,
			abilityData,
			new ScalableInt(1),
			out _,
			extraComponent: new TargetTagRequirementsEffectComponent(
				ongoingTagRequirements: new TagRequirements(
					IgnoreTags: ignoreTags)));

		abilityHandle.Should().NotBeNull();
		entity.Abilities.GrantedAbilities.Should().ContainSingle();

		// Inhibit the temporary effect by adding the tag.
		CreateAndApplyTagEffect(entity, ignoreTags);

		// The ability should now be inhibited.
		abilityHandle.IsInhibited.Should().BeTrue();

		// Grant ability with an instant effect, making it permanent and removing inhibition.
		SetupAbility(
			entity,
			abilityData,
			new ScalableInt(1),
			out _,
			durationData: new DurationData(DurationType.Instant));

		// The ability should no longer be inhibited.
		abilityHandle.IsInhibited.Should().BeFalse();
	}

	[Fact]
	[Trait("Inhibit ability", null)]
	public void Ability_is_inhibited_only_when_all_granting_effects_are_inhibited()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);

		AbilityData abilityData = CreateAbilityData(
			"Fireball",
			[new ScalableFloat(3f)],
			["simple.tag"],
			"TestAttributeSet.Attribute90",
			new ScalableFloat(-1));

		TagContainer? ignoreTags1 = Tag.RequestTag(_tagsManager, "Simple.Tag").GetSingleTagContainer();
		TagContainer? ignoreTags2 = Tag.RequestTag(_tagsManager, "Other.Tag").GetSingleTagContainer();
		ignoreTags1.Should().NotBeNull();
		ignoreTags2.Should().NotBeNull();

		AbilityHandle? abilityHandle = SetupAbility(
			entity,
			abilityData,
			new ScalableInt(1),
			out _,
			extraComponent: new TargetTagRequirementsEffectComponent(
				ongoingTagRequirements: new TagRequirements(
					IgnoreTags: ignoreTags1)));

		SetupAbility(
			entity,
			abilityData,
			new ScalableInt(1),
			out _,
			extraComponent: new TargetTagRequirementsEffectComponent(
				ongoingTagRequirements: new TagRequirements(
					IgnoreTags: ignoreTags2)));

		abilityHandle.Should().NotBeNull();
		entity.Abilities.GrantedAbilities.Should().ContainSingle();
		abilityHandle.TryActivate(out AbilityActivationFailures failureFlags).Should().BeTrue();
		failureFlags.Should().Be(AbilityActivationFailures.None);
		abilityHandle.IsActive.Should().BeTrue();

		// Inhibit the first effect.
		CreateAndApplyTagEffect(entity, ignoreTags1);

		// Ability should not be inhibited yet, but it should be deactivated.
		abilityHandle.IsInhibited.Should().BeFalse();
		abilityHandle.IsActive.Should().BeFalse();

		// Inhibit the second effect.
		CreateAndApplyTagEffect(entity, ignoreTags2);

		// Now the ability should be fully inhibited.
		abilityHandle.IsInhibited.Should().BeTrue();
	}

	[Fact]
	[Trait("Inhibit ability", null)]
	public void Inhibition_is_scoped_to_the_ability_own_grant_sources()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);

		AbilityData inhibitedAbilityData = CreateAbilityData(
			"Fireball",
			[new ScalableFloat(3f)],
			["item.consumable.potion.health"],
			"TestAttributeSet.Attribute90",
			new ScalableFloat(-1));

		AbilityData untouchedAbilityData = CreateAbilityData(
			"Frostbolt",
			[new ScalableFloat(3f)],
			["item.consumable.potion.mana"],
			"TestAttributeSet.Attribute90",
			new ScalableFloat(-1));

		TagContainer? ignoreTags = Tag.RequestTag(_tagsManager, "Simple.Tag").GetSingleTagContainer();
		TagContainer? otherIgnoreTags = Tag.RequestTag(_tagsManager, "Other.Tag").GetSingleTagContainer();
		ignoreTags.Should().NotBeNull();
		otherIgnoreTags.Should().NotBeNull();

		AbilityHandle? inhibitedHandle = SetupAbility(
			entity,
			inhibitedAbilityData,
			new ScalableInt(1),
			out _,
			extraComponent: new TargetTagRequirementsEffectComponent(
				ongoingTagRequirements: new TagRequirements(
					IgnoreTags: ignoreTags)));

		AbilityHandle? untouchedHandle = SetupAbility(
			entity,
			untouchedAbilityData,
			new ScalableInt(1),
			out _,
			extraComponent: new TargetTagRequirementsEffectComponent(
				ongoingTagRequirements: new TagRequirements(
					IgnoreTags: otherIgnoreTags)));

		inhibitedHandle.Should().NotBeNull();
		untouchedHandle.Should().NotBeNull();
		entity.Abilities.GrantedAbilities.Should().HaveCount(2);

		// Inhibit every grant source of the first ability only.
		CreateAndApplyTagEffect(entity, ignoreTags);

		// The first ability is fully inhibited even though the second ability's grant is still active.
		inhibitedHandle.IsInhibited.Should().BeTrue();
		untouchedHandle.IsInhibited.Should().BeFalse();

		inhibitedHandle.TryActivate(out AbilityActivationFailures failureFlags).Should().BeFalse();
		failureFlags.Should().Be(AbilityActivationFailures.Inhibited);

		bool activated = untouchedHandle.TryActivate(out failureFlags);
		failureFlags.Should().Be(AbilityActivationFailures.None);
		activated.Should().BeTrue();
	}

	[Fact]
	[Trait("Inhibit ability", null)]
	public void Grant_source_with_Ignore_inhibition_policy_keeps_ability_enabled()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);

		AbilityData abilityData = CreateAbilityData(
			"Fireball",
			[new ScalableFloat(3f)],
			["item.equipment.weapon.sword"],
			"TestAttributeSet.Attribute90",
			new ScalableFloat(-1));

		TagContainer? ignoreTags1 = Tag.RequestTag(_tagsManager, "Color.Red").GetSingleTagContainer();
		TagContainer? ignoreTags2 = Tag.RequestTag(_tagsManager, "Color.Blue").GetSingleTagContainer();
		ignoreTags1.Should().NotBeNull();
		ignoreTags2.Should().NotBeNull();

		// One grant reacts to inhibition, the other ignores it entirely.
		AbilityHandle? abilityHandle = SetupAbility(
			entity,
			abilityData,
			new ScalableInt(1),
			out _,
			grantedAbilityInhibitionPolicy: AbilityDeactivationPolicy.CancelImmediately,
			extraComponent: new TargetTagRequirementsEffectComponent(
				ongoingTagRequirements: new TagRequirements(
					IgnoreTags: ignoreTags1)));

		SetupAbility(
			entity,
			abilityData,
			new ScalableInt(1),
			out _,
			grantedAbilityInhibitionPolicy: AbilityDeactivationPolicy.Ignore,
			extraComponent: new TargetTagRequirementsEffectComponent(
				ongoingTagRequirements: new TagRequirements(
					IgnoreTags: ignoreTags2)));

		abilityHandle.Should().NotBeNull();
		entity.Abilities.GrantedAbilities.Should().ContainSingle();

		// Inhibit both granting effects, the Ignore one first so that the reacting grant is the one that
		// re-evaluates the ability while every source is already inhibited.
		CreateAndApplyTagEffect(entity, ignoreTags2);
		CreateAndApplyTagEffect(entity, ignoreTags1);

		// The Ignore grant does not react to its effect being inhibited, so it keeps the ability enabled.
		abilityHandle.IsInhibited.Should().BeFalse();
		abilityHandle.TryActivate(out AbilityActivationFailures failureFlags).Should().BeTrue();
		failureFlags.Should().Be(AbilityActivationFailures.None);
	}

	[Fact]
	[Trait("Inhibit ability", null)]
	public void Inhibited_ability_becomes_active_if_new_non_inhibited_source_is_added()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);

		AbilityData abilityData = CreateAbilityData(
			"Fireball",
			[new ScalableFloat(3f)],
			["simple.tag"],
			"TestAttributeSet.Attribute90",
			new ScalableFloat(-1));

		TagContainer? ignoreTags = Tag.RequestTag(_tagsManager, "Tag").GetSingleTagContainer();
		ignoreTags.Should().NotBeNull();

		AbilityHandle? abilityHandle = SetupAbility(
			entity,
			abilityData,
			new ScalableInt(1),
			out _,
			extraComponent: new TargetTagRequirementsEffectComponent(
				ongoingTagRequirements: new TagRequirements(
					IgnoreTags: ignoreTags)));

		abilityHandle.Should().NotBeNull();

		// Inhibit the ability.
		CreateAndApplyTagEffect(entity, ignoreTags);

		abilityHandle.IsInhibited.Should().BeTrue();

		// Add a new, non-inhibited source for the same ability.
		SetupAbility(
			entity,
			abilityData,
			new ScalableInt(1),
			out _);

		// The ability should no longer be inhibited.
		abilityHandle.IsInhibited.Should().BeFalse();
	}

	[Fact]
	[Trait("Inhibit ability", null)]
	public void Inhibiting_the_grant_cancels_every_instance_of_a_per_execution_ability()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);

		TagContainer ownedTags = TagsOf("color.red");

		AbilityData abilityData = CreateAbilityData(
			"PerExecutionInhibition",
			[new ScalableFloat(3f)],
			["simple.tag"],
			"TestAttributeSet.Attribute5",
			new ScalableFloat(-1),
			instancingPolicy: AbilityInstancingPolicy.PerExecution,
			activationOwnedTags: ownedTags);

		// Kept apart from the activation owned tags, so starting an instance is not what inhibits the grant.
		TagContainer? ignoreTags = Tag.RequestTag(_tagsManager, "other.tag").GetSingleTagContainer();
		ignoreTags.Should().NotBeNull();

		AbilityHandle? abilityHandle = SetupAbility(
			entity,
			abilityData,
			new ScalableInt(1),
			out _,
			extraComponent: new TargetTagRequirementsEffectComponent(
				ongoingTagRequirements: new TagRequirements(
					IgnoreTags: ignoreTags)));

		abilityHandle.Should().NotBeNull();

		for (int i = 0; i < 3; i++)
		{
			abilityHandle.TryActivate(out AbilityActivationFailures failureFlags).Should().BeTrue();
			failureFlags.Should().Be(AbilityActivationFailures.None);
		}

		abilityHandle.IsActive.Should().BeTrue();
		entity.Tags.AllTags.HasAll(ownedTags).Should().BeTrue();

		// Inhibit the granting effect.
		CreateAndApplyTagEffect(entity, ignoreTags);

		abilityHandle.IsInhibited.Should().BeTrue();

		// Every instance must be cancelled, not just the most recent one. An inhibited ability that is still running
		// contradicts CancelImmediately, and the survivors would hold their activation owned tags on the entity while
		// nothing is allowed to activate the ability again.
		abilityHandle.IsActive.Should().BeFalse();
		entity.Tags.AllTags.HasAny(ownedTags).Should().BeFalse();
	}

	[Fact]
	[Trait("Inhibit ability", null)]
	public void Inhibiting_the_grant_reports_the_ability_as_canceled()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);

		AbilityData abilityData = CreateAbilityData(
			"Fireball",
			[new ScalableFloat(3f)],
			["simple.tag"],
			"TestAttributeSet.Attribute90",
			new ScalableFloat(-1));

		TagContainer? ignoreTags = Tag.RequestTag(_tagsManager, "other.tag").GetSingleTagContainer();
		ignoreTags.Should().NotBeNull();

		AbilityHandle? abilityHandle = SetupAbility(
			entity,
			abilityData,
			new ScalableInt(1),
			out _,
			extraComponent: new TargetTagRequirementsEffectComponent(
				ongoingTagRequirements: new TagRequirements(
					IgnoreTags: ignoreTags)));

		abilityHandle.Should().NotBeNull();

		AbilityEndedData? capturedData = null;
		entity.Abilities.OnAbilityEnded += x => capturedData = x;

		abilityHandle.TryActivate(out AbilityActivationFailures failureFlags).Should().BeTrue();
		failureFlags.Should().Be(AbilityActivationFailures.None);

		// Inhibit the granting effect.
		CreateAndApplyTagEffect(entity, ignoreTags);

		// A grant inhibited under CancelImmediately tears the ability away rather than letting it finish, exactly as a
		// removal does, so listeners have to be able to tell it apart from a natural ending.
		capturedData.Should().NotBeNull();
		capturedData.Value.WasCanceled.Should().BeTrue();
	}

	[Fact]
	[Trait("Inhibit ability", null)]
	public void Inhibition_policy_RemoveOnEnd_inhibits_after_deactivation()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);

		AbilityData abilityData = CreateAbilityData(
			"Fireball",
			[new ScalableFloat(3f)],
			["simple.tag"],
			"TestAttributeSet.Attribute90",
			new ScalableFloat(-1));

		TagContainer? ignoreTags = Tag.RequestTag(_tagsManager, "Tag").GetSingleTagContainer();
		ignoreTags.Should().NotBeNull();

		AbilityHandle? abilityHandle = SetupAbility(
			entity,
			abilityData,
			new ScalableInt(1),
			out _,
			grantedAbilityInhibitionPolicy: AbilityDeactivationPolicy.RemoveOnEnd,
			extraComponent: new TargetTagRequirementsEffectComponent(
				ongoingTagRequirements: new TagRequirements(
					IgnoreTags: ignoreTags)));

		abilityHandle.Should().NotBeNull();

		abilityHandle.TryActivate(out AbilityActivationFailures failureFlags).Should().BeTrue();
		failureFlags.Should().Be(AbilityActivationFailures.None);
		abilityHandle.IsActive.Should().BeTrue();

		// Inhibit the granting effect.
		CreateAndApplyTagEffect(entity, ignoreTags);

		// With RemoveOnEnd policy, the ability is not inhibited while active.
		abilityHandle.IsInhibited.Should().BeFalse();
		abilityHandle.IsActive.Should().BeTrue();

		// End the ability.
		abilityHandle.Cancel();

		// Now that it's no longer active, it should become inhibited.
		abilityHandle.IsActive.Should().BeFalse();
		abilityHandle.IsInhibited.Should().BeTrue();
	}

	[Fact]
	[Trait("Inhibit ability", null)]
	public void Inhibition_policy_Ignore_prevents_inhibition()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);

		AbilityData abilityData = CreateAbilityData(
			"Fireball",
			[new ScalableFloat(3f)],
			["simple.tag"],
			"TestAttributeSet.Attribute90",
			new ScalableFloat(-1));

		TagContainer? ignoreTags = Tag.RequestTag(_tagsManager, "Tag").GetSingleTagContainer();
		ignoreTags.Should().NotBeNull();

		AbilityHandle? abilityHandle = SetupAbility(
			entity,
			abilityData,
			new ScalableInt(1),
			out _,
			grantedAbilityInhibitionPolicy: AbilityDeactivationPolicy.Ignore,
			extraComponent: new TargetTagRequirementsEffectComponent(
				ongoingTagRequirements: new TagRequirements(
					IgnoreTags: ignoreTags)));

		abilityHandle.Should().NotBeNull();

		abilityHandle.TryActivate(out AbilityActivationFailures failureFlags).Should().BeTrue();
		failureFlags.Should().Be(AbilityActivationFailures.None);

		// Inhibit the granting effect.
		CreateAndApplyTagEffect(entity, ignoreTags);

		// With Ignore policy, the ability is never inhibited.
		abilityHandle.IsInhibited.Should().BeFalse();
		abilityHandle.IsActive.Should().BeTrue();

		abilityHandle.Cancel();

		abilityHandle.IsInhibited.Should().BeFalse();
		abilityHandle.IsActive.Should().BeFalse();
	}

	[Fact]
	[Trait("Inhibit ability", null)]
	public void Effect_inhibited_at_application_grant_inhibited_abilities()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);

		AbilityData abilityData = CreateAbilityData(
			"Fireball",
			[new ScalableFloat(3f)],
			["simple.tag"],
			"TestAttributeSet.Attribute90",
			new ScalableFloat(-1));

		TagContainer? ignoreTags = Tag.RequestTag(_tagsManager, "Tag").GetSingleTagContainer();

		CreateAndApplyTagEffect(entity, ignoreTags!);

		AbilityHandle? abilityHandle = SetupAbility(
			entity,
			abilityData,
			new ScalableInt(1),
			out _,
			extraComponent: new TargetTagRequirementsEffectComponent(
				ongoingTagRequirements: new TagRequirements(
					IgnoreTags: ignoreTags)));

		abilityHandle.Should().NotBeNull();
		entity.Abilities.GrantedAbilities.Should().ContainSingle();
		abilityHandle.IsInhibited.Should().BeTrue();
	}

	[Fact]
	[Trait("Inhibit ability", null)]
	public void Grants_with_different_inhibit_policies_work_independently()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);

		AbilityData abilityData = CreateAbilityData(
			"Fireball",
			[new ScalableFloat(3f)],
			["simple.tag"],
			"TestAttributeSet.Attribute90",
			new ScalableFloat(-1));

		TagContainer? ignoreTags = Tag.RequestTag(_tagsManager, "tag").GetSingleTagContainer();
		ignoreTags.Should().NotBeNull();

		AbilityHandle? abilityHandle = SetupAbility(
			entity,
			abilityData,
			new ScalableInt(1),
			out _,
			grantedAbilityInhibitionPolicy: AbilityDeactivationPolicy.RemoveOnEnd,
			extraComponent: new TargetTagRequirementsEffectComponent(
				ongoingTagRequirements: new TagRequirements(
					IgnoreTags: ignoreTags)));

		abilityHandle.Should().NotBeNull();

		TagContainer? ignoreTags2 = Tag.RequestTag(_tagsManager, "simple.tag").GetSingleTagContainer();
		ignoreTags2.Should().NotBeNull();

		AbilityHandle? abilityHandle2 = SetupAbility(
			entity,
			abilityData,
			new ScalableInt(1),
			out _,
			grantedAbilityInhibitionPolicy: AbilityDeactivationPolicy.CancelImmediately,
			extraComponent: new TargetTagRequirementsEffectComponent(
				ongoingTagRequirements: new TagRequirements(
					IgnoreTags: ignoreTags2)));

		abilityHandle2.Should().NotBeNull();
		abilityHandle.Should().Be(abilityHandle2);

		abilityHandle.TryActivate(out AbilityActivationFailures failureFlags).Should().BeTrue();
		failureFlags.Should().Be(AbilityActivationFailures.None);
		abilityHandle.IsActive.Should().BeTrue();
		abilityHandle2.IsActive.Should().BeTrue();

		// Inhibit the granting effect with RemoveOnEnd policy.
		CreateAndApplyTagEffect(entity, ignoreTags);

		// With RemoveOnEnd policy, the ability is not inhibited while active.
		abilityHandle.IsInhibited.Should().BeFalse();
		abilityHandle.IsActive.Should().BeTrue();
		abilityHandle2.IsInhibited.Should().BeFalse();
		abilityHandle2.IsActive.Should().BeTrue();

		// Inhibit the second granting effect with CancelImmediately policy.
		CreateAndApplyTagEffect(entity, ignoreTags2);

		// Now that it's no longer active, it should become inhibited.
		abilityHandle.IsActive.Should().BeFalse();
		abilityHandle.IsInhibited.Should().BeTrue();
		abilityHandle2.IsActive.Should().BeFalse();
		abilityHandle2.IsInhibited.Should().BeTrue();
	}

	[Fact]
	[Trait("Grant ability", null)]
	public void Ability_level_is_set_correctly()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);

		AbilityData abilityData = CreateAbilityData(
			"Fireball",
			[new ScalableFloat(3f)],
			["simple.tag"],
			"TestAttributeSet.Attribute90",
			new ScalableFloat(-1));

		AbilityHandle? abilityHandle = SetupAbility(
			entity,
			abilityData,
			new ScalableInt(5), // Grant at level 5
			out _);

		abilityHandle.Should().NotBeNull();
		abilityHandle.Level.Should().Be(5);
	}

	[Fact]
	[Trait("Grant ability", null)]
	public void Ability_level_scales_with_curve()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);

		var levelCurve = new Curve(
			[
				new CurveKey(1, 1f), // Effect level 1 -> Ability level 1
				new CurveKey(2, 3f), // Effect level 2 -> Ability level 3
				new CurveKey(3, 5f), // Effect level 3 -> Ability level 5
			]);

		AbilityData abilityData = CreateAbilityData(
			"Fireball",
			[new ScalableFloat(3f)],
			["simple.tag"],
			"TestAttributeSet.Attribute90",
			new ScalableFloat(-1));

		// Grant ability with a scaling level based on the effect's level
		AbilityHandle? abilityHandle = SetupAbility(
			entity,
			abilityData,
			new ScalableInt(1, levelCurve),
			out _,
			effectLevel: 2); // Granting effect is level 2

		abilityHandle.Should().NotBeNull();
		abilityHandle.Level.Should().Be(3); // Curve should evaluate to 3
	}

	[Fact]
	[Trait("Grant ability", null)]
	public void Ability_level_override_policy_works_correctly()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);

		AbilityData abilityData = CreateAbilityData(
			"Fireball",
			[new ScalableFloat(3f)],
			["simple.tag"],
			"TestAttributeSet.Attribute90",
			new ScalableFloat(-1));

		// Grant at level 2
		AbilityHandle? abilityHandle = SetupAbility(
			entity,
			abilityData,
			new ScalableInt(2),
			out _);

		abilityHandle.Should().NotBeNull();
		abilityHandle.Level.Should().Be(2);

		// Grant again at level 3 with override policy for higher levels
		SetupAbility(
			entity,
			abilityData,
			new ScalableInt(3),
			out _,
			levelOverridePolicy: LevelComparison.Higher);

		abilityHandle.Level.Should().Be(3);

		// Grant again at level 1 with the same policy; level should not change
		SetupAbility(
			entity,
			abilityData,
			new ScalableInt(1),
			out _,
			levelOverridePolicy: LevelComparison.Higher);

		abilityHandle.Level.Should().Be(3);

		// Grant again at level 5 with override policy for lower or equal levels
		SetupAbility(
			entity,
			abilityData,
			new ScalableInt(5),
			out _,
			levelOverridePolicy: LevelComparison.Lower | LevelComparison.Equal);

		abilityHandle.Level.Should().Be(3);
	}

	[Theory]
	[Trait("Grant ability", null)]
	[InlineData(true)]
	[InlineData(false)]
	public void An_ability_granted_at_another_level_costs_and_cools_down_as_that_level_does(bool isPermanent)
	{
		var entity = new TestEntity(_tagsManager, _cuesManager);
		var source = new TestEntity(_tagsManager, _cuesManager);
		var perLevel = new Curve([new CurveKey(1, 1), new CurveKey(2, 2)]);
		AbilityData abilityData = CreateAbilityData(
			"Fireball",
			[new ScalableFloat(3f, perLevel)],
			["simple.tag"],
			"TestAttributeSet.Attribute90",
			new ScalableFloat(-10, perLevel));
		entity.Abilities.GrantAbilityPermanently(abilityData, 1, LevelComparison.None, entity);
		AbilityHandle ability = Grant(1);
		EntitySnapshot atLevelOne = EntitySimulation.CaptureSnapshot(entity);
		Grant(2).Should().Be(ability);

		ability.GetCostData()![0].Cost.Should().Be(-20);
		ability.TryCommitAbility().Should().BeTrue();
		TestUtils.TestAttribute(entity, "TestAttributeSet.Attribute90", [70, 70, 0, 0]);
		ability.GetCooldownData()![0].TotalTime.Should().Be(6);

		EntitySimulation.RestoreSnapshot(entity, atLevelOne);
		ability.TryCommitAbility().Should().BeTrue();
		TestUtils.TestAttribute(entity, "TestAttributeSet.Attribute90", [80, 80, 0, 0]);
		ability.GetCooldownData()![0].TotalTime.Should().Be(3);

		AbilityHandle Grant(int level)
		{
			return isPermanent
				? entity.Abilities.GrantAbilityPermanently(abilityData, level, LevelComparison.Higher, source)
				: SetupAbility(
					entity,
					abilityData,
					new ScalableInt(level),
					out _,
					sourceEntity: source,
					levelOverridePolicy: LevelComparison.Higher)!;
		}
	}

	[Fact]
	[Trait("Grant ability", null)]
	public void An_ability_goes_to_its_new_level_whole_though_a_handler_throws()
	{
		var entity = new TestEntity(_tagsManager, _cuesManager);
		AbilityData abilityData = CreateLevelingAbility();
		AbilityHandle ability = entity.Abilities.GrantAbilityPermanently(abilityData, 1, LevelComparison.None, null);
		ability.TryCommitAbility().Should().BeTrue();
		int announced = 0;
		entity.Abilities.OnAbilityChanged += x => announced = x.Level;
		entity.Attributes["TestAttributeSet.Attribute2"].OnValueChanged +=
			(_, _) => throw new InvalidOperationException("handler");

		entity.Invoking(x => x.Abilities.GrantAbilityPermanently(abilityData, 2, LevelComparison.Higher, null))
			.Should().Throw<InvalidOperationException>().WithMessage("handler");

		ability.Level.Should().Be(2);
		ability.GetCostData()![0].Cost.Should().Be(-20);
		announced.Should().Be(2);
	}

	[Theory]
	[Trait("Grant ability", null)]
	[InlineData(false)]
	[InlineData(true)]
	public void A_running_cooldown_follows_the_ability_to_its_new_level(bool isRaisedAgain)
	{
		var entity = new TestEntity(_tagsManager, _cuesManager);
		AbilityData abilityData = CreateLevelingAbility();
		AbilityHandle ability = entity.Abilities.GrantAbilityPermanently(abilityData, 1, LevelComparison.None, null);
		ability.TryCommitAbility().Should().BeTrue();
		entity.EffectsManager.UpdateEffects(1);
		int level = isRaisedAgain ? 3 : 2;
		entity.EffectsManager.OnActiveEffectChanged += _ =>
		{
			if (ability.Level < level)
			{
				Grant(level);
			}
		};

		Grant(2);

		ability.Level.Should().Be(level);
		ability.GetCostData()![0].Cost.Should().Be(-10 * level);
		ability.GetCooldownData()![0].TotalTime.Should().Be(3 * level);
		ability.GetCooldownData()![0].RemainingTime.Should().Be((3 * level) - 1);
		entity.EffectsManager.UpdateEffects((3 * level) - 1);
		ability.TryCommitAbility().Should().BeTrue();
		TestUtils.TestAttribute(
			entity,
			"TestAttributeSet.Attribute90",
			[80 - (10 * level), 80 - (10 * level), 0, 0]);

		void Grant(int to)
		{
			entity.Abilities.GrantAbilityPermanently(abilityData, to, LevelComparison.Higher, null);
		}
	}

	[Fact]
	[Trait("Grant ability", null)]
	public void An_ability_granted_again_at_its_level_leaves_its_running_cooldown_alone()
	{
		var entity = new TestEntity(_tagsManager, _cuesManager);
		AbilityData abilityData = CreateLevelingAbility();
		AbilityHandle ability = entity.Abilities.GrantAbilityPermanently(abilityData, 2, LevelComparison.None, null);
		ability.TryCommitAbility().Should().BeTrue();
		int announced = 0;
		entity.EffectsManager.OnActiveEffectChanged += _ => announced++;

		entity.Abilities.GrantAbilityPermanently(
			abilityData,
			2,
			LevelComparison.Higher | LevelComparison.Equal,
			null);

		announced.Should().Be(0);
	}

	[Fact]
	[Trait("Grant ability", null)]
	public void Abilities_with_different_sources_are_separate_instances()
	{
		TestEntity entity1 = new(_tagsManager, _cuesManager);
		TestEntity entity2 = new(_tagsManager, _cuesManager);

		// Create two different AbilityData instances (differ by name)
		AbilityData abilityData1 = CreateAbilityData(
			"Fireball",
			[new ScalableFloat(3f)],
			["simple.tag"],
			"TestAttributeSet.Attribute90",
			new ScalableFloat(-1));

		// Grant the first ability
		AbilityHandle? abilityHandle1 = SetupAbility(
			entity1,
			abilityData1,
			new ScalableInt(1),
			out _,
			sourceEntity: entity1);

		// Grant the second ability
		AbilityHandle? abilityHandle2 = SetupAbility(
			entity1,
			abilityData1,
			new ScalableInt(1),
			out _,
			sourceEntity: entity2);

		abilityHandle1.Should().NotBeNull();
		abilityHandle2.Should().NotBeNull();

		// The handles should be for different ability instances
		abilityHandle1.Should().NotBe(abilityHandle2);
		entity1.Abilities.GrantedAbilities.Should().HaveCount(2);

		// Activate one and ensure the other is not affected
		abilityHandle1.TryActivate(out AbilityActivationFailures failureFlags1).Should().BeTrue();
		failureFlags1.Should().Be(AbilityActivationFailures.None);
		abilityHandle1.IsActive.Should().BeTrue();
		abilityHandle2.IsActive.Should().BeFalse();
	}

	[Fact]
	[Trait("Cooldown", null)]
	public void Ability_wont_activate_while_cooldown_is_active()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);

		AbilityData abilityData = CreateAbilityData(
			"Fireball",
			[new ScalableFloat(3f)],
			["simple.tag"],
			"TestAttributeSet.Attribute90",
			new ScalableFloat(-1));

		AbilityHandle? abilityHandle = SetupAbility(
			entity,
			abilityData,
			new ScalableInt(1),
			out _);

		abilityHandle!.TryActivate(out AbilityActivationFailures failureFlags).Should().BeTrue();
		failureFlags.Should().Be(AbilityActivationFailures.None);
		abilityHandle.IsActive.Should().BeTrue();

		abilityHandle.TryCommitCooldown();
		abilityHandle.Cancel();

		abilityHandle.TryActivate(out failureFlags).Should().BeFalse();
		failureFlags.Should().Be(AbilityActivationFailures.Cooldown);

		entity.EffectsManager.UpdateEffects(2f);

		abilityHandle.TryActivate(out failureFlags).Should().BeFalse();
		failureFlags.Should().Be(AbilityActivationFailures.Cooldown);

		entity.EffectsManager.UpdateEffects(1f);

		abilityHandle.TryActivate(out failureFlags).Should().BeTrue();
		failureFlags.Should().Be(AbilityActivationFailures.None);
	}

	[Fact]
	[Trait("Cooldown", null)]
	public void Ability_wont_activate_until_last_cooldown_effect_is_removed()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);

		AbilityData abilityData = CreateAbilityData(
			"Fireball",
			[new ScalableFloat(3f), new ScalableFloat(1f)],
			["simple.tag", "tag"],
			"TestAttributeSet.Attribute90",
			new ScalableFloat(-1));

		AbilityHandle? abilityHandle = SetupAbility(
			entity,
			abilityData,
			new ScalableInt(1),
			out _);

		abilityHandle!.TryActivate(out AbilityActivationFailures failureFlags).Should().BeTrue();
		failureFlags.Should().Be(AbilityActivationFailures.None);
		abilityHandle.IsActive.Should().BeTrue();

		abilityHandle.TryCommitCooldown();
		abilityHandle.Cancel();

		abilityHandle.TryActivate(out failureFlags).Should().BeFalse();
		failureFlags.Should().Be(AbilityActivationFailures.Cooldown);

		entity.EffectsManager.UpdateEffects(2f);

		abilityHandle.TryActivate(out failureFlags).Should().BeFalse();
		failureFlags.Should().Be(AbilityActivationFailures.Cooldown);

		entity.EffectsManager.UpdateEffects(1f);

		abilityHandle.TryActivate(out failureFlags).Should().BeTrue();
		failureFlags.Should().Be(AbilityActivationFailures.None);
	}

	[Fact]
	[Trait("Cooldown", null)]
	public void GetCooldownData_and_GetRemainingCooldownTime_return_correct_values()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);

		AbilityData abilityData = CreateAbilityData(
			"Fireball",
			[new ScalableFloat(3f), new ScalableFloat(1f)],
			["simple.tag", "tag"],
			"TestAttributeSet.Attribute90",
			new ScalableFloat(-1));

		AbilityHandle? abilityHandle = SetupAbility(
			entity,
			abilityData,
			new ScalableInt(1),
			out _);

		abilityHandle!.TryActivate(out AbilityActivationFailures failureFlags).Should().BeTrue();
		failureFlags.Should().Be(AbilityActivationFailures.None);
		abilityHandle.IsActive.Should().BeTrue();

		CooldownData[]? cooldownData = abilityHandle.GetCooldownData()!;
		cooldownData.Should().HaveCount(2);

		var simpleTag = Tag.RequestTag(_tagsManager, "simple.tag");
		var tag = Tag.RequestTag(_tagsManager, "tag");

		cooldownData[0].TotalTime.Should().Be(3f);
		cooldownData[0].RemainingTime.Should().Be(0f);
		cooldownData[0].CooldownTags.Should().Contain(simpleTag);

		cooldownData[1].TotalTime.Should().Be(1f);
		cooldownData[1].RemainingTime.Should().Be(0f);
		cooldownData[1].CooldownTags.Should().Contain(tag);

		abilityHandle.GetRemainingCooldownTime(simpleTag).Should().Be(0f);
		abilityHandle.GetRemainingCooldownTime(tag).Should().Be(0f);

		abilityHandle.TryCommitCooldown();
		abilityHandle.Cancel();

		abilityHandle.TryActivate(out failureFlags).Should().BeFalse();
		failureFlags.Should().Be(AbilityActivationFailures.Cooldown);

		cooldownData = abilityHandle.GetCooldownData()!;
		cooldownData.Should().HaveCount(2);

		cooldownData[0].TotalTime.Should().Be(3f);
		cooldownData[0].RemainingTime.Should().Be(3f);
		cooldownData[0].CooldownTags.Should().Contain(simpleTag);

		cooldownData[1].TotalTime.Should().Be(1f);
		cooldownData[1].RemainingTime.Should().Be(1f);
		cooldownData[1].CooldownTags.Should().Contain(tag);

		abilityHandle.GetRemainingCooldownTime(simpleTag).Should().Be(3f);
		abilityHandle.GetRemainingCooldownTime(tag).Should().Be(1f);

		entity.EffectsManager.UpdateEffects(0.5f);

		abilityHandle.TryActivate(out failureFlags).Should().BeFalse();
		failureFlags.Should().Be(AbilityActivationFailures.Cooldown);

		cooldownData = abilityHandle.GetCooldownData()!;
		cooldownData.Should().HaveCount(2);

		cooldownData[0].TotalTime.Should().Be(3f);
		cooldownData[0].RemainingTime.Should().Be(2.5f);
		cooldownData[0].CooldownTags.Should().Contain(simpleTag);

		cooldownData[1].TotalTime.Should().Be(1f);
		cooldownData[1].RemainingTime.Should().Be(0.5f);
		cooldownData[1].CooldownTags.Should().Contain(tag);

		abilityHandle.GetRemainingCooldownTime(simpleTag).Should().Be(2.5f);
		abilityHandle.GetRemainingCooldownTime(tag).Should().Be(0.5f);

		entity.EffectsManager.UpdateEffects(1f);

		cooldownData = abilityHandle.GetCooldownData()!;
		cooldownData.Should().HaveCount(2);

		cooldownData[0].TotalTime.Should().Be(3f);
		cooldownData[0].RemainingTime.Should().Be(1.5f);
		cooldownData[0].CooldownTags.Should().Contain(simpleTag);

		cooldownData[1].TotalTime.Should().Be(1f);
		cooldownData[1].RemainingTime.Should().Be(0f);
		cooldownData[1].CooldownTags.Should().Contain(tag);

		abilityHandle.GetRemainingCooldownTime(simpleTag).Should().Be(1.5f);
		abilityHandle.GetRemainingCooldownTime(tag).Should().Be(0f);

		entity.EffectsManager.UpdateEffects(2f);

		cooldownData = abilityHandle.GetCooldownData()!;
		cooldownData.Should().HaveCount(2);

		cooldownData[0].TotalTime.Should().Be(3f);
		cooldownData[0].RemainingTime.Should().Be(0f);
		cooldownData[0].CooldownTags.Should().Contain(simpleTag);

		cooldownData[1].TotalTime.Should().Be(1f);
		cooldownData[1].RemainingTime.Should().Be(0f);
		cooldownData[1].CooldownTags.Should().Contain(tag);

		abilityHandle.GetRemainingCooldownTime(simpleTag).Should().Be(0f);
		abilityHandle.GetRemainingCooldownTime(tag).Should().Be(0f);

		abilityHandle.TryActivate(out failureFlags).Should().BeTrue();
		failureFlags.Should().Be(AbilityActivationFailures.None);
	}

	[Theory]
	[Trait("Cost", null)]
	[InlineData(5)]
	[InlineData(-50)]
	public void Ability_wont_activate_if_cant_afford_cost(int cost)
	{
		TestEntity entity = new(_tagsManager, _cuesManager);

		AbilityData abilityData = CreateAbilityData(
			"Fireball",
			[new ScalableFloat(3f)],
			["simple.tag"],
			"TestAttributeSet.Attribute90",
			new ScalableFloat(cost),
			retriggerInstancedAbility: true);

		AbilityHandle? abilityHandle = SetupAbility(
			entity,
			abilityData,
			new ScalableInt(1),
			out _);

		abilityHandle!.TryActivate(out AbilityActivationFailures failureFlags).Should().BeTrue();
		failureFlags.Should().Be(AbilityActivationFailures.None);
		abilityHandle.IsActive.Should().BeTrue();

		abilityHandle.TryCommitCost();

		abilityHandle.TryActivate(out failureFlags).Should().BeFalse();
		failureFlags.Should().Be(AbilityActivationFailures.InsufficientResources);
	}

	[Fact]
	[Trait("Cost", null)]
	public void Commit_cost_fails_when_the_resource_can_no_longer_be_paid()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);

		AbilityData abilityData = CreateAbilityData(
			"Fireball",
			[new ScalableFloat(3f)],
			["simple.tag"],
			"TestAttributeSet.Attribute90",
			new ScalableFloat(-50),
			retriggerInstancedAbility: true);

		AbilityHandle? abilityHandle = SetupAbility(
			entity,
			abilityData,
			new ScalableInt(1),
			out _);

		abilityHandle!.TryActivate(out AbilityActivationFailures failureFlags).Should().BeTrue();
		failureFlags.Should().Be(AbilityActivationFailures.None);

		abilityHandle.TryCommitCost().Should().BeTrue();
		entity.Attributes["TestAttributeSet.Attribute90"].CurrentValue.Should().Be(40);

		// A commit can land arbitrarily late, by which point the resources checked on activation may be gone.
		abilityHandle.TryCommitCost().Should().BeFalse();
		entity.Attributes["TestAttributeSet.Attribute90"].CurrentValue.Should().Be(40);
	}

	[Fact]
	[Trait("Cooldown", null)]
	public void Commit_cooldown_fails_while_the_cooldown_is_running()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);
		var cooldownTag = Tag.RequestTag(_tagsManager, "simple.tag");

		AbilityData abilityData = CreateAbilityData(
			"Fireball",
			[new ScalableFloat(3f)],
			["simple.tag"],
			"TestAttributeSet.Attribute90",
			new ScalableFloat(-1));

		AbilityHandle? abilityHandle = SetupAbility(
			entity,
			abilityData,
			new ScalableInt(1),
			out _);

		abilityHandle!.TryActivate(out AbilityActivationFailures failureFlags).Should().BeTrue();
		failureFlags.Should().Be(AbilityActivationFailures.None);

		abilityHandle.TryCommitCooldown().Should().BeTrue();
		abilityHandle.TryCommitCooldown().Should().BeFalse();

		entity.EffectsManager.UpdateEffects(3f);
		abilityHandle.GetRemainingCooldownTime(cooldownTag).Should().Be(0f);

		abilityHandle.TryCommitCooldown().Should().BeTrue();
	}

	[Fact]
	[Trait("TryCommitAbility", null)]
	public void Commit_ability_pays_nothing_when_the_cost_can_no_longer_be_paid()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);
		var cooldownTag = Tag.RequestTag(_tagsManager, "simple.tag");

		AbilityData abilityData = CreateAbilityData(
			"Fireball",
			[new ScalableFloat(3f)],
			["simple.tag"],
			"TestAttributeSet.Attribute90",
			new ScalableFloat(-50),
			retriggerInstancedAbility: true);

		AbilityHandle? abilityHandle = SetupAbility(
			entity,
			abilityData,
			new ScalableInt(1),
			out _);

		abilityHandle!.TryActivate(out AbilityActivationFailures failureFlags).Should().BeTrue();
		failureFlags.Should().Be(AbilityActivationFailures.None);

		abilityHandle.TryCommitCost().Should().BeTrue();
		entity.Attributes["TestAttributeSet.Attribute90"].CurrentValue.Should().Be(40);

		// The cooldown could still be started, but the cost cannot be paid, so neither half is committed.
		abilityHandle.TryCommitAbility().Should().BeFalse();
		entity.Attributes["TestAttributeSet.Attribute90"].CurrentValue.Should().Be(40);
		abilityHandle.GetRemainingCooldownTime(cooldownTag).Should().Be(0f);
	}

	[Fact]
	[Trait("TryCommitAbility", null)]
	public void Commit_fails_on_an_invalid_handle()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);

		AbilityData abilityData = CreateAbilityData(
			"Fireball",
			[new ScalableFloat(3f)],
			["simple.tag"],
			"TestAttributeSet.Attribute90",
			new ScalableFloat(-1));

		AbilityHandle? abilityHandle = SetupAbility(
			entity,
			abilityData,
			new ScalableInt(1),
			out ActiveEffectHandle? effectHandle);

		abilityHandle!.IsValid.Should().BeTrue();

		entity.EffectsManager.RemoveEffect(effectHandle!);
		abilityHandle.IsValid.Should().BeFalse();

		abilityHandle.TryCommitAbility().Should().BeFalse();
		abilityHandle.TryCommitCooldown().Should().BeFalse();
		abilityHandle.TryCommitCost().Should().BeFalse();
	}

	[Fact]
	[Trait("OwnerTag requirements", null)]
	public void Ability_wont_activate_when_owner_missing_required_tag()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);

		AbilityData abilityData = CreateAbilityData(
			"Fireball",
			[new ScalableFloat(3f)],
			["simple.tag"],
			"TestAttributeSet.Attribute90",
			new ScalableFloat(-1),
			activationRequiredTags: new TagContainer(
				_tagsManager, TestUtils.StringToTag(_tagsManager, ["tag"])));

		AbilityHandle? abilityHandle = SetupAbility(
			entity,
			abilityData,
			new ScalableInt(1),
			out _);

		abilityHandle!.TryActivate(out AbilityActivationFailures failureFlags).Should().BeFalse();
		failureFlags.Should().Be(AbilityActivationFailures.OwnerTagRequirements);
		abilityHandle.IsActive.Should().BeFalse();
	}

	[Fact]
	[Trait("OwnerTag requirements", null)]
	public void Ability_wont_activate_when_owner_has_blocked_tag()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);

		AbilityData abilityData = CreateAbilityData(
			"Fireball",
			[new ScalableFloat(3f)],
			["simple.tag"],
			"TestAttributeSet.Attribute90",
			new ScalableFloat(-1),
			activationBlockedTags: new TagContainer(
				_tagsManager, TestUtils.StringToTag(_tagsManager, ["color.green"])));

		AbilityHandle? abilityHandle = SetupAbility(
			entity,
			abilityData,
			new ScalableInt(1),
			out _);

		abilityHandle!.TryActivate(out AbilityActivationFailures failureFlags).Should().BeFalse();
		failureFlags.Should().Be(AbilityActivationFailures.OwnerTagRequirements);
		abilityHandle.IsActive.Should().BeFalse();
	}

	[Fact]
	[Trait("SourceTag requirements", null)]
	public void Ability_wont_activate_when_source_missing_required_tag()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);
		TestEntity source = new(_tagsManager, _cuesManager);

		AbilityData abilityData = CreateAbilityData(
			"Fireball",
			[new ScalableFloat(3f)],
			["simple.tag"],
			"TestAttributeSet.Attribute90",
			new ScalableFloat(-1),
			sourceRequiredTags: new TagContainer(
				_tagsManager, TestUtils.StringToTag(_tagsManager, ["tag"])));

		AbilityHandle? abilityHandle = SetupAbility(
			entity,
			abilityData,
			new ScalableInt(1),
			out _,
			sourceEntity: source);

		abilityHandle!.TryActivate(out AbilityActivationFailures failureFlags).Should().BeFalse();
		failureFlags.Should().Be(AbilityActivationFailures.SourceTagRequirements);
		abilityHandle.IsActive.Should().BeFalse();
	}

	[Fact]
	[Trait("SourceTag requirements", null)]
	public void Ability_wont_activate_when_source_has_blocked_tag()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);
		TestEntity source = new(_tagsManager, _cuesManager);

		AbilityData abilityData = CreateAbilityData(
			"Fireball",
			[new ScalableFloat(3f)],
			["simple.tag"],
			"TestAttributeSet.Attribute90",
			new ScalableFloat(-1),
			sourceBlockedTags: new TagContainer(
				_tagsManager, TestUtils.StringToTag(_tagsManager, ["color.green"])));

		AbilityHandle? abilityHandle = SetupAbility(
			entity,
			abilityData,
			new ScalableInt(1),
			out _,
			sourceEntity: source);

		abilityHandle!.TryActivate(out AbilityActivationFailures failureFlags).Should().BeFalse();
		failureFlags.Should().Be(AbilityActivationFailures.SourceTagRequirements);
		abilityHandle.IsActive.Should().BeFalse();
	}

	[Fact]
	[Trait("SourceTag requirements", null)]
	public void Ability_wont_activate_when_source_is_missing_but_has_required_tags()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);

		AbilityData abilityData = CreateAbilityData(
			"Fireball",
			[new ScalableFloat(3f)],
			["simple.tag"],
			"TestAttributeSet.Attribute90",
			new ScalableFloat(-1),
			sourceRequiredTags: new TagContainer(
				_tagsManager, TestUtils.StringToTag(_tagsManager, ["tag"])));

		AbilityHandle? abilityHandle = SetupAbility(
			entity,
			abilityData,
			new ScalableInt(1),
			out _,
			sourceEntity: null);

		abilityHandle!.TryActivate(out AbilityActivationFailures failureFlags).Should().BeFalse();
		failureFlags.Should().Be(AbilityActivationFailures.SourceTagRequirements);
		abilityHandle.IsActive.Should().BeFalse();
	}

	[Fact]
	[Trait("SourceTag requirements", null)]
	public void Ability_activates_when_source_is_missing_and_has_blocked_tags()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);

		AbilityData abilityData = CreateAbilityData(
			"Fireball",
			[new ScalableFloat(3f)],
			["simple.tag"],
			"TestAttributeSet.Attribute90",
			new ScalableFloat(-1),
			sourceBlockedTags: new TagContainer(
				_tagsManager, TestUtils.StringToTag(_tagsManager, ["color.green"])));

		AbilityHandle? abilityHandle = SetupAbility(
			entity,
			abilityData,
			new ScalableInt(1),
			out _,
			sourceEntity: null);

		abilityHandle!.TryActivate(out AbilityActivationFailures failureFlags).Should().BeTrue();
		failureFlags.Should().Be(AbilityActivationFailures.None);
		abilityHandle.IsActive.Should().BeTrue();
	}

	[Fact]
	[Trait("TargetTag requirements", null)]
	public void Ability_wont_activate_when_target_missing_required_tag()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);
		TestEntity target = new(_tagsManager, _cuesManager);

		AbilityData abilityData = CreateAbilityData(
			"Fireball",
			[new ScalableFloat(3f)],
			["simple.tag"],
			"TestAttributeSet.Attribute90",
			new ScalableFloat(-1),
			targetRequiredTags: new TagContainer(
				_tagsManager, TestUtils.StringToTag(_tagsManager, ["tag"])));

		AbilityHandle? abilityHandle = SetupAbility(
			entity,
			abilityData,
			new ScalableInt(1),
			out _);

		abilityHandle!.TryActivate(out AbilityActivationFailures failureFlags, target).Should().BeFalse();
		failureFlags.Should().Be(AbilityActivationFailures.TargetTagRequirements);
		abilityHandle.IsActive.Should().BeFalse();
	}

	[Fact]
	[Trait("TargetTag requirements", null)]
	public void Ability_wont_activate_when_target_has_blocked_tag()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);
		TestEntity target = new(_tagsManager, _cuesManager);

		AbilityData abilityData = CreateAbilityData(
			"Fireball",
			[new ScalableFloat(3f)],
			["simple.tag"],
			"TestAttributeSet.Attribute90",
			new ScalableFloat(-1),
			targetBlockedTags: new TagContainer(
				_tagsManager, TestUtils.StringToTag(_tagsManager, ["color.green"])));

		AbilityHandle? abilityHandle = SetupAbility(
			entity,
			abilityData,
			new ScalableInt(1),
			out _);

		abilityHandle!.TryActivate(out AbilityActivationFailures failureFlags, target).Should().BeFalse();
		failureFlags.Should().Be(AbilityActivationFailures.TargetTagRequirements);
		abilityHandle.IsActive.Should().BeFalse();
	}

	[Fact]
	[Trait("TargetTag requirements", null)]
	public void Ability_wont_activate_when_target_is_missing_but_has_required_tags()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);

		AbilityData abilityData = CreateAbilityData(
			"Fireball",
			[new ScalableFloat(3f)],
			["simple.tag"],
			"TestAttributeSet.Attribute90",
			new ScalableFloat(-1),
			targetRequiredTags: new TagContainer(
				_tagsManager, TestUtils.StringToTag(_tagsManager, ["tag"])));

		AbilityHandle? abilityHandle = SetupAbility(
			entity,
			abilityData,
			new ScalableInt(1),
			out _);

		abilityHandle!.TryActivate(out AbilityActivationFailures failureFlags).Should().BeFalse();
		failureFlags.Should().Be(AbilityActivationFailures.TargetTagRequirements);
		abilityHandle.IsActive.Should().BeFalse();
	}

	[Fact]
	[Trait("TargetTag requirements", null)]
	public void Ability_activates_when_target_is_missing_and_has_blocked_tags()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);

		AbilityData abilityData = CreateAbilityData(
			"Fireball",
			[new ScalableFloat(3f)],
			["simple.tag"],
			"TestAttributeSet.Attribute90",
			new ScalableFloat(-1),
			targetBlockedTags: new TagContainer(
				_tagsManager, TestUtils.StringToTag(_tagsManager, ["color.green"])));

		AbilityHandle? abilityHandle = SetupAbility(
			entity,
			abilityData,
			new ScalableInt(1),
			out _);

		abilityHandle!.TryActivate(out AbilityActivationFailures failureFlags).Should().BeTrue();
		failureFlags.Should().Be(AbilityActivationFailures.None);
		abilityHandle.IsActive.Should().BeTrue();
	}

	[Fact]
	[Trait("BlockAbilitiesWithTag", null)]
	public void Ability_activation_blocks_other_abilities_with_blocked_tags()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);

		AbilityData blockerAbilityData = CreateAbilityData(
			"Blocker ability",
			[new ScalableFloat(3f)],
			["simple.tag"],
			"TestAttributeSet.Attribute90",
			new ScalableFloat(-1),
			blockAbilitiesWithTag: new TagContainer(
				_tagsManager, TestUtils.StringToTag(_tagsManager, ["color.red"])));

		AbilityData unblockedAbilityData = CreateAbilityData(
			"Unblocked ability",
			[new ScalableFloat(3f)],
			["simple.tag"],
			"TestAttributeSet.Attribute90",
			new ScalableFloat(-1),
			abilityTags: new TagContainer(
				_tagsManager, TestUtils.StringToTag(_tagsManager, ["color.blue"])));

		AbilityData blockedAbilityData = CreateAbilityData(
			"Blocked ability",
			[new ScalableFloat(3f)],
			["simple.tag"],
			"TestAttributeSet.Attribute90",
			new ScalableFloat(-1),
			abilityTags: new TagContainer(
				_tagsManager, TestUtils.StringToTag(_tagsManager, ["color.red"])));

		AbilityHandle? blockerAbilityHandle = SetupAbility(
			entity,
			blockerAbilityData,
			new ScalableInt(1),
			out _);

		AbilityHandle? unblockedAbilityHandle = SetupAbility(
			entity,
			unblockedAbilityData,
			new ScalableInt(1),
			out _);

		AbilityHandle? blockedAbilityHandle = SetupAbility(
			entity,
			blockedAbilityData,
			new ScalableInt(1),
			out _);

		blockerAbilityHandle!.TryActivate(out AbilityActivationFailures failureFlags).Should().BeTrue();
		failureFlags.Should().Be(AbilityActivationFailures.None);
		blockerAbilityHandle.IsActive.Should().BeTrue();

		unblockedAbilityHandle!.TryActivate(out failureFlags).Should().BeTrue();
		failureFlags.Should().Be(AbilityActivationFailures.None);
		unblockedAbilityHandle.IsActive.Should().BeTrue();

		blockedAbilityHandle!.TryActivate(out failureFlags).Should().BeFalse();
		failureFlags.Should().Be(AbilityActivationFailures.BlockedByTags);
		blockedAbilityHandle.IsActive.Should().BeFalse();

		blockerAbilityHandle.Cancel();

		blockedAbilityHandle.TryActivate(out failureFlags).Should().BeTrue();
		failureFlags.Should().Be(AbilityActivationFailures.None);
		blockedAbilityHandle.IsActive.Should().BeTrue();
	}

	[Fact]
	[Trait("Instancing", null)]
	public void Ability_PerEntity_no_retrigger_activated_twice_does_not_start_second_instance()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);

		AbilityData abilityData = CreateAbilityData(
			"PerEntity_NoRetrigger",
			[new ScalableFloat(3f)],
			["simple.tag"],
			"TestAttributeSet.Attribute1",
			new ScalableFloat(-1),
			instancingPolicy: AbilityInstancingPolicy.PerEntity,
			retriggerInstancedAbility: false);

		AbilityHandle? handle = SetupAbility(entity, abilityData, new ScalableInt(1), out _);
		handle.Should().NotBeNull();

		handle.TryActivate(out AbilityActivationFailures failureFlags).Should().BeTrue();
		failureFlags.Should().Be(AbilityActivationFailures.None);
		handle.IsActive.Should().BeTrue();

		// No retrigger, single instance.
		handle.TryActivate(out failureFlags).Should().BeFalse();
		failureFlags.Should().Be(AbilityActivationFailures.PersistentInstanceActive);
		handle.IsActive.Should().BeTrue();

		handle.Cancel();
		handle.IsActive.Should().BeFalse();
	}

	[Fact]
	[Trait("Instancing", null)]
	public void Ability_PerEntity_retrigger_restarts_instance_and_fires_deactivated_once()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);

		AbilityData abilityData = CreateAbilityData(
			"PerEntity_Retrigger",
			[new ScalableFloat(3f)],
			["simple.tag"],
			"TestAttributeSet.Attribute2",
			new ScalableFloat(-1),
			instancingPolicy: AbilityInstancingPolicy.PerEntity,
			retriggerInstancedAbility: true);

		AbilityHandle? handle = SetupAbility(entity, abilityData, new ScalableInt(1), out _);
		handle.Should().NotBeNull();

		handle.TryActivate(out AbilityActivationFailures failureFlags).Should().BeTrue();
		failureFlags.Should().Be(AbilityActivationFailures.None);
		handle.IsActive.Should().BeTrue();

		// Retrigger replaces the running instance.
		handle.TryActivate(out AbilityActivationFailures failureFlags2).Should().BeTrue();
		failureFlags2.Should().Be(AbilityActivationFailures.None);
		handle.IsActive.Should().BeTrue();

		// One End should fully deactivate because retrigger replaced the instance instead of stacking.
		handle.Cancel();
		handle.IsActive.Should().BeFalse();
	}

	[Fact]
	[Trait("Instancing", null)]
	public void Ability_per_execution_multiple_activations_create_multiple_instances()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);

		AbilityData abilityData = CreateAbilityData(
			"PerExecution",
			[new ScalableFloat(3f)],
			["simple.tag"],
			"TestAttributeSet.Attribute3",
			new ScalableFloat(-1),
			instancingPolicy: AbilityInstancingPolicy.PerExecution);

		AbilityHandle? handle = SetupAbility(entity, abilityData, new ScalableInt(1), out _);
		handle.Should().NotBeNull();

		handle.TryActivate(out AbilityActivationFailures failureFlags).Should().BeTrue();
		failureFlags.Should().Be(AbilityActivationFailures.None);
		handle.IsActive.Should().BeTrue();

		handle.TryActivate(out failureFlags).Should().BeTrue();
		failureFlags.Should().Be(AbilityActivationFailures.None);
		handle.IsActive.Should().BeTrue();

		handle.TryActivate(out failureFlags).Should().BeTrue();
		failureFlags.Should().Be(AbilityActivationFailures.None);
		handle.IsActive.Should().BeTrue();

		// Cancel ends all instances.
		handle.Cancel();
		handle.IsActive.Should().BeFalse();
	}

	[Fact]
	[Trait("Instancing", null)]
	public void Ability_Cancel_ends_all_instances()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);

		AbilityData abilityData = CreateAbilityData(
			"EndsMostRecent",
			[new ScalableFloat(3f)],
			["simple.tag"],
			"TestAttributeSet.Attribute5",
			new ScalableFloat(-1),
			instancingPolicy: AbilityInstancingPolicy.PerExecution);

		AbilityHandle? handle = SetupAbility(entity, abilityData, new ScalableInt(1), out _);
		handle.Should().NotBeNull();

		handle.TryActivate(out AbilityActivationFailures failureFlags).Should().BeTrue();
		failureFlags.Should().Be(AbilityActivationFailures.None);
		handle.IsActive.Should().BeTrue();

		handle.TryActivate(out failureFlags).Should().BeTrue();
		failureFlags.Should().Be(AbilityActivationFailures.None);
		handle.IsActive.Should().BeTrue();

		// One Cancel should fully deactivate if multiple instances exist.
		handle.Cancel();
		handle.IsActive.Should().BeFalse();
	}

	[Fact]
	[Trait("Instancing", null)]
	public void Ability_CancelAbility_cancels_all_active_instances()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);

		AbilityData abilityData = CreateAbilityData(
			"CancelAllInstances",
			[new ScalableFloat(3f)],
			["simple.tag"],
			"TestAttributeSet.Attribute5",
			new ScalableFloat(-1),
			instancingPolicy: AbilityInstancingPolicy.PerExecution);

		AbilityHandle? handle = SetupAbility(entity, abilityData, new ScalableInt(1), out _);
		handle.Should().NotBeNull();

		handle.TryActivate(out AbilityActivationFailures failureFlags).Should().BeTrue();
		failureFlags.Should().Be(AbilityActivationFailures.None);
		handle.IsActive.Should().BeTrue();

		handle.TryActivate(out failureFlags).Should().BeTrue();
		failureFlags.Should().Be(AbilityActivationFailures.None);
		handle.IsActive.Should().BeTrue();

		handle.TryActivate(out failureFlags).Should().BeTrue();
		failureFlags.Should().Be(AbilityActivationFailures.None);
		handle.IsActive.Should().BeTrue();

		handle.Cancel();

		handle.IsActive.Should().BeFalse();
	}

	[Fact]
	[Trait("CancelAbilitiesWithTag", null)]
	public void CancelAbilitiesWithTag_cancels_all_matching_active_abilities_on_activation()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);

		var cancelTags = new TagContainer(_tagsManager, TestUtils.StringToTag(_tagsManager, ["color.red"]));

		AbilityData canceller = CreateAbilityData(
			"Canceller",
			[new ScalableFloat(3f)],
			["simple.tag"],
			"TestAttributeSet.Attribute3",
			new ScalableFloat(-1),
			cancelAbilitiesWithTag: cancelTags);

		AbilityData victim = CreateAbilityData(
			"Victim",
			[new ScalableFloat(3f)],
			["simple.tag"],
			"TestAttributeSet.Attribute5",
			new ScalableFloat(-1),
			abilityTags: new TagContainer(_tagsManager, TestUtils.StringToTag(_tagsManager, ["color.red"])));

		AbilityHandle? cancellerHandle = SetupAbility(entity, canceller, new ScalableInt(1), out _);
		AbilityHandle? victimHandle = SetupAbility(entity, victim, new ScalableInt(1), out _);

		victimHandle!.TryActivate(out AbilityActivationFailures failureFlags).Should().BeTrue();
		failureFlags.Should().Be(AbilityActivationFailures.None);
		victimHandle.IsActive.Should().BeTrue();

		cancellerHandle!.TryActivate(out failureFlags).Should().BeTrue();
		failureFlags.Should().Be(AbilityActivationFailures.None);
		cancellerHandle.IsActive.Should().BeTrue();

		victimHandle.IsActive.Should().BeFalse();
	}

	[Fact]
	[Trait("CancelAbilitiesWithTag", null)]
	public void CancelAbilitiesWithTag_does_not_cancel_unrelated_abilities()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);

		var cancelTags = new TagContainer(_tagsManager, TestUtils.StringToTag(_tagsManager, ["color.red"]));

		AbilityData canceller = CreateAbilityData(
			"Canceller2",
			[new ScalableFloat(3f)],
			["simple.tag"],
			"TestAttributeSet.Attribute3",
			new ScalableFloat(-1),
			cancelAbilitiesWithTag: cancelTags);

		AbilityData unrelated = CreateAbilityData(
			"Unrelated",
			[new ScalableFloat(3f)],
			["simple.tag"],
			"TestAttributeSet.Attribute5",
			new ScalableFloat(-1),
			abilityTags: new TagContainer(_tagsManager, TestUtils.StringToTag(_tagsManager, ["color.blue"])));

		AbilityHandle? cancellerHandle = SetupAbility(entity, canceller, new ScalableInt(1), out _);
		AbilityHandle? unrelatedHandle = SetupAbility(entity, unrelated, new ScalableInt(1), out _);

		unrelatedHandle!.TryActivate(out AbilityActivationFailures failureFlags).Should().BeTrue();
		failureFlags.Should().Be(AbilityActivationFailures.None);
		unrelatedHandle.IsActive.Should().BeTrue();

		cancellerHandle!.TryActivate(out failureFlags).Should().BeTrue();
		failureFlags.Should().Be(AbilityActivationFailures.None);
		cancellerHandle.IsActive.Should().BeTrue();

		unrelatedHandle.IsActive.Should().BeTrue();
	}

	[Fact]
	[Trait("CancelAbilities", null)]
	public void CancelAbilities_filters_by_with_and_without_tags()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);

		AbilityHandle redHandle = ActivateTaggedAbility(entity, "RedTarget", ["color.red"]);
		AbilityHandle redAndBlueHandle = ActivateTaggedAbility(entity, "RedAndBlueTarget", ["color.red", "color.blue"]);
		AbilityHandle greenHandle = ActivateTaggedAbility(entity, "GreenTarget", ["color.green"]);

		entity.Abilities.CancelAbilities(TagsOf("color.red"), TagsOf("color.blue"));

		redHandle.IsActive.Should().BeFalse();
		redAndBlueHandle.IsActive.Should().BeTrue();
		greenHandle.IsActive.Should().BeTrue();
	}

	[Fact]
	[Trait("CancelAbilities", null)]
	public void CancelAbilities_goes_on_past_a_listener_that_throws()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);
		AbilityHandle first = ActivateTaggedAbility(entity, "FirstRed", ["color.red"]);
		AbilityHandle second = ActivateTaggedAbility(entity, "SecondRed", ["color.red"]);
		entity.Abilities.OnAbilityEnded += x => throw new InvalidOperationException(
			x.Ability == first ? "the first ends" : "the second ends");

		entity.Abilities.Invoking(x => x.CancelAbilities(TagsOf("color.red"), null))
			.Should().Throw<InvalidOperationException>().WithMessage("the first ends");

		first.IsActive.Should().BeFalse();
		second.IsActive.Should().BeFalse();
	}

	[Fact]
	[Trait("Grant ability", null)]
	public void Ability_granted_to_run_once_is_taken_back_despite_a_throw()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);
		int runs = 0;
		var data = new AbilityData("Once", behaviorFactory: () => new CountingAbilityBehavior(() => runs++));
		entity.Abilities.OnAbilityGranted += _ => throw new InvalidOperationException("granted");
		entity.Abilities.OnAbilityEnded += _ => throw new InvalidOperationException("ended");

		entity.Abilities.Invoking(x => x.TryGrantAbilityAndActivateOnce(data, 1, LevelComparison.None, out _, out _))
			.Should().Throw<InvalidOperationException>().WithMessage("granted");

		runs.Should().Be(1);
		entity.Abilities.GrantedAbilities.Should().BeEmpty();
	}

	[Fact]
	[Trait("Grant ability", null)]
	public void Ability_a_listener_took_back_is_not_announced_to_the_next()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);
		int heard = 0;
		entity.Abilities.OnAbilityGranted += _ => entity.Abilities.ClearAllAbilities();
		entity.Abilities.OnAbilityGranted += _ => heard++;

		entity.Abilities.GrantAbilityPermanently(new AbilityData("Gone"), 1, LevelComparison.None, null);

		entity.Abilities.GrantedAbilities.Should().BeEmpty();
		heard.Should().Be(0);
	}

	[Fact]
	[Trait("Commit", null)]
	public void Committing_starts_the_cooldown_though_the_cost_s_handler_throws()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);
		AbilityHandle handle = entity.Abilities.GrantAbilityPermanently(
			CreateLevelingAbility(), 1, LevelComparison.None, null);
		handle.TryActivate(out _).Should().BeTrue();
		entity.PlayerAttributeSet.Attribute90.OnValueChanged += (_, _) =>
			throw new InvalidOperationException("cost");

		handle.Invoking(x => x.TryCommitAbility()).Should().Throw<InvalidOperationException>().WithMessage("cost");

		entity.Tags.AllTags.HasTag(Tag.RequestTag(_tagsManager, "simple.tag")).Should().BeTrue();
	}

	[Fact]
	[Trait("Trigger", null)]
	public void Ability_answers_a_tag_that_came_as_it_ended_though_a_listener_throws()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);
		TagContainer red = TagsOf("color.red");
		AbilityHandle handle = entity.Abilities.GrantAbilityPermanently(
			new AbilityData(
				"Answer",
				abilityTriggerData: AbilityTriggerData.ForTagPresent(Tag.RequestTag(_tagsManager, "color.red")),
				behaviorFactory: () => new CountingAbilityBehavior(() => { }, endsAtOnce: false)),
			1,
			LevelComparison.None,
			null);
		ActiveEffectHandle? tag = CreateAndApplyTagEffect(entity, red);
		handle.IsActive.Should().BeTrue();
		bool throws = true;
		entity.Abilities.OnAbilityEnded += _ =>
		{
			if (throws)
			{
				throws = false;
				CreateAndApplyTagEffect(entity, red);
				throw new InvalidOperationException("ended");
			}
		};

		entity.EffectsManager.Invoking(x => x.RemoveEffect(tag!))
			.Should().Throw<InvalidOperationException>().WithMessage("ended");

		handle.IsActive.Should().BeTrue();
	}

	[Fact]
	[Trait("Tag present trigger", null)]
	public void Ability_whose_start_throws_for_its_tag_is_not_started_again_at_once()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);
		AbilityHandle rival = ActivateTaggedAbility(entity, "Rival", ["color.blue"]);
		AbilityHandle handle = entity.Abilities.GrantAbilityPermanently(
			new AbilityData(
				"Answer",
				abilityTriggerData: AbilityTriggerData.ForTagPresent(Tag.RequestTag(_tagsManager, "color.red")),
				cancelAbilitiesWithTag: TagsOf("color.blue"),
				behaviorFactory: () => new CountingAbilityBehavior(() => { }, endsAtOnce: false)),
			1,
			LevelComparison.None,
			null);
		int ended = 0;
		entity.Abilities.OnAbilityEnded += _ =>
		{
			if (++ended < 50)
			{
				rival.TryActivate(out AbilityActivationFailures _);
				throw new InvalidOperationException("the rival is back");
			}
		};

		entity.Invoking(x => CreateAndApplyTagEffect(x, TagsOf("color.red")))
			.Should().Throw<InvalidOperationException>().WithMessage("the rival is back");

		ended.Should().Be(1);
		handle.IsActive.Should().BeFalse();
	}

	[Theory]
	[Trait("Activate by tag", null)]
	[InlineData(false)]
	[InlineData(true)]
	public void Activating_abilities_by_tag_goes_on_past_a_listener_that_throws(bool withData)
	{
		TestEntity entity = new(_tagsManager, _cuesManager);
		AbilityHandle first = ActivateTaggedAbility(entity, "FirstRed", ["color.red"]);
		AbilityHandle second = ActivateTaggedAbility(entity, "SecondRed", ["color.red"]);
		entity.Abilities.CancelAbilities(null, null);
		entity.Abilities.OnAbilityActivated += x =>
		{
			if (x == first)
			{
				throw new InvalidOperationException("the first starts");
			}
		};

		entity.Abilities.Invoking(x => withData
				? x.TryActivateAbilitiesByTag(TagsOf("color.red"), null, 1, out _)
				: x.TryActivateAbilitiesByTag(TagsOf("color.red"), null, out _))
			.Should().Throw<InvalidOperationException>().WithMessage("the first starts");

		first.IsActive.Should().BeFalse();
		second.IsActive.Should().BeTrue();
	}

	[Fact]
	[Trait("CancelAbilities", null)]
	public void CancelAbilities_without_tags_only_spares_the_abilities_carrying_them()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);

		AbilityHandle redHandle = ActivateTaggedAbility(entity, "RedOnly", ["color.red"]);
		AbilityHandle blueHandle = ActivateTaggedAbility(entity, "BlueOnly", ["color.blue"]);
		AbilityHandle untaggedHandle = ActivateTaggedAbility(entity, "Untagged", []);

		entity.Abilities.CancelAbilities(null, TagsOf("color.blue"));

		redHandle.IsActive.Should().BeFalse();
		blueHandle.IsActive.Should().BeTrue();

		// An ability with no tags carries none of the blocking tags, so it is not spared.
		untaggedHandle.IsActive.Should().BeFalse();
	}

	[Fact]
	[Trait("CancelAbilities", null)]
	public void CancelAbilities_with_no_filters_cancels_everything()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);

		AbilityHandle redHandle = ActivateTaggedAbility(entity, "RedEverything", ["color.red"]);
		AbilityHandle untaggedHandle = ActivateTaggedAbility(entity, "UntaggedEverything", []);

		entity.Abilities.CancelAbilities(null, null);

		redHandle.IsActive.Should().BeFalse();
		untaggedHandle.IsActive.Should().BeFalse();
	}

	[Fact]
	[Trait("CancelAbilities", null)]
	public void CancelAbilities_treats_an_empty_container_as_no_filter()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);

		AbilityHandle redHandle = ActivateTaggedAbility(entity, "RedEmptyFilter", ["color.red"]);

		entity.Abilities.CancelAbilities(new TagContainer(_tagsManager), new TagContainer(_tagsManager));

		redHandle.IsActive.Should().BeFalse();
	}

	// An ability configured with an empty CancelAbilitiesWithTag container conflicts with nothing. It must not reach
	// CancelAbilities, where an empty filter would instead match every active ability.
	[Fact]
	[Trait("CancelAbilities", null)]
	public void Activating_an_ability_with_an_empty_cancel_container_cancels_nothing()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);

		AbilityHandle redHandle = ActivateTaggedAbility(entity, "RedBystander", ["color.red"]);
		AbilityHandle untaggedHandle = ActivateTaggedAbility(entity, "UntaggedBystander", []);

		AbilityData canceller = CreateAbilityData(
			"EmptyCanceller",
			[],
			[],
			"TestAttributeSet.Attribute5",
			new ScalableFloat(-1),
			cancelAbilitiesWithTag: new TagContainer(_tagsManager));

		AbilityHandle? cancellerHandle = SetupAbility(entity, canceller, new ScalableInt(1), out _);
		cancellerHandle!.TryActivate(out AbilityActivationFailures failureFlags).Should().BeTrue();
		failureFlags.Should().Be(AbilityActivationFailures.None);

		redHandle.IsActive.Should().BeTrue();
		untaggedHandle.IsActive.Should().BeTrue();
	}

	[Fact]
	[Trait("CancelAbilitiesWithTag", null)]
	public void CancelAbilitiesWithTag_cancels_all_instances_of_matching_abilities()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);

		var cancelTags = new TagContainer(_tagsManager, TestUtils.StringToTag(_tagsManager, ["color.red"]));

		AbilityData canceller = CreateAbilityData(
			"Canceller3",
			[new ScalableFloat(3f)],
			["simple.tag"],
			"TestAttributeSet.Attribute1",
			new ScalableFloat(-1),
			cancelAbilitiesWithTag: cancelTags);

		AbilityData victim = CreateAbilityData(
			"VictimMulti",
			[new ScalableFloat(3f)],
			["simple.tag"],
			"TestAttributeSet.Attribute2",
			new ScalableFloat(-1),
			abilityTags: new TagContainer(_tagsManager, TestUtils.StringToTag(_tagsManager, ["color.red"])),
			instancingPolicy: AbilityInstancingPolicy.PerExecution);

		AbilityHandle? cancellerHandle = SetupAbility(entity, canceller, new ScalableInt(1), out _);
		AbilityHandle? victimHandle = SetupAbility(entity, victim, new ScalableInt(1), out _);

		victimHandle!.TryActivate(out AbilityActivationFailures failureFlagsA).Should().BeTrue();
		failureFlagsA.Should().Be(AbilityActivationFailures.None);
		victimHandle.IsActive.Should().BeTrue();

		cancellerHandle!.TryActivate(out AbilityActivationFailures failureFlagsB).Should().BeTrue();
		failureFlagsB.Should().Be(AbilityActivationFailures.None);
		cancellerHandle.IsActive.Should().BeTrue();

		victimHandle.IsActive.Should().BeFalse();
	}

	[Fact]
	[Trait("CancelAbilitiesWithTag", null)]
	public void CancelAbilitiesWithTag_does_not_cancel_self_on_activation()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);

		var redTags = new TagContainer(_tagsManager, TestUtils.StringToTag(_tagsManager, ["color.red"]));

		AbilityData selfCanceller = CreateAbilityData(
			"SelfCanceller",
			[new ScalableFloat(3f)],
			["simple.tag"],
			"TestAttributeSet.Attribute1",
			new ScalableFloat(-1),
			abilityTags: redTags,
			cancelAbilitiesWithTag: redTags);

		AbilityHandle? handle = SetupAbility(entity, selfCanceller, new ScalableInt(1), out _);

		handle!.TryActivate(out AbilityActivationFailures failureFlags).Should().BeTrue();
		failureFlags.Should().Be(AbilityActivationFailures.None);
		handle.IsActive.Should().BeTrue();
	}

	[Fact]
	[Trait("BlockAbilitiesWithTag", null)]
	public void Blocked_ability_tags_are_removed_after_all_instance_ends()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);

		var redTags = new TagContainer(_tagsManager, TestUtils.StringToTag(_tagsManager, ["color.red"]));

		AbilityData blocker = CreateAbilityData(
			"BlockerMulti",
			[new ScalableFloat(3f)],
			["simple.tag"],
			"TestAttributeSet.Attribute1",
			new ScalableFloat(-1),
			instancingPolicy: AbilityInstancingPolicy.PerExecution,
			blockAbilitiesWithTag: redTags);

		AbilityData blocked = CreateAbilityData(
			"BlockedRed",
			[new ScalableFloat(3f)],
			["simple.tag"],
			"TestAttributeSet.Attribute5",
			new ScalableFloat(-1),
			abilityTags: redTags);

		AbilityHandle? blockerHandle = SetupAbility(entity, blocker, new ScalableInt(1), out _);
		AbilityHandle? blockedHandle = SetupAbility(entity, blocked, new ScalableInt(1), out _);

		blockerHandle!.TryActivate(out AbilityActivationFailures failureFlags).Should().BeTrue();
		failureFlags.Should().Be(AbilityActivationFailures.None);
		blockerHandle.IsActive.Should().BeTrue();

		blockerHandle.TryActivate(out failureFlags).Should().BeTrue();
		failureFlags.Should().Be(AbilityActivationFailures.None);
		blockerHandle.IsActive.Should().BeTrue();

		// While any blocker instance active, blocked ability cannot activate.
		blockedHandle!.TryActivate(out failureFlags).Should().BeFalse();
		failureFlags.Should().Be(AbilityActivationFailures.BlockedByTags);
		blockedHandle.IsActive.Should().BeFalse();

		// End all blocker instances.
		blockerHandle.Cancel();
		blockedHandle.TryActivate(out failureFlags).Should().BeTrue();
		failureFlags.Should().Be(AbilityActivationFailures.None);
		blockedHandle.IsActive.Should().BeTrue();
	}

	[Fact]
	[Trait("ActivationOwnedTags", null)]
	public void Activation_owned_tags_are_applied_on_activation_and_removed_on_Cancel()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);

		var ownedTags = new TagContainer(_tagsManager, TestUtils.StringToTag(_tagsManager, ["tag"]));

		AbilityData abilityWithOwned = CreateAbilityData(
			"OwnedTagsAbility",
			[new ScalableFloat(3f)],
			["simple.tag"],
			"TestAttributeSet.Attribute5",
			new ScalableFloat(-1),
			activationOwnedTags: ownedTags);

		AbilityHandle? handle = SetupAbility(entity, abilityWithOwned, new ScalableInt(1), out _);

		handle!.TryActivate(out AbilityActivationFailures failureFlags).Should().BeTrue();
		failureFlags.Should().Be(AbilityActivationFailures.None);
		entity.Tags.AllTags.HasAll(ownedTags).Should().BeTrue();
		handle.IsActive.Should().BeTrue();

		handle.Cancel();
		entity.Tags.AllTags.HasAny(ownedTags).Should().BeFalse();
	}

	[Fact]
	[Trait("ActivationOwnedTags", null)]
	public void Activation_owned_tags_are_applied_on_activation_and_removed_when_all_instances_ends()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);

		var ownedTags = new TagContainer(_tagsManager, TestUtils.StringToTag(_tagsManager, ["tag"]));

		AbilityData abilityWithOwned = CreateAbilityData(
			"OwnedTagsAbility",
			[new ScalableFloat(3f)],
			["simple.tag"],
			"TestAttributeSet.Attribute5",
			new ScalableFloat(-1),
			instancingPolicy: AbilityInstancingPolicy.PerExecution,
			activationOwnedTags: ownedTags);

		AbilityHandle? handle = SetupAbility(entity, abilityWithOwned, new ScalableInt(1), out _);

		handle!.TryActivate(out AbilityActivationFailures failureFlags).Should().BeTrue();
		failureFlags.Should().Be(AbilityActivationFailures.None);
		handle.IsActive.Should().BeTrue();

		handle.TryActivate(out failureFlags).Should().BeTrue();
		failureFlags.Should().Be(AbilityActivationFailures.None);
		handle.IsActive.Should().BeTrue();

		handle.TryActivate(out failureFlags).Should().BeTrue();
		failureFlags.Should().Be(AbilityActivationFailures.None);
		handle.IsActive.Should().BeTrue();

		entity.Tags.AllTags.HasAll(ownedTags).Should().BeTrue();

		handle.Cancel();
		entity.Tags.AllTags.HasAny(ownedTags).Should().BeFalse();
	}

	[Fact]
	[Trait("ActivationOwnedTags", null)]
	public void Activation_owned_tags_enable_other_ability_only_while_active()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);

		var buffTag = new TagContainer(_tagsManager, TestUtils.StringToTag(_tagsManager, ["tag"]));

		AbilityData giver = CreateAbilityData(
			"Giver",
			[new ScalableFloat(3f)],
			["simple.tag"],
			"TestAttributeSet.Attribute1",
			new ScalableFloat(-1),
			activationOwnedTags: buffTag);

		AbilityData requiresBuff = CreateAbilityData(
			"NeedsBuff",
			[new ScalableFloat(3f)],
			["simple.tag"],
			"TestAttributeSet.Attribute5",
			new ScalableFloat(-1),
			activationRequiredTags: buffTag);

		AbilityHandle? giverHandle = SetupAbility(entity, giver, new ScalableInt(1), out _);
		AbilityHandle? needsHandle = SetupAbility(entity, requiresBuff, new ScalableInt(1), out _);

		// Cannot activate without buff.
		needsHandle!.TryActivate(out AbilityActivationFailures failureFlags).Should().BeFalse();
		failureFlags.Should().Be(AbilityActivationFailures.OwnerTagRequirements);
		needsHandle.IsActive.Should().BeFalse();

		// Gain buff, then can activate.
		giverHandle!.TryActivate(out failureFlags).Should().BeTrue();
		failureFlags.Should().Be(AbilityActivationFailures.None);
		needsHandle.TryActivate(out failureFlags).Should().BeTrue();
		failureFlags.Should().Be(AbilityActivationFailures.None);

		// Lose buff, then cannot activate again.
		giverHandle.Cancel();
		needsHandle.Cancel();
		needsHandle.TryActivate(out failureFlags).Should().BeFalse();
		failureFlags.Should().Be(AbilityActivationFailures.OwnerTagRequirements);
	}

	[Fact]
	[Trait("Bookkeeping", null)]
	public void Granted_ability_is_removed_when_all_instances_end()
	{
		// Proxy via RemoveOnEnd semantics: ability is only removed after each instance ends once.
		TestEntity entity = new(_tagsManager, _cuesManager);

		AbilityData abilityData = CreateAbilityData(
			"RemoveOnEndProxy",
			[new ScalableFloat(3f)],
			["simple.tag"],
			"TestAttributeSet.Attribute1",
			new ScalableFloat(-1),
			instancingPolicy: AbilityInstancingPolicy.PerExecution);

		AbilityHandle? handle = SetupAbility(
			entity,
			abilityData,
			new ScalableInt(1),
			out ActiveEffectHandle? grantHandle,
			AbilityDeactivationPolicy.RemoveOnEnd,
			AbilityDeactivationPolicy.RemoveOnEnd);

		handle.Should().NotBeNull();
		grantHandle.Should().NotBeNull();

		// Activate twice to simulate two instances.
		handle.TryActivate(out AbilityActivationFailures failureFlags).Should().BeTrue();
		failureFlags.Should().Be(AbilityActivationFailures.None);
		handle.TryActivate(out failureFlags).Should().BeTrue();
		failureFlags.Should().Be(AbilityActivationFailures.None);

		// Remove grant; ability should not be removed until all instances end.
		entity.EffectsManager.RemoveEffect(grantHandle);

		// Still present because policy is RemoveOnEnd and still active.
		entity.Abilities.GrantedAbilities.Should().Contain(handle);

		// End all instances, remove grant.
		handle.Cancel();
		entity.Abilities.GrantedAbilities.Should().NotContain(handle);
	}

	[Fact]
	[Trait("Instancing", null)]
	public void Persistent_instance_reference_is_cleared_on_Cancel()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);

		AbilityData abilityData = CreateAbilityData(
			"PersistentCleared",
			[new ScalableFloat(3f)],
			["simple.tag"],
			"TestAttributeSet.Attribute3",
			new ScalableFloat(-1),
			instancingPolicy: AbilityInstancingPolicy.PerEntity);

		AbilityHandle? handle = SetupAbility(entity, abilityData, new ScalableInt(1), out _);
		handle.Should().NotBeNull();

		handle.TryActivate(out AbilityActivationFailures failureFlags).Should().BeTrue();
		failureFlags.Should().Be(AbilityActivationFailures.None);
		handle.Cancel();
		handle.IsActive.Should().BeFalse();

		// Should be able to activate again, implying the persistent instance was cleared.
		handle.TryActivate(out failureFlags).Should().BeTrue();
		failureFlags.Should().Be(AbilityActivationFailures.None);
	}

	[Fact]
	[Trait("CancelAbilitiesWithTag", null)]
	public void CancelAbilitiesWithTag_with_no_active_abilities_does_nothing()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);

		var cancelTags = new TagContainer(_tagsManager, TestUtils.StringToTag(_tagsManager, ["color.red"]));

		AbilityData canceller = CreateAbilityData(
			"Canceller",
			[new ScalableFloat(3f)],
			["simple.tag"],
			"TestAttributeSet.Attribute2",
			new ScalableFloat(-1),
			cancelAbilitiesWithTag: cancelTags);

		AbilityData victim = CreateAbilityData(
			"Victim",
			[new ScalableFloat(3f)],
			["simple.tag"],
			"TestAttributeSet.Attribute3",
			new ScalableFloat(-1),
			abilityTags: new TagContainer(_tagsManager, TestUtils.StringToTag(_tagsManager, ["color.red"])));

		AbilityHandle? cancellerHandle = SetupAbility(entity, canceller, new ScalableInt(1), out _);
		AbilityHandle? victimHandle = SetupAbility(entity, victim, new ScalableInt(1), out _);

		// Victim is granted but inactive.
		victimHandle!.IsActive.Should().BeFalse();

		// Activating canceller should not affect inactive victim.
		cancellerHandle!.TryActivate(out AbilityActivationFailures failureFlags).Should().BeTrue();
		failureFlags.Should().Be(AbilityActivationFailures.None);
		victimHandle.IsActive.Should().BeFalse();
		entity.Abilities.GrantedAbilities.Should().Contain(victimHandle);
	}

	[Fact]
	[Trait("CancelAbilitiesWithTag", null)]
	public void CancelAbilitiesWithTag_executes_before_applying_blocking_or_activation_tags()
	{
		// Approximated: ensure canceller activates and cancels victim reliably.
		TestEntity entity = new(_tagsManager, _cuesManager);

		var redTags = new TagContainer(_tagsManager, TestUtils.StringToTag(_tagsManager, ["color.red"]));
		var blockBlue = new TagContainer(_tagsManager, TestUtils.StringToTag(_tagsManager, ["color.blue"]));

		AbilityData canceller = CreateAbilityData(
			"CancellerOrder",
			[new ScalableFloat(3f)],
			["simple.tag"],
			"TestAttributeSet.Attribute1",
			new ScalableFloat(-1),
			cancelAbilitiesWithTag: redTags,
			blockAbilitiesWithTag: blockBlue,
			activationOwnedTags: new TagContainer(_tagsManager, TestUtils.StringToTag(_tagsManager, ["tag"])));

		AbilityData victim = CreateAbilityData(
			"VictimOrder",
			[new ScalableFloat(3f)],
			["simple.tag"],
			"TestAttributeSet.Attribute2",
			new ScalableFloat(-1),
			abilityTags: redTags);

		AbilityHandle? cancellerHandle = SetupAbility(entity, canceller, new ScalableInt(1), out _);
		AbilityHandle? victimHandle = SetupAbility(entity, victim, new ScalableInt(1), out _);

		victimHandle!.TryActivate(out AbilityActivationFailures failureFlags).Should().BeTrue();
		failureFlags.Should().Be(AbilityActivationFailures.None);
		cancellerHandle!.TryActivate(out failureFlags).Should().BeTrue();
		failureFlags.Should().Be(AbilityActivationFailures.None);

		// Victim must be canceled; canceller remains active.
		victimHandle.IsActive.Should().BeFalse();
		cancellerHandle.IsActive.Should().BeTrue();
	}

	[Theory]
	[InlineData(ModifierOperation.FlatBonus, -1f, -1, 89)]
	[InlineData(ModifierOperation.FlatBonus, 1f, 1, 91)]
	[InlineData(ModifierOperation.PercentBonus, -0.1f, -9, 81)]
	[InlineData(ModifierOperation.PercentBonus, 0.1f, 9, 99)]
	[InlineData(ModifierOperation.Override, 1f, -89, 1)]
	[InlineData(ModifierOperation.Override, 98f, 8, 98)]
	[Trait("Ability cost", null)]
	public void Cost_effect_reports_configured_cost_and_applies_on_commit(
		ModifierOperation operation, float magnitude, int expectedCost, int finalValue)
	{
		TestEntity entity = new(_tagsManager, _cuesManager);

		var costEffectData = new EffectData(
			"Fireball Cost",
			new DurationData(DurationType.Instant),
			[
				new Modifier(
					"TestAttributeSet.Attribute90",
					operation,
					new ModifierMagnitude(MagnitudeCalculationType.ScalableFloat, new ScalableFloat(magnitude))),
			]);

		AbilityData abilityData = new("Fireball", costEffectData);

		AbilityHandle? abilityHandle = SetupAbility(
			entity,
			abilityData,
			new ScalableInt(1),
			out _);

		abilityHandle.Should().NotBeNull();
		entity.Abilities.GrantedAbilities.Should().ContainSingle();

		CostData[]? costData = abilityHandle.GetCostData();
		costData.Should().ContainSingle();
		costData[0].Attribute.Should().Be("TestAttributeSet.Attribute90");
		costData[0].Cost.Should().Be(expectedCost);

		abilityHandle.GetCostForAttribute("TestAttributeSet.Attribute90").Should().Be(expectedCost);

		abilityHandle.TryCommitCost().Should().BeTrue();
		entity.Attributes["TestAttributeSet.Attribute90"].CurrentValue.Should().Be(finalValue);
	}

	[Theory]

	// Attribute90 starts at 90 within bounds [0, 99]. Only a flat modifier's magnitude is the change it makes to the
	// attribute; for the other operations the magnitude describes the result, so the affordability check has to derive
	// the change before comparing it against the remaining headroom.
	[InlineData(ModifierOperation.Override, 98f, true, 98)]
	[InlineData(ModifierOperation.Override, -5f, false, 90)]
	[InlineData(ModifierOperation.PercentBonus, 0.2f, false, 90)]
	[InlineData(ModifierOperation.PercentBonus, -0.1f, true, 81)]
	[Trait("Ability cost", null)]
	public void Cost_affordability_accounts_for_the_modifier_operation(
		ModifierOperation operation, float magnitude, bool affordable, int finalValue)
	{
		TestEntity entity = new(_tagsManager, _cuesManager);

		var costEffectData = new EffectData(
			"Fireball Cost",
			new DurationData(DurationType.Instant),
			[
				new Modifier(
					"TestAttributeSet.Attribute90",
					operation,
					new ModifierMagnitude(MagnitudeCalculationType.ScalableFloat, new ScalableFloat(magnitude))),
			]);

		AbilityData abilityData = new("Fireball", costEffectData);

		AbilityHandle? abilityHandle = SetupAbility(
			entity,
			abilityData,
			new ScalableInt(1),
			out _);

		// Activation and commit share the affordability check, so both have to agree with the operation's real change.
		abilityHandle!.TryActivate(out AbilityActivationFailures failureFlags).Should().Be(affordable);
		failureFlags.Should().Be(
			affordable ? AbilityActivationFailures.None : AbilityActivationFailures.InsufficientResources);

		abilityHandle.TryCommitCost().Should().Be(affordable);
		entity.Attributes["TestAttributeSet.Attribute90"].CurrentValue.Should().Be(finalValue);
	}

	[Fact]
	[Trait("Ability cost", null)]
	public void Cost_affordability_is_measured_against_the_value_a_commit_would_spend_from()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);

		// Attribute100 starts at 100 within bounds [0, 1000]. A buff raises the current value without moving the base
		// value, and an instant cost spends from the base value.
		var buffEffectData = new EffectData(
			"Mana Buff",
			new DurationData(DurationType.Infinite),
			[
				new Modifier(
					"TestAttributeSet.Attribute100",
					ModifierOperation.FlatBonus,
					new ModifierMagnitude(MagnitudeCalculationType.ScalableFloat, new ScalableFloat(200))),
			]);

		entity.EffectsManager.ApplyEffect(new Effect(buffEffectData, new EffectOwnership(entity, entity)));

		entity.Attributes["TestAttributeSet.Attribute100"].BaseValue.Should().Be(100);
		entity.Attributes["TestAttributeSet.Attribute100"].CurrentValue.Should().Be(300);

		var costEffectData = new EffectData(
			"Fireball Cost",
			new DurationData(DurationType.Instant),
			[
				new Modifier(
					"TestAttributeSet.Attribute100",
					ModifierOperation.FlatBonus,
					new ModifierMagnitude(MagnitudeCalculationType.ScalableFloat, new ScalableFloat(-150))),
			]);

		AbilityData abilityData = new("Fireball", costEffectData);

		AbilityHandle? abilityHandle = SetupAbility(
			entity,
			abilityData,
			new ScalableInt(1),
			out _);

		// The quoted cost stays the nominal ask even though the owner cannot cover it.
		abilityHandle!.GetCostForAttribute("TestAttributeSet.Attribute100").Should().Be(-150);

		// 150 fits under the current value of 300 but not under the 100 a commit would actually spend from, and a
		// commit that went ahead would clamp at 0 and quietly charge 100 instead of 150.
		abilityHandle.TryActivate(out AbilityActivationFailures failureFlags).Should().BeFalse();
		failureFlags.Should().Be(AbilityActivationFailures.InsufficientResources);

		abilityHandle.TryCommitCost().Should().BeFalse();
		entity.Attributes["TestAttributeSet.Attribute100"].BaseValue.Should().Be(100);
		entity.Attributes["TestAttributeSet.Attribute100"].CurrentValue.Should().Be(300);
	}

	[Fact]
	[Trait("Ability cost", null)]
	public void Commit_fails_when_an_application_blocker_turns_the_cost_effect_away()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);

		var costEffectData = new EffectData(
			"Fireball Cost",
			new DurationData(DurationType.Instant),
			[
				new Modifier(
					"TestAttributeSet.Attribute90",
					ModifierOperation.FlatBonus,
					new ModifierMagnitude(MagnitudeCalculationType.ScalableFloat, new ScalableFloat(-10))),
			]);

		AbilityData abilityData = new("Fireball", costEffectData);

		AbilityHandle? abilityHandle = SetupAbility(
			entity,
			abilityData,
			new ScalableInt(1),
			out _);

		// An immunity registers itself as an application blocker, so the cost effect never reaches the attributes.
		var immunityEffectData = new EffectData(
			"Cost Immunity",
			new DurationData(DurationType.Infinite),
			effectComponents: [new ImmunityEffectComponent([new EffectQuery(costEffectData)])]);

		entity.EffectsManager.ApplyEffect(new Effect(immunityEffectData, new EffectOwnership(entity, entity)));

		// The cost is perfectly affordable; it just cannot land. Reporting success here would hand out a free cast.
		abilityHandle!.TryCommitCost().Should().BeFalse();
		entity.Attributes["TestAttributeSet.Attribute90"].CurrentValue.Should().Be(90);

		abilityHandle.TryCommitAbility().Should().BeFalse();
		entity.Attributes["TestAttributeSet.Attribute90"].CurrentValue.Should().Be(90);
	}

	[Fact]
	[Trait("Ability cost", null)]
	public void Cost_is_unaffordable_when_the_owner_has_no_attribute_to_charge_it_against()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);

		var costEffectData = new EffectData(
			"Fireball Cost",
			new DurationData(DurationType.Instant),
			[
				new Modifier(
					"MissingAttributeSet.Mana",
					ModifierOperation.FlatBonus,
					new ModifierMagnitude(MagnitudeCalculationType.ScalableFloat, new ScalableFloat(-10))),
			]);

		AbilityData abilityData = new("Fireball", costEffectData);

		AbilityHandle? abilityHandle = SetupAbility(
			entity,
			abilityData,
			new ScalableInt(1),
			out _);

		// Applying the effect would skip the modifier, so without this gate the ability would be cast for free.
		abilityHandle!.TryActivate(out AbilityActivationFailures failureFlags).Should().BeFalse();
		failureFlags.Should().Be(AbilityActivationFailures.InsufficientResources);

		abilityHandle.TryCommitCost().Should().BeFalse();

		// There is no attribute to quote a cost against, so the cost data stays empty while the ability stays blocked.
		abilityHandle.GetCostData().Should().BeEmpty();
		abilityHandle.GetCostForAttribute("MissingAttributeSet.Mana").Should().Be(0);
	}

	[Fact]
	[Trait("Ability cost", null)]
	public void Cost_affordability_compounds_modifiers_charged_against_the_same_attribute()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);

		// Attribute90 starts at 90. Either half is affordable on its own; together they overdraw it.
		var costEffectData = new EffectData(
			"Fireball Cost",
			new DurationData(DurationType.Instant),
			[
				new Modifier(
					"TestAttributeSet.Attribute90",
					ModifierOperation.FlatBonus,
					new ModifierMagnitude(MagnitudeCalculationType.ScalableFloat, new ScalableFloat(-50))),
				new Modifier(
					"TestAttributeSet.Attribute90",
					ModifierOperation.FlatBonus,
					new ModifierMagnitude(MagnitudeCalculationType.ScalableFloat, new ScalableFloat(-50))),
			]);

		AbilityData abilityData = new("Fireball", costEffectData);

		AbilityHandle? abilityHandle = SetupAbility(
			entity,
			abilityData,
			new ScalableInt(1),
			out _);

		abilityHandle!.GetCostForAttribute("TestAttributeSet.Attribute90").Should().Be(-100);

		abilityHandle.TryActivate(out AbilityActivationFailures failureFlags).Should().BeFalse();
		failureFlags.Should().Be(AbilityActivationFailures.InsufficientResources);

		abilityHandle.TryCommitCost().Should().BeFalse();
		entity.Attributes["TestAttributeSet.Attribute90"].CurrentValue.Should().Be(90);
	}

	[Fact]
	[Trait("Ability cost", null)]
	public void Cost_effect_with_multiple_modifiers_reports_configured_cost_and_applies_on_commit()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);

		var costEffectData = new EffectData(
			"Fireball Cost",
			new DurationData(DurationType.Instant),
			[
				new Modifier(
					"TestAttributeSet.Attribute90",
					ModifierOperation.FlatBonus,
					new ModifierMagnitude(MagnitudeCalculationType.ScalableFloat, new ScalableFloat(1f))),
				new Modifier(
					"TestAttributeSet.Attribute90",
					ModifierOperation.PercentBonus,
					new ModifierMagnitude(MagnitudeCalculationType.ScalableFloat, new ScalableFloat(-0.1f))),
			]);

		AbilityData abilityData = new("Fireball", costEffectData);

		AbilityHandle? abilityHandle = SetupAbility(
			entity,
			abilityData,
			new ScalableInt(1),
			out _);

		abilityHandle.Should().NotBeNull();
		entity.Abilities.GrantedAbilities.Should().ContainSingle();

		CostData[]? costData = abilityHandle.GetCostData();
		costData.Should().ContainSingle();
		costData[0].Attribute.Should().Be("TestAttributeSet.Attribute90");
		costData[0].Cost.Should().Be(-9);

		abilityHandle.GetCostForAttribute("TestAttributeSet.Attribute90").Should().Be(-9);

		abilityHandle.TryCommitCost().Should().BeTrue();
		entity.Attributes["TestAttributeSet.Attribute90"].CurrentValue.Should().Be(81);
	}

	[Fact]
	[Trait("Event", null)]
	public void Ability_gets_activated_by_proper_event_with_tag()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);

		var triggerTag = Tag.RequestTag(_tagsManager, "color.red");

		AbilityData abilityData = CreateAbilityData(
			"Fireball",
			[new ScalableFloat(3f)],
			["simple.tag"],
			"TestAttributeSet.Attribute90",
			new ScalableFloat(-1),
			abilityTriggerData: AbilityTriggerData.ForEvent(triggerTag));

		AbilityHandle? abilityHandle = SetupAbility(
			entity,
			abilityData,
			new ScalableInt(1),
			out _);

		var nonActivatingEventData = new EventData
		{
			EventTags = new TagContainer(_tagsManager, TestUtils.StringToTag(_tagsManager, ["color.blue"])),
			Source = entity,
			Target = entity,
		};

		entity.Events.Raise(in nonActivatingEventData);
		abilityHandle!.IsActive.Should().BeFalse();

		var activatingEventData = new EventData
		{
			EventTags = new TagContainer(_tagsManager, TestUtils.StringToTag(_tagsManager, ["color.red"])),
			Source = entity,
			Target = entity,
		};

		entity.Events.Raise(in activatingEventData);
		abilityHandle.IsActive.Should().BeTrue();

		abilityHandle.Cancel();
		abilityHandle.IsActive.Should().BeFalse();

		entity.Events.Raise(in activatingEventData);
		abilityHandle.IsActive.Should().BeTrue();
	}

	[Fact]
	[Trait("Event", null)]
	public void Ability_gets_activated_by_tag_addition()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);

		var triggerTag = Tag.RequestTag(_tagsManager, "color.red");
		TagContainer? triggerTagContainer = triggerTag.GetSingleTagContainer();

		AbilityData abilityData = CreateAbilityData(
			"Fireball",
			[new ScalableFloat(3f)],
			["simple.tag"],
			"TestAttributeSet.Attribute90",
			new ScalableFloat(-1),
			abilityTriggerData: AbilityTriggerData.ForTagAdded(triggerTag));

		AbilityHandle? abilityHandle = SetupAbility(
			entity,
			abilityData,
			new ScalableInt(1),
			out _);

		abilityHandle!.IsActive.Should().BeFalse();

		CreateAndApplyTagEffect(entity, triggerTagContainer!);

		abilityHandle.IsActive.Should().BeTrue();
	}

	[Fact]
	[Trait("Event", null)]
	public void Run_started_as_its_tag_goes_is_not_canceled_by_the_end_of_an_older_one()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);
		var red = Tag.RequestTag(_tagsManager, "color.red");
		AbilityHandle? abilityHandle = null;
		bool hadTag = false;

		// It hears of the tag before the ability does.
		entity.Tags.OnTagsChanged += tags =>
		{
			bool starts = hadTag && !tags.HasTag(red);
			hadTag = tags.HasTag(red);

			if (starts)
			{
				abilityHandle!.TryActivate(out _);
			}
		};

		var started = new List<int>();
		var ended = new List<int>();
		int runs = 0;

		AbilityData abilityData = new(
			"Triggered Ability",
			instancingPolicy: AbilityInstancingPolicy.PerExecution,
			abilityTriggerData: AbilityTriggerData.ForTagPresent(red),
			behaviorFactory: () => new RunBehavior(
				++runs,
				started.Add,
				run =>
				{
					ended.Add(run);
					abilityHandle!.Cancel();
				}));

		abilityHandle = entity.Abilities.GrantAbilityPermanently(abilityData, 1, LevelComparison.None, null);
		ActiveEffectHandle? redEffect = CreateAndApplyTagEffect(entity, TagsOf("color.red"));
		entity.EffectsManager.RemoveEffect(redEffect!);

		started.Should().Equal(1, 2);
		ended.Should().Equal(1);
		abilityHandle.IsActive.Should().BeTrue();
	}

	[Fact]
	[Trait("Event", null)]
	public void Run_does_not_start_as_its_tag_goes_when_the_end_of_an_older_one_revokes_the_ability()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);
		var red = Tag.RequestTag(_tagsManager, "color.red");
		AbilityHandle? abilityHandle = null;
		bool hadTag = false;
		AbilityActivationFailures failures = AbilityActivationFailures.None;

		// It hears of the tag before the ability does.
		entity.Tags.OnTagsChanged += tags =>
		{
			bool starts = hadTag && !tags.HasTag(red);
			hadTag = tags.HasTag(red);

			if (starts)
			{
				abilityHandle!.TryActivate(out failures);
			}
		};

		var started = new List<int>();
		var ended = new List<int>();
		int runs = 0;

		AbilityData abilityData = new(
			"Triggered Ability",
			instancingPolicy: AbilityInstancingPolicy.PerExecution,
			abilityTriggerData: AbilityTriggerData.ForTagPresent(red),
			behaviorFactory: () => new RunBehavior(
				++runs,
				started.Add,
				run =>
				{
					ended.Add(run);
					entity.Abilities.RevokeAbility(abilityHandle!, AbilityDeactivationPolicy.CancelImmediately);
				}));

		abilityHandle = entity.Abilities.GrantAbilityPermanently(abilityData, 1, LevelComparison.None, null);
		ActiveEffectHandle? redEffect = CreateAndApplyTagEffect(entity, TagsOf("color.red"));
		entity.EffectsManager.RemoveEffect(redEffect!);

		started.Should().Equal(1);
		ended.Should().Equal(1);
		failures.Should().Be(AbilityActivationFailures.InvalidHandler);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	[Trait("Activation", null)]
	public void Behavior_does_not_start_when_making_it_ends_its_run(bool withData)
	{
		TestEntity entity = new(_tagsManager, _cuesManager);
		AbilityHandle? abilityHandle = null;
		int started = 0;

		AbilityData abilityData = new(
			"Canceled Ability",
			behaviorFactory: () =>
			{
				abilityHandle?.Cancel();
				return new RunBehavior(1, _ => started++, _ => started--);
			});

		abilityHandle = entity.Abilities.GrantAbilityPermanently(abilityData, 1, LevelComparison.None, null);

		if (withData)
		{
			abilityHandle.TryActivate(1, out _);
		}
		else
		{
			abilityHandle.TryActivate(out _);
		}

		started.Should().Be(0);
		abilityHandle.IsActive.Should().BeFalse();
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	[Trait("Activation", null)]
	public void PerEntity_ability_started_again_as_it_starts_has_one_run(bool retriggers)
	{
		TestEntity entity = new(_tagsManager, _cuesManager);
		TagContainer owned = TagsOf("color.blue");
		int running = 0;
		int ended = 0;

		AbilityData abilityData = new(
			"Ability",
			retriggerInstancedAbility: retriggers,
			activationOwnedTags: owned,
			behaviorFactory: () => new RunBehavior(1, _ => running++, _ => running--));

		AbilityHandle abilityHandle =
			entity.Abilities.GrantAbilityPermanently(abilityData, 1, LevelComparison.None, null);
		AbilityActivationFailures failures = AbilityActivationFailures.None;
		entity.Abilities.OnAbilityActivated += x => x.TryActivate(out failures);
		entity.Abilities.OnAbilityEnded += _ => ended++;

		abilityHandle.TryActivate(out _).Should().BeTrue();
		running.Should().Be(1);
		ended.Should().Be(0);
		failures.Should().Be(
			retriggers ? AbilityActivationFailures.None : AbilityActivationFailures.PersistentInstanceActive);

		abilityHandle.Cancel();
		running.Should().Be(0);
		ended.Should().Be(1);
		abilityHandle.IsActive.Should().BeFalse();
		entity.Tags.AllTags.HasAny(owned).Should().BeFalse();
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	[Trait("Activation", null)]
	public void PerEntity_ability_a_listener_starts_as_its_conflicts_end_has_one_run(bool retriggers)
	{
		TestEntity entity = new(_tagsManager, _cuesManager);
		TagContainer attackTags = TagsOf("color.blue");
		int runs = 0;
		int running = 0;

		AbilityData abilityData = new(
			"Ability",
			retriggerInstancedAbility: retriggers,
			cancelAbilitiesWithTag: attackTags,
			behaviorFactory: () => new RunBehavior(++runs, _ => running++, _ => running--));

		AbilityHandle abilityHandle =
			entity.Abilities.GrantAbilityPermanently(abilityData, 1, LevelComparison.None, null);
		AbilityData attackData = new("Attack", abilityTags: attackTags);
		AbilityHandle attackHandle =
			entity.Abilities.GrantAbilityPermanently(attackData, 1, LevelComparison.None, null);
		attackHandle.TryActivate(out _);

		entity.Abilities.OnAbilityEnded += x =>
		{
			if (x.Ability == attackHandle)
			{
				abilityHandle.TryActivate(out _);
			}
		};

		abilityHandle.TryActivate(out _);
		runs.Should().Be(retriggers ? 2 : 1);
		running.Should().Be(1);

		abilityHandle.Cancel();
		running.Should().Be(0);
		abilityHandle.IsActive.Should().BeFalse();
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	[Trait("Activation", null)]
	public void Ability_canceled_as_it_starts_does_not_start_its_behavior(bool whileGivingTags)
	{
		TestEntity entity = new(_tagsManager, _cuesManager);
		TagContainer owned = TagsOf("color.blue", "item.equipment.weapon.sword");
		var heard = new List<string>();

		AbilityData abilityData = new(
			"Ability",
			blockAbilitiesWithTag: TagsOf("color.red"),
			activationOwnedTags: owned,
			behaviorFactory: () => new RunBehavior(1, _ => heard.Add("started"), _ => heard.Add("stopped")));

		AbilityHandle abilityHandle =
			entity.Abilities.GrantAbilityPermanently(abilityData, 1, LevelComparison.None, null);

		if (whileGivingTags)
		{
			entity.Tags.OnTagsChanged += _ => abilityHandle.Cancel();
		}
		else
		{
			entity.Abilities.OnAbilityActivated += x => x.Cancel();
		}

		entity.Abilities.OnAbilityActivated += _ => heard.Add("activated");
		entity.Abilities.OnAbilityEnded += x => heard.Add(x.WasCanceled ? "canceled" : "ended");

		abilityHandle.TryActivate(out _);
		heard.Should().Equal("activated", "canceled");
		abilityHandle.IsActive.Should().BeFalse();
		entity.Tags.AllTags.HasAny(owned).Should().BeFalse();
		entity.Abilities.BlockedAbilityTags.AllTags.IsEmpty.Should().BeTrue();
	}

	[Fact]
	[Trait("Activation", null)]
	public void Ability_can_start_again_after_a_listener_of_its_start_throws()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);
		int running = 0;

		AbilityData abilityData = new(
			"Ability",
			behaviorFactory: () => new RunBehavior(1, _ => running++, _ => running--));

		AbilityHandle abilityHandle =
			entity.Abilities.GrantAbilityPermanently(abilityData, 1, LevelComparison.None, null);
		bool throws = true;
		entity.Abilities.OnAbilityActivated += _ =>
		{
			if (throws)
			{
				throw new InvalidOperationException("Listener.");
			}
		};

		Action start = () => abilityHandle.TryActivate(out _);
		start.Should().Throw<InvalidOperationException>();
		abilityHandle.IsActive.Should().BeFalse();

		throws = false;
		abilityHandle.TryActivate(out _).Should().BeTrue();
		running.Should().Be(1);
	}

	[Fact]
	[Trait("Activation", null)]
	public void Ability_the_end_of_its_run_starts_again_stays_activated()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);
		AbilityHandle? abilityHandle = null;
		var heard = new List<string>();
		int runs = 0;

		AbilityData abilityData = new(
			"Ability",
			behaviorFactory: () => new RunBehavior(
				++runs,
				_ => { },
				run =>
				{
					if (run == 1)
					{
						abilityHandle!.TryActivate(out _);
					}
				}));

		abilityHandle = entity.Abilities.GrantAbilityPermanently(abilityData, 1, LevelComparison.None, null);
		entity.Abilities.OnAbilityActivated += _ => heard.Add("activated");
		entity.Abilities.OnAbilityEnded += _ => heard.Add("ended");

		abilityHandle.TryActivate(out _);
		abilityHandle.Cancel();
		runs.Should().Be(2);
		abilityHandle.IsActive.Should().BeTrue();
		heard.Should().Equal("activated");

		abilityHandle.Cancel();
		abilityHandle.IsActive.Should().BeFalse();
		heard.Should().Equal("activated", "ended");
	}

	[Fact]
	[Trait("Activation", null)]
	public void Ability_is_not_retriggered_while_its_run_ends()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);
		TagContainer owned = TagsOf("color.blue");
		var heard = new List<string>();
		int runs = 0;

		AbilityData abilityData = new(
			"Ability",
			retriggerInstancedAbility: true,
			activationOwnedTags: owned,
			behaviorFactory: () => new RunBehavior(
				++runs,
				run => heard.Add("start " + run),
				run => heard.Add("end " + run)));

		AbilityHandle abilityHandle =
			entity.Abilities.GrantAbilityPermanently(abilityData, 1, LevelComparison.None, null);
		abilityHandle.TryActivate(out _);
		AbilityActivationFailures failures = AbilityActivationFailures.None;

		entity.Tags.OnTagsChanged += tags =>
		{
			if (!tags.HasAny(owned))
			{
				abilityHandle.TryActivate(out failures);
			}
		};

		abilityHandle.Cancel();
		failures.Should().Be(AbilityActivationFailures.PersistentInstanceActive);
		heard.Should().Equal("start 1", "end 1");
		abilityHandle.IsActive.Should().BeFalse();
	}

	[Fact]
	[Trait("Revoke", null)]
	public void Ability_granted_and_started_again_as_it_is_revoked_finishes_its_run()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);
		TagContainer owned = TagsOf("color.blue");
		AbilityData abilityData = default;
		AbilityHandle? abilityHandle = null;
		int runs = 0;
		int running = 0;

		abilityData = new AbilityData(
			"Ability",
			activationOwnedTags: owned,
			behaviorFactory: () => new RunBehavior(
				++runs,
				_ => running++,
				run =>
				{
					running--;

					if (run == 1)
					{
						entity.Abilities.GrantAbilityPermanently(abilityData, 1, LevelComparison.None, null);
						abilityHandle!.TryActivate(out _);
						entity.Abilities.RevokeAbility(abilityHandle, AbilityDeactivationPolicy.RemoveOnEnd);
					}
				}));

		abilityHandle = entity.Abilities.GrantAbilityPermanently(abilityData, 1, LevelComparison.None, null);
		abilityHandle.TryActivate(out _);
		entity.Abilities.RevokeAbility(abilityHandle);
		running.Should().Be(1);
		abilityHandle.IsActive.Should().BeTrue();

		abilityHandle.Cancel();
		running.Should().Be(0);
		abilityHandle.IsValid.Should().BeFalse();
		entity.Tags.AllTags.HasAny(owned).Should().BeFalse();
	}

	[Theory]
	[Trait("Activation", null)]
	[InlineData("color.blue")]
	[InlineData("color.dark.blue")]
	public void Start_a_tag_listener_throws_in_leaves_nothing_behind(string throwsAt)
	{
		TestEntity entity = new(_tagsManager, _cuesManager);
		TagContainer blocked = TagsOf("color.dark.red");
		TagContainer owned = TagsOf("color.blue", "color.dark.blue");
		int runs = 0;
		bool throws = true;

		AbilityHandle blocker = entity.Abilities.GrantAbilityPermanently(
			new AbilityData("Blocker", blockAbilitiesWithTag: blocked),
			1,
			LevelComparison.None,
			null);
		AbilityHandle abilityHandle = entity.Abilities.GrantAbilityPermanently(
			new AbilityData(
				"Ability",
				blockAbilitiesWithTag: blocked,
				activationOwnedTags: owned,
				behaviorFactory: () => new RunBehavior(++runs, _ => { }, _ => { })),
			1,
			LevelComparison.None,
			null);
		blocker.TryActivate(out _);

		entity.Tags.OnTagsChanged += tags =>
		{
			if (throws && tags.HasTag(Tag.RequestTag(_tagsManager, throwsAt)))
			{
				throw new InvalidOperationException("listener");
			}
		};

		Action start = () => abilityHandle.TryActivate(out _);
		start.Should().Throw<InvalidOperationException>().WithMessage("listener");

		runs.Should().Be(0);
		abilityHandle.IsActive.Should().BeFalse();
		entity.Tags.AllTags.HasAny(owned).Should().BeFalse();
		entity.Abilities.BlockedAbilityTags.AllTags.HasAll(blocked).Should().BeTrue();

		blocker.Cancel();
		entity.Abilities.BlockedAbilityTags.AllTags.IsEmpty.Should().BeTrue();

		throws = false;
		abilityHandle.TryActivate(out _).Should().BeTrue();
		runs.Should().Be(1);
	}

	[Fact]
	[Trait("Activation", null)]
	public void End_a_tag_listener_throws_in_still_ends_the_run()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);
		TagContainer owned = TagsOf("color.blue", "color.dark.blue");
		var ended = new List<int>();

		AbilityHandle abilityHandle = entity.Abilities.GrantAbilityPermanently(
			new AbilityData(
				"Ability",
				blockAbilitiesWithTag: TagsOf("color.dark.red"),
				activationOwnedTags: owned,
				behaviorFactory: () => new RunBehavior(1, _ => { }, ended.Add)),
			1,
			LevelComparison.None,
			null);
		abilityHandle.TryActivate(out _);
		entity.Tags.OnTagsChanged += _ => throw new InvalidOperationException("listener");

		Action cancel = abilityHandle.Cancel;
		cancel.Should().Throw<InvalidOperationException>().WithMessage("listener");

		ended.Should().Equal(1);
		abilityHandle.IsActive.Should().BeFalse();
		entity.Tags.AllTags.HasAny(owned).Should().BeFalse();
		entity.Abilities.BlockedAbilityTags.AllTags.IsEmpty.Should().BeTrue();
	}

	[Fact]
	[Trait("Activation", null)]
	public void Ability_whose_behavior_cannot_be_created_does_not_stay_active()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);
		TagContainer owned = TagsOf("color.blue");

		AbilityHandle abilityHandle = entity.Abilities.GrantAbilityPermanently(
			new AbilityData(
				"Ability",
				activationOwnedTags: owned,
				behaviorFactory: () => throw new InvalidOperationException("factory")),
			1,
			LevelComparison.None,
			null);

		Action start = () => abilityHandle.TryActivate(out _);
		start.Should().Throw<InvalidOperationException>().WithMessage("factory");
		abilityHandle.IsActive.Should().BeFalse();
		entity.Tags.AllTags.HasAny(owned).Should().BeFalse();
	}

	[Theory]
	[Trait("Activation", null)]
	[InlineData("factory")]
	[InlineData("activated")]
	[InlineData("tags")]
	public void What_fails_a_start_reaches_the_caller_over_what_its_end_throws(string failure)
	{
		TestEntity entity = new(_tagsManager, _cuesManager);
		TagContainer owned = TagsOf("color.blue");

		AbilityHandle abilityHandle = entity.Abilities.GrantAbilityPermanently(
			new AbilityData(
				"Ability",
				activationOwnedTags: owned,
				behaviorFactory: () =>
				{
					ThrowAt("factory");
					return null!;
				}),
			1,
			LevelComparison.None,
			null);

		entity.Abilities.OnAbilityActivated += _ => ThrowAt("activated");
		entity.Tags.OnTagsChanged += _ => ThrowAt("tags");
		entity.Abilities.OnAbilityEnded += _ => throw new InvalidOperationException("ended");

		Action start = () => abilityHandle.TryActivate(out _);
		start.Should().Throw<InvalidOperationException>().WithMessage(failure);
		abilityHandle.IsActive.Should().BeFalse();
		entity.Tags.AllTags.HasAny(owned).Should().BeFalse();

		void ThrowAt(string step)
		{
			if (step == failure)
			{
				throw new InvalidOperationException(step);
			}
		}
	}

	[Theory]
	[Trait("Revoke", null)]
	[InlineData(AbilityDeactivationPolicy.CancelImmediately)]
	[InlineData(AbilityDeactivationPolicy.RemoveOnEnd)]
	public void Ability_revoked_as_its_run_ends_is_removed_after_it(AbilityDeactivationPolicy removalPolicy)
	{
		TestEntity entity = new(_tagsManager, _cuesManager);
		TagContainer owned = TagsOf("color.blue");
		var heard = new List<string>();

		AbilityHandle abilityHandle = entity.Abilities.GrantAbilityPermanently(
			new AbilityData(
				"Ability",
				activationOwnedTags: owned,
				behaviorFactory: () => new RunBehavior(1, _ => { }, _ => heard.Add("run ended"))),
			1,
			LevelComparison.None,
			null);
		abilityHandle.TryActivate(out _);

		entity.Abilities.OnAbilityRemoved += _ => heard.Add("ability removed");
		entity.Tags.OnTagsChanged += tags =>
		{
			if (!tags.HasAny(owned))
			{
				entity.Abilities.RevokeAbility(abilityHandle, removalPolicy);
			}
		};

		abilityHandle.Cancel();
		heard.Should().Equal("run ended", "ability removed");
		abilityHandle.IsValid.Should().BeFalse();
		entity.Abilities.GrantedAbilities.Should().BeEmpty();
	}

	[Fact]
	[Trait("Event", null)]
	public void Tag_that_comes_back_as_a_canceled_start_ends_starts_another_run()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);
		TagContainer tag = TagsOf("color.red");
		int runs = 0;
		bool cancels = true;
		bool tagReturns = true;

		ActiveEffectHandle? tagEffect = CreateAndApplyTagEffect(entity, tag);
		AbilityHandle abilityHandle = entity.Abilities.GrantAbilityPermanently(
			new AbilityData(
				"Ability",
				abilityTriggerData: AbilityTriggerData.ForTagPresent(Tag.RequestTag(_tagsManager, "color.red")),
				behaviorFactory: () => new RunBehavior(++runs, _ => { }, _ => { })),
			1,
			LevelComparison.None,
			null);

		entity.Abilities.OnAbilityActivated += x =>
		{
			if (cancels)
			{
				cancels = false;
				x.Cancel();
			}
		};
		entity.Abilities.OnAbilityEnded += _ =>
		{
			if (tagReturns)
			{
				tagReturns = false;
				entity.EffectsManager.RemoveEffect(tagEffect!);
				CreateAndApplyTagEffect(entity, tag);
			}
		};

		abilityHandle.TryActivate(out _);
		runs.Should().Be(1);
		abilityHandle.IsActive.Should().BeTrue();
	}

	[Theory]
	[Trait("Event", null)]
	[InlineData(false)]
	[InlineData(true)]
	public void Run_whose_tag_went_as_a_listener_threw_ends_at_the_next_tag_change(bool restores)
	{
		TestEntity entity = new(_tagsManager, _cuesManager);
		TagContainer tag = TagsOf("color.red");
		bool throws = false;

		entity.Tags.OnTagsChanged += _ =>
		{
			if (throws)
			{
				throws = false;
				throw new InvalidOperationException("listener");
			}
		};

		AbilityHandle abilityHandle = entity.Abilities.GrantAbilityPermanently(
			new AbilityData(
				"Ability",
				abilityTriggerData: AbilityTriggerData.ForTagPresent(Tag.RequestTag(_tagsManager, "color.red"))),
			1,
			LevelComparison.None,
			null);
		ActiveEffectHandle? tagEffect = CreateAndApplyTagEffect(entity, tag);
		abilityHandle.IsActive.Should().BeTrue();

		throws = true;
		Action remove = () => entity.EffectsManager.RemoveEffect(tagEffect!);
		remove.Should().Throw<InvalidOperationException>().WithMessage("listener");

		if (restores)
		{
			EntitySimulation.RestoreSnapshot(entity, EntitySimulation.CaptureSnapshot(entity));
		}

		CreateAndApplyTagEffect(entity, TagsOf("color.dark.blue"));
		abilityHandle.IsActive.Should().BeFalse();
	}

	[Fact]
	[Trait("Event", null)]
	public void Ability_gets_activated_while_tag_present()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);

		var triggerTag = Tag.RequestTag(_tagsManager, "color.red");
		TagContainer? triggerTagContainer = triggerTag.GetSingleTagContainer();

		AbilityData abilityData = CreateAbilityData(
			"Fireball",
			[new ScalableFloat(3f)],
			["simple.tag"],
			"TestAttributeSet.Attribute90",
			new ScalableFloat(-1),
			abilityTriggerData: AbilityTriggerData.ForTagPresent(triggerTag));

		AbilityHandle? abilityHandle = SetupAbility(
			entity,
			abilityData,
			new ScalableInt(1),
			out _);

		abilityHandle!.IsActive.Should().BeFalse();

		ActiveEffectHandle? effectHandle = CreateAndApplyTagEffect(entity, triggerTagContainer!);

		abilityHandle.IsActive.Should().BeTrue();

		entity.EffectsManager.RemoveEffect(effectHandle!);

		abilityHandle.IsActive.Should().BeFalse();
	}

	[Fact]
	[Trait("Event", null)]
	public void Ability_triggered_by_an_added_tag_starts_once_each_time_it_is_added()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);
		TagContainer red = TagsOf("color.red");
		int activationCount = 0;
		ActiveEffectHandle? before = CreateAndApplyTagEffect(entity, red);

		AbilityData abilityData = new(
			"Triggered Ability",
			abilityTriggerData: AbilityTriggerData.ForTagAdded(Tag.RequestTag(_tagsManager, "color.red")),
			behaviorFactory: () => new CountingAbilityBehavior(() => activationCount++));

		SetupAbility(entity, abilityData, new ScalableInt(1), out _);
		CreateAndApplyTagEffect(entity, TagsOf("color.blue"));
		activationCount.Should().Be(0, "the entity had the tag before the ability");

		entity.EffectsManager.RemoveEffect(before!);
		ActiveEffectHandle? added = CreateAndApplyTagEffect(entity, red);
		activationCount.Should().Be(1);

		CreateAndApplyTagEffect(entity, TagsOf("color.green"));
		activationCount.Should().Be(1, "the ability ended, and the tag was there all along");

		entity.EffectsManager.RemoveEffect(added!);
		CreateAndApplyTagEffect(entity, red);
		activationCount.Should().Be(2, "the tag was added again");
	}

	[Theory]
	[Trait("Event", null)]
	[InlineData(AbilityInstancingPolicy.PerEntity, false)]
	[InlineData(AbilityInstancingPolicy.PerEntity, true)]
	[InlineData(AbilityInstancingPolicy.PerExecution, false)]
	public void Ability_running_while_its_tag_is_present_ignores_the_other_tags(
		AbilityInstancingPolicy instancingPolicy,
		bool retriggerInstancedAbility)
	{
		TestEntity entity = new(_tagsManager, _cuesManager);
		int runs = 0;
		int failures = 0;

		AbilityData abilityData = new(
			"Triggered Ability",
			instancingPolicy: instancingPolicy,
			retriggerInstancedAbility: retriggerInstancedAbility,
			abilityTriggerData: AbilityTriggerData.ForTagPresent(Tag.RequestTag(_tagsManager, "color.red")),
			behaviorFactory: () => new CountingAbilityBehavior(() => runs++, endsAtOnce: false));

		AbilityHandle? abilityHandle = SetupAbility(entity, abilityData, new ScalableInt(1), out _);
		entity.Abilities.OnAbilityActivationFailed += (_, _) => failures++;

		ActiveEffectHandle? red = CreateAndApplyTagEffect(entity, TagsOf("color.red"));
		CreateAndApplyTagEffect(entity, TagsOf("color.blue"));

		abilityHandle!.IsActive.Should().BeTrue();
		runs.Should().Be(1);
		failures.Should().Be(0);

		entity.EffectsManager.RemoveEffect(red!);
		abilityHandle.IsActive.Should().BeFalse();
	}

	[Theory]
	[Trait("Event", null)]
	[InlineData(AbilityInstancingPolicy.PerEntity)]
	[InlineData(AbilityInstancingPolicy.PerExecution)]
	public void Ability_running_while_its_tag_is_present_ends_once_when_it_loses_its_owned_tag_too(
		AbilityInstancingPolicy instancingPolicy)
	{
		TestEntity entity = new(_tagsManager, _cuesManager);
		TagContainer owned = TagsOf("item.equipment.weapon.sword");
		int endings = 0;

		AbilityData abilityData = new(
			"Triggered Ability",
			instancingPolicy: instancingPolicy,
			abilityTriggerData: AbilityTriggerData.ForTagPresent(Tag.RequestTag(_tagsManager, "color.red")),
			activationOwnedTags: owned);

		SetupAbility(entity, abilityData, new ScalableInt(1), out _);
		entity.Abilities.OnAbilityEnded += _ => endings++;

		ActiveEffectHandle? red = CreateAndApplyTagEffect(entity, TagsOf("color.red"));
		entity.EffectsManager.RemoveEffect(red!);
		entity.Tags.AllTags.HasAny(owned).Should().BeFalse();
		endings.Should().Be(1);

		CreateAndApplyTagEffect(entity, TagsOf("color.red"));
		entity.Tags.AllTags.HasAny(owned).Should().BeTrue("the first run gave it up only once");
	}

	[Fact]
	[Trait("Event", null)]
	public void Ability_blocked_when_its_tag_appears_starts_once_nothing_blocks_it()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);

		AbilityData abilityData = new(
			"Triggered Ability",
			abilityTriggerData: AbilityTriggerData.ForTagPresent(Tag.RequestTag(_tagsManager, "color.red")),
			activationBlockedTags: TagsOf("color.blue"));

		AbilityHandle? abilityHandle = SetupAbility(entity, abilityData, new ScalableInt(1), out _);
		ActiveEffectHandle? blue = CreateAndApplyTagEffect(entity, TagsOf("color.blue"));
		CreateAndApplyTagEffect(entity, TagsOf("color.red"));
		abilityHandle!.IsActive.Should().BeFalse();

		entity.EffectsManager.RemoveEffect(blue!);
		abilityHandle.IsActive.Should().BeTrue("its tag is still there");
	}

	[Fact]
	[Trait("Event", null)]
	public void Ability_triggered_by_an_added_tag_starts_when_the_tag_comes_back_while_it_is_removed()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);
		var red = Tag.RequestTag(_tagsManager, "color.red");
		int activationCount = 0;
		bool keepsRed = false;

		// It hears of the change before the ability does, which then finds the tag back already.
		entity.Tags.OnTagsChanged += tags =>
		{
			if (keepsRed && !tags.HasTag(red))
			{
				CreateAndApplyTagEffect(entity, TagsOf("color.red"));
			}
		};

		AbilityData abilityData = new(
			"Triggered Ability",
			abilityTriggerData: AbilityTriggerData.ForTagAdded(red),
			behaviorFactory: () => new CountingAbilityBehavior(() => activationCount++));

		SetupAbility(entity, abilityData, new ScalableInt(1), out _);
		ActiveEffectHandle? added = CreateAndApplyTagEffect(entity, TagsOf("color.red"));
		activationCount.Should().Be(1);

		keepsRed = true;
		entity.EffectsManager.RemoveEffect(added!);
		activationCount.Should().Be(2);
	}

	[Fact]
	[Trait("Event", null)]
	public void Ability_running_while_its_tag_is_present_runs_again_when_canceling_it_brings_the_tag_back()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);
		TagContainer owned = TagsOf("item.equipment.weapon.sword");
		bool hadOwned = false;

		entity.Tags.OnTagsChanged += tags =>
		{
			bool lostOwned = hadOwned && !tags.HasAny(owned);
			hadOwned = tags.HasAny(owned);

			if (lostOwned)
			{
				CreateAndApplyTagEffect(entity, TagsOf("color.red"));
			}
		};

		AbilityData abilityData = new(
			"Triggered Ability",
			abilityTriggerData: AbilityTriggerData.ForTagPresent(Tag.RequestTag(_tagsManager, "color.red")),
			activationOwnedTags: owned);

		AbilityHandle? abilityHandle = SetupAbility(entity, abilityData, new ScalableInt(1), out _);
		ActiveEffectHandle? red = CreateAndApplyTagEffect(entity, TagsOf("color.red"));

		entity.EffectsManager.RemoveEffect(red!);
		abilityHandle!.IsActive.Should().BeTrue();
	}

	[Fact]
	[Trait("Event", null)]
	public void Ability_running_while_its_tag_is_present_stops_when_its_own_start_takes_the_tag_away()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);
		TagContainer owned = TagsOf("item.equipment.weapon.sword");

		AbilityData abilityData = new(
			"Triggered Ability",
			abilityTriggerData: AbilityTriggerData.ForTagPresent(Tag.RequestTag(_tagsManager, "color.red")),
			activationOwnedTags: owned,
			activationBlockedTags: TagsOf("color.blue"));

		AbilityHandle? abilityHandle = SetupAbility(entity, abilityData, new ScalableInt(1), out _);
		ActiveEffectHandle? blue = CreateAndApplyTagEffect(entity, TagsOf("color.blue"));
		ActiveEffectHandle? red = CreateAndApplyTagEffect(entity, TagsOf("color.red"));

		entity.Tags.OnTagsChanged += tags =>
		{
			if (tags.HasAny(owned))
			{
				entity.EffectsManager.RemoveEffect(red!);
			}
		};

		entity.EffectsManager.RemoveEffect(blue!);
		abilityHandle!.IsActive.Should().BeFalse();
	}

	[Theory]
	[Trait("Event", null)]
	[InlineData(AbilityInstancingPolicy.PerEntity)]
	[InlineData(AbilityInstancingPolicy.PerExecution)]
	public void Ability_running_while_its_tag_is_present_starts_once_when_it_cancels_one_that_owns_a_tag(
		AbilityInstancingPolicy instancingPolicy)
	{
		TestEntity entity = new(_tagsManager, _cuesManager);
		TagContainer attackTags = TagsOf("simple.tag");
		TagContainer owned = TagsOf("item.equipment.weapon.sword");
		int runs = 0;
		int endings = 0;

		AbilityData attackData = new("Attack", abilityTags: attackTags, activationOwnedTags: owned);

		AbilityData stunnedData = new(
			"Stunned",
			instancingPolicy: instancingPolicy,
			abilityTriggerData: AbilityTriggerData.ForTagPresent(Tag.RequestTag(_tagsManager, "color.red")),
			cancelAbilitiesWithTag: attackTags,
			behaviorFactory: () => new CountingAbilityBehavior(() => runs++, endsAtOnce: false));

		AbilityHandle? attackHandle = SetupAbility(entity, attackData, new ScalableInt(1), out _);
		SetupAbility(entity, stunnedData, new ScalableInt(1), out _);
		entity.Abilities.OnAbilityEnded += _ => endings++;

		attackHandle!.TryActivate(out _);
		CreateAndApplyTagEffect(entity, TagsOf("color.red"));
		runs.Should().Be(1);
		endings.Should().Be(1, "only the attack ended");

		attackHandle.TryActivate(out _);
		entity.Tags.AllTags.HasAny(owned).Should().BeTrue("the first attack gave it up only once");
	}

	[Fact]
	[Trait("Event", null)]
	public void Ability_running_while_its_tag_is_present_stays_removed_when_the_tag_comes_back_after_its_last_run()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);
		int runs = 0;

		AbilityData abilityData = new(
			"Triggered Ability",
			abilityTriggerData: AbilityTriggerData.ForTagPresent(Tag.RequestTag(_tagsManager, "color.red")),
			behaviorFactory: () => new CountingAbilityBehavior(() => runs++, endsAtOnce: false));

		AbilityHandle abilityHandle =
			entity.Abilities.GrantAbilityPermanently(abilityData, 1, LevelComparison.None, sourceEntity: null);

		ActiveEffectHandle? red = CreateAndApplyTagEffect(entity, TagsOf("color.red"));
		entity.Abilities.RevokeAbility(abilityHandle, AbilityDeactivationPolicy.RemoveOnEnd);
		entity.Abilities.OnAbilityEnded += _ => CreateAndApplyTagEffect(entity, TagsOf("color.red"));

		entity.EffectsManager.RemoveEffect(red!);
		abilityHandle.IsValid.Should().BeFalse();
		runs.Should().Be(1);
	}

	[Fact]
	[Trait("Event", null)]
	public void Removed_ability_leaves_no_run_behind_when_its_tag_comes_back_during_the_removal()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);
		TagContainer owned = TagsOf("item.equipment.weapon.sword");
		int runs = 0;

		AbilityData abilityData = new(
			"Triggered Ability",
			abilityTriggerData: AbilityTriggerData.ForTagPresent(Tag.RequestTag(_tagsManager, "color.red")),
			activationOwnedTags: owned,
			behaviorFactory: () => new CountingAbilityBehavior(() => runs++, endsAtOnce: false));

		AbilityHandle abilityHandle =
			entity.Abilities.GrantAbilityPermanently(abilityData, 1, LevelComparison.None, sourceEntity: null);

		ActiveEffectHandle? red = CreateAndApplyTagEffect(entity, TagsOf("color.red"));

		entity.Abilities.OnAbilityEnded += _ =>
		{
			if (runs == 1)
			{
				entity.EffectsManager.RemoveEffect(red!);
				CreateAndApplyTagEffect(entity, TagsOf("color.red"));
			}
		};

		entity.Abilities.RevokeAbility(abilityHandle);
		abilityHandle.IsValid.Should().BeFalse();
		entity.Tags.AllTags.HasAny(owned).Should().BeFalse();
		runs.Should().Be(1);
	}

	[Theory]
	[Trait("Revoke", null)]
	[InlineData(AbilityInstancingPolicy.PerEntity)]
	[InlineData(AbilityInstancingPolicy.PerExecution)]
	public void Ability_cannot_start_while_it_is_being_removed(AbilityInstancingPolicy instancingPolicy)
	{
		TestEntity entity = new(_tagsManager, _cuesManager);
		TagContainer owned = TagsOf("item.equipment.weapon.sword");
		int runs = 0;
		int removals = 0;

		AbilityData abilityData = new(
			"Ability",
			instancingPolicy: instancingPolicy,
			activationOwnedTags: owned,
			behaviorFactory: () => new CountingAbilityBehavior(() => runs++, endsAtOnce: false));

		AbilityHandle abilityHandle =
			entity.Abilities.GrantAbilityPermanently(abilityData, 1, LevelComparison.None, sourceEntity: null);

		abilityHandle.TryActivate(out _);
		entity.Abilities.OnAbilityEnded += _ => abilityHandle.TryActivate(out AbilityActivationFailures _);

		entity.Abilities.OnAbilityRemoved += x =>
		{
			removals++;
			x.TryActivate(out _);
		};

		entity.Abilities.RevokeAbility(abilityHandle);
		abilityHandle.IsValid.Should().BeFalse();
		entity.Tags.AllTags.HasAny(owned).Should().BeFalse();
		runs.Should().Be(1);
		removals.Should().Be(1);
	}

	[Fact]
	[Trait("Revoke", null)]
	public void Ability_waiting_for_its_last_run_to_be_removed_starts_no_other()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);
		AbilityData abilityData = new("Ability", instancingPolicy: AbilityInstancingPolicy.PerExecution);

		AbilityHandle abilityHandle =
			entity.Abilities.GrantAbilityPermanently(abilityData, 1, LevelComparison.None, sourceEntity: null);

		abilityHandle.TryActivate(out _);
		entity.Abilities.RevokeAbility(abilityHandle, AbilityDeactivationPolicy.RemoveOnEnd);
		abilityHandle.TryActivate(out AbilityActivationFailures failures).Should().BeFalse();
		failures.Should().Be(AbilityActivationFailures.InvalidHandler);

		entity.Abilities.GrantAbilityPermanently(abilityData, 1, LevelComparison.None, sourceEntity: null);
		abilityHandle.TryActivate(out _).Should().BeTrue("it's granted again");
	}

	[Fact]
	[Trait("Revoke", null)]
	public void Ability_granted_again_by_a_listener_of_its_removal_stays_granted()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);
		AbilityData abilityData = new("Ability");

		AbilityHandle abilityHandle =
			entity.Abilities.GrantAbilityPermanently(abilityData, 1, LevelComparison.None, sourceEntity: null);

		abilityHandle.TryActivate(out _);

		entity.Abilities.OnAbilityEnded += _ =>
			entity.Abilities.GrantAbilityPermanently(abilityData, 1, LevelComparison.None, sourceEntity: null);

		entity.Abilities.RevokeAbility(abilityHandle);
		abilityHandle.IsValid.Should().BeTrue();
		abilityHandle.TryActivate(out _).Should().BeTrue();
	}

	[Fact]
	[Trait("Event", null)]
	public void Older_run_ends_when_its_tag_goes_and_comes_back_while_another_starts()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);
		TagContainer attackTags = TagsOf("color.blue");
		int runs = 0;
		int ends = 0;

		AbilityData triggeredData = new(
			"Triggered Ability",
			instancingPolicy: AbilityInstancingPolicy.PerExecution,
			abilityTriggerData: AbilityTriggerData.ForTagPresent(Tag.RequestTag(_tagsManager, "color.red")),
			cancelAbilitiesWithTag: attackTags,
			behaviorFactory: () => new CountingAbilityBehavior(() => runs++, endsAtOnce: false, () => ends++));

		AbilityHandle? triggeredHandle = SetupAbility(entity, triggeredData, new ScalableInt(1), out _);
		AbilityHandle? attackHandle =
			SetupAbility(entity, new AbilityData("Attack", abilityTags: attackTags), new ScalableInt(1), out _);

		ActiveEffectHandle? red = CreateAndApplyTagEffect(entity, TagsOf("color.red"));
		attackHandle!.TryActivate(out _);

		entity.Abilities.OnAbilityEnded += x =>
		{
			if (x.AbilityData.Name == "Attack")
			{
				entity.EffectsManager.RemoveEffect(red!);
				CreateAndApplyTagEffect(entity, TagsOf("color.red"));
			}
		};

		triggeredHandle!.TryActivate(out _);
		runs.Should().Be(2);
		ends.Should().Be(1);
		triggeredHandle.IsActive.Should().BeTrue("the new run answers the tag that came back");
	}

	[Theory]
	[Trait("Event", null)]
	[InlineData(false)]
	[InlineData(true)]
	public void Run_started_by_hand_without_its_tag_present_goes_on(bool hadTag)
	{
		TestEntity entity = new(_tagsManager, _cuesManager);

		AbilityData abilityData = new(
			"Triggered Ability",
			abilityTriggerData: AbilityTriggerData.ForTagPresent(Tag.RequestTag(_tagsManager, "color.red")),
			activationOwnedTags: TagsOf("color.blue"));

		AbilityHandle? abilityHandle = SetupAbility(entity, abilityData, new ScalableInt(1), out _);

		if (hadTag)
		{
			ActiveEffectHandle? red = CreateAndApplyTagEffect(entity, TagsOf("color.red"));
			entity.EffectsManager.RemoveEffect(red!);
		}

		abilityHandle!.TryActivate(out _).Should().BeTrue();
		abilityHandle.IsActive.Should().BeTrue();
		CreateAndApplyTagEffect(entity, TagsOf("item.equipment.weapon.sword"));
		abilityHandle.IsActive.Should().BeTrue();
	}

	[Theory]
	[Trait("Event", null)]
	[InlineData(false)]
	[InlineData(true)]
	public void Run_ends_when_its_tag_goes_while_it_starts_and_starts_another(bool startsAnother)
	{
		TestEntity entity = new(_tagsManager, _cuesManager);
		int runs = 0;
		var ended = new List<int>();

		AbilityData abilityData = new(
			"Triggered Ability",
			instancingPolicy: AbilityInstancingPolicy.PerExecution,
			abilityTriggerData: AbilityTriggerData.ForTagPresent(Tag.RequestTag(_tagsManager, "color.red")),
			behaviorFactory: () =>
			{
				int run = ++runs;
				return new CountingAbilityBehavior(() => { }, endsAtOnce: false, () => ended.Add(run));
			});

		AbilityHandle? abilityHandle = SetupAbility(entity, abilityData, new ScalableInt(1), out _);
		ActiveEffectHandle? red = CreateAndApplyTagEffect(entity, TagsOf("color.red"));
		abilityHandle!.Cancel();
		bool reacted = false;

		entity.Abilities.OnAbilityActivated += x =>
		{
			if (reacted)
			{
				return;
			}

			reacted = true;
			entity.EffectsManager.RemoveEffect(red!);

			if (startsAnother)
			{
				x.TryActivate(out AbilityActivationFailures _);
			}
		};

		abilityHandle.TryActivate(out _);

		// The one that lost its tag never got to its behavior. The other was started by hand once the tag was gone.
		runs.Should().Be(startsAnother ? 2 : 1);
		ended.Should().Equal(1);
		abilityHandle.IsActive.Should().Be(startsAnother);
	}

	[Theory]
	[Trait("Revoke", null)]
	[InlineData(true)]
	[InlineData(false)]
	public void Ability_removed_while_it_starts_leaves_no_run_behind(bool whileCancelingAnother)
	{
		TestEntity entity = new(_tagsManager, _cuesManager);
		TagContainer attackTags = TagsOf("color.blue");
		TagContainer owned = TagsOf("item.equipment.weapon.sword");
		int runs = 0;
		int ends = 0;

		AbilityData abilityData = new(
			"Ability",
			cancelAbilitiesWithTag: attackTags,
			activationOwnedTags: owned,
			behaviorFactory: () => new CountingAbilityBehavior(() => runs++, endsAtOnce: false, () => ends++));

		AbilityHandle abilityHandle =
			entity.Abilities.GrantAbilityPermanently(abilityData, 1, LevelComparison.None, sourceEntity: null);

		AbilityHandle? attackHandle =
			SetupAbility(entity, new AbilityData("Attack", abilityTags: attackTags), new ScalableInt(1), out _);

		attackHandle!.TryActivate(out _);

		if (whileCancelingAnother)
		{
			entity.Abilities.OnAbilityEnded += _ => entity.Abilities.RevokeAbility(abilityHandle);
		}
		else
		{
			entity.Abilities.OnAbilityActivated += x => entity.Abilities.RevokeAbility(x);
		}

		abilityHandle.TryActivate(out _);
		abilityHandle.IsValid.Should().BeFalse();
		ends.Should().Be(runs);
		entity.Tags.AllTags.HasAny(owned).Should().BeFalse();
	}

	[Theory]
	[Trait("Event", null)]
	[InlineData(AbilityInstancingPolicy.PerEntity, false)]
	[InlineData(AbilityInstancingPolicy.PerEntity, true)]
	[InlineData(AbilityInstancingPolicy.PerExecution, false)]
	[InlineData(AbilityInstancingPolicy.PerExecution, true)]
	public void Ability_running_while_its_tag_is_present_stays_canceled_until_the_tag_appears_again(
		AbilityInstancingPolicy instancingPolicy,
		bool ownsTag)
	{
		TestEntity entity = new(_tagsManager, _cuesManager);

		AbilityData abilityData = new(
			"Triggered Ability",
			instancingPolicy: instancingPolicy,
			abilityTriggerData: AbilityTriggerData.ForTagPresent(Tag.RequestTag(_tagsManager, "color.red")),
			activationOwnedTags: ownsTag ? TagsOf("item.equipment.weapon.sword") : null);

		AbilityHandle? abilityHandle = SetupAbility(entity, abilityData, new ScalableInt(1), out _);
		ActiveEffectHandle? red = CreateAndApplyTagEffect(entity, TagsOf("color.red"));

		abilityHandle!.Cancel();
		CreateAndApplyTagEffect(entity, TagsOf("color.blue"));
		abilityHandle.IsActive.Should().BeFalse();

		entity.EffectsManager.RemoveEffect(red!);
		CreateAndApplyTagEffect(entity, TagsOf("color.red"));
		abilityHandle.IsActive.Should().BeTrue();
	}

	[Fact]
	[Trait("Event", null)]
	public void Ability_that_ends_while_its_tag_is_present_runs_once_each_time_the_tag_appears()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);
		int runs = 0;

		AbilityData abilityData = new(
			"Triggered Ability",
			abilityTriggerData: AbilityTriggerData.ForTagPresent(Tag.RequestTag(_tagsManager, "color.red")),
			behaviorFactory: () => new CountingAbilityBehavior(() => runs++));

		SetupAbility(entity, abilityData, new ScalableInt(1), out _);
		ActiveEffectHandle? red = CreateAndApplyTagEffect(entity, TagsOf("color.red"));
		CreateAndApplyTagEffect(entity, TagsOf("color.blue"));
		runs.Should().Be(1);

		entity.EffectsManager.RemoveEffect(red!);
		CreateAndApplyTagEffect(entity, TagsOf("color.red"));
		runs.Should().Be(2);
	}

	[Theory]
	[Trait("Event", null)]
	[InlineData(AbilityInstancingPolicy.PerEntity)]
	[InlineData(AbilityInstancingPolicy.PerExecution)]
	public void Ability_running_while_its_tag_is_present_runs_again_when_the_tag_comes_back_during_a_cancel(
		AbilityInstancingPolicy instancingPolicy)
	{
		TestEntity entity = new(_tagsManager, _cuesManager);
		var red = Tag.RequestTag(_tagsManager, "color.red");
		int runs = 0;

		entity.Tags.OnTagsChanged += tags =>
		{
			if (runs == 1 && !tags.HasTag(red))
			{
				CreateAndApplyTagEffect(entity, TagsOf("color.red"));
			}
		};

		// It holds its own tag, which the cancel takes away.
		AbilityData abilityData = new(
			"Triggered Ability",
			instancingPolicy: instancingPolicy,
			abilityTriggerData: AbilityTriggerData.ForTagPresent(red),
			activationOwnedTags: TagsOf("color.red"),
			behaviorFactory: () => new CountingAbilityBehavior(() => runs++, endsAtOnce: false));

		AbilityHandle? abilityHandle = SetupAbility(entity, abilityData, new ScalableInt(1), out _);
		abilityHandle!.TryActivate(out _);

		abilityHandle.Cancel();
		abilityHandle.IsActive.Should().BeTrue();
		runs.Should().Be(2);
	}

	[Theory]
	[Trait("Event", null)]
	[InlineData(true)]
	[InlineData(false)]
	public void Ability_revoked_by_an_earlier_listener_of_its_tag_does_not_start(bool startsOnTagAdded)
	{
		TestEntity entity = new(_tagsManager, _cuesManager);
		var red = Tag.RequestTag(_tagsManager, "color.red");
		AbilityHandle? abilityHandle = null;
		int runs = 0;

		entity.Tags.OnTagsChanged += _ => entity.Abilities.RevokeAbility(abilityHandle!);

		AbilityTriggerData triggerData = startsOnTagAdded
			? AbilityTriggerData.ForTagAdded(red)
			: AbilityTriggerData.ForTagPresent(red);

		AbilityData abilityData = new(
			"Triggered Ability",
			abilityTriggerData: triggerData,
			behaviorFactory: () => new CountingAbilityBehavior(() => runs++, endsAtOnce: false));

		abilityHandle =
			entity.Abilities.GrantAbilityPermanently(abilityData, 1, LevelComparison.None, sourceEntity: null);

		CreateAndApplyTagEffect(entity, TagsOf("color.red"));
		runs.Should().Be(0);
	}

	[Fact]
	[Trait("Event", null)]
	public void Ability_running_while_its_tag_is_present_starts_when_its_failed_start_gets_it_unblocked()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);

		AbilityData abilityData = new(
			"Triggered Ability",
			abilityTriggerData: AbilityTriggerData.ForTagPresent(Tag.RequestTag(_tagsManager, "color.red")),
			activationBlockedTags: TagsOf("color.blue"));

		AbilityHandle? abilityHandle = SetupAbility(entity, abilityData, new ScalableInt(1), out _);
		ActiveEffectHandle? blue = CreateAndApplyTagEffect(entity, TagsOf("color.blue"));
		entity.Abilities.OnAbilityActivationFailed += (_, _) => entity.EffectsManager.RemoveEffect(blue!);

		CreateAndApplyTagEffect(entity, TagsOf("color.red"));
		abilityHandle!.IsActive.Should().BeTrue();
	}

	[Fact]
	[Trait("Event", null)]
	public void Ability_with_a_tag_present_trigger_starts_once_when_activated_by_hand_and_canceling_another()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);
		TagContainer attackTags = TagsOf("simple.tag");
		int runs = 0;

		AbilityData attackData = new(
			"Attack",
			abilityTags: attackTags,
			activationOwnedTags: TagsOf("item.equipment.weapon.sword"));

		AbilityData stunnedData = new(
			"Stunned",
			instancingPolicy: AbilityInstancingPolicy.PerExecution,
			abilityTriggerData: AbilityTriggerData.ForTagPresent(Tag.RequestTag(_tagsManager, "color.red")),
			cancelAbilitiesWithTag: attackTags,
			behaviorFactory: () => new CountingAbilityBehavior(() => runs++, endsAtOnce: false));

		AbilityHandle? attackHandle = SetupAbility(entity, attackData, new ScalableInt(1), out _);
		AbilityHandle? stunnedHandle = SetupAbility(entity, stunnedData, new ScalableInt(1), out _);
		CreateAndApplyTagEffect(entity, TagsOf("color.red"));

		// Canceled by hand, the ability stays idle although its tag is there.
		attackHandle!.TryActivate(out _);
		stunnedHandle!.Cancel();
		attackHandle.IsActive.Should().BeTrue();
		runs = 0;

		stunnedHandle.TryActivate(out _);
		runs.Should().Be(1);
	}

	[Fact]
	[Trait("Ability Ended Event", null)]
	public void OnAbilityEnded_fires_when_ability_instance_is_canceled()
	{
		var targetEntity = new TestEntity(_tagsManager, _cuesManager);

		AbilityData abilityData = CreateAbilityData(
			"Test Ability",
			[],
			[],
			"TestAttributeSet.Attribute90",
			new ScalableFloat(-1),
			instancingPolicy: AbilityInstancingPolicy.PerEntity);

		AbilityHandle? abilityHandle = SetupAbility(
			targetEntity,
			abilityData,
			new ScalableInt(1),
			out _);

		abilityHandle.Should().NotBeNull();

		AbilityEndedData? capturedData = null;
		int eventCount = 0;

		targetEntity.Abilities.OnAbilityEnded += x =>
		{
			capturedData = x;
			eventCount++;
		};

		// Activate the ability
		abilityHandle.TryActivate(out _).Should().BeTrue();
		abilityHandle.Cancel();

		// Verify the event was fired exactly once, with the canceled flag set.
		eventCount.Should().Be(1);
		capturedData.Should().NotBeNull();
		capturedData.Value.Ability.Should().Be(abilityHandle);
		capturedData.Value.WasCanceled.Should().BeTrue();
	}

	[Fact]
	[Trait("Grant ability", null)]
	public void Ability_is_granted_and_activated_once()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);

		AbilityData abilityData = CreateAbilityData(
			"Fireball",
			[new ScalableFloat(3f)],
			["simple.tag"],
			"TestAttributeSet.Attribute90",
			new ScalableFloat(-1));

		entity.Abilities.TryGrantAbilityAndActivateOnce(
			abilityData,
			1,
			LevelComparison.None,
			out AbilityActivationFailures failureFlags,
			out AbilityHandle? abilityHandle,
			entity,
			entity).Should().BeTrue();

		entity.Abilities.GrantedAbilities.Should().ContainSingle();

		failureFlags.Should().Be(AbilityActivationFailures.None);
		abilityHandle!.IsActive.Should().BeTrue();

		abilityHandle.Cancel();
		entity.Abilities.GrantedAbilities.Should().BeEmpty();
	}

	[Fact]
	[Trait("Grant ability", null)]
	public void Ability_fails_to_be_granted_and_activated_once()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);

		AbilityData abilityData = CreateAbilityData(
			"Fireball",
			[new ScalableFloat(3f)],
			["simple.tag"],
			"TestAttributeSet.Attribute90",
			new ScalableFloat(-100));

		entity.Abilities.TryGrantAbilityAndActivateOnce(
			abilityData,
			1,
			LevelComparison.None,
			out AbilityActivationFailures failureFlags,
			out AbilityHandle? abilityHandle,
			entity,
			entity).Should().BeFalse();

		entity.Abilities.GrantedAbilities.Should().BeEmpty();
		failureFlags.Should().Be(AbilityActivationFailures.InsufficientResources);
		abilityHandle.Should().BeNull();
	}

	[Fact]
	[Trait("Grant ability", null)]
	public void Ability_granted_and_activated_once_outputs_no_handle_when_another_grant_keeps_it_alive()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);

		AbilityData abilityData = CreateAbilityData(
			"Fireball",
			[new ScalableFloat(3f)],
			["simple.tag"],
			"TestAttributeSet.Attribute90",
			new ScalableFloat(-100));

		// A pre-existing grant of the same ability from the same source shares one handle, so removing the transient
		// grant afterwards leaves that handle valid even though this activation never happened.
		entity.Abilities.GrantAbilityPermanently(abilityData, 1, LevelComparison.None, sourceEntity: null);

		entity.Abilities.TryGrantAbilityAndActivateOnce(
			abilityData,
			1,
			LevelComparison.None,
			out AbilityActivationFailures failureFlags,
			out AbilityHandle? grantedAbility).Should().BeFalse();

		failureFlags.Should().Be(AbilityActivationFailures.InsufficientResources);
		grantedAbility.Should().BeNull();
	}

	[Fact]
	[Trait("Grant ability", null)]
	public void Ability_granted_and_activated_once_reports_success_even_when_it_ends_immediately()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);
		int activationCount = 0;

		AbilityData abilityData = new(
			"Fireball",
			behaviorFactory: () => new CountingAbilityBehavior(() => activationCount++));

		entity.Abilities.TryGrantAbilityAndActivateOnce(
			abilityData,
			1,
			LevelComparison.None,
			out AbilityActivationFailures failureFlags,
			out AbilityHandle? abilityHandle,
			entity,
			entity).Should().BeTrue();

		failureFlags.Should().Be(AbilityActivationFailures.None);
		activationCount.Should().Be(1);

		// The behavior ended the instance inside the call, so the transient grant went with it. A null handle is not a
		// failure signal — the return value is.
		abilityHandle.Should().BeNull();
		entity.Abilities.GrantedAbilities.Should().BeEmpty();
	}

	[Fact]
	[Trait("Failure reason", null)]
	public void Failure_reason_contains_all_failureFlags_reasons()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);

		AbilityData abilityData = CreateAbilityData(
			"Fireball",
			[new ScalableFloat(3f)],
			["simple.tag"],
			"TestAttributeSet.Attribute90",
			new ScalableFloat(-50),
			retriggerInstancedAbility: true);

		AbilityHandle? abilityHandle = SetupAbility(
			entity,
			abilityData,
			new ScalableInt(1),
			out _);

		abilityHandle!.TryActivate(out AbilityActivationFailures failureFlags).Should().BeTrue();
		failureFlags.Should().Be(AbilityActivationFailures.None);
		abilityHandle.IsActive.Should().BeTrue();

		abilityHandle.TryCommitAbility();

		abilityHandle.TryActivate(out failureFlags).Should().BeFalse();
		failureFlags.Should().Be(AbilityActivationFailures.InsufficientResources |
			AbilityActivationFailures.Cooldown);
	}

	[Fact]
	[Trait("Grant ability", null)]
	public void Periodic_effects_grants_ability_while_active()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);

		AbilityData abilityData = CreateAbilityData(
			"Fireball",
			[new ScalableFloat(3f)],
			["simple.tag"],
			"TestAttributeSet.Attribute90",
			new ScalableFloat(-1));

		AbilityHandle? abilityHandle = SetupAbility(
			entity,
			abilityData,
			new ScalableInt(1),
			out ActiveEffectHandle? effectHandle,
			durationData: new DurationData(DurationType.Infinite),
			periodicData: new PeriodicData(new ScalableFloat(1f), true, PeriodInhibitionRemovedPolicy.ResetPeriod));

		abilityHandle.Should().NotBeNull();
		entity.Abilities.GrantedAbilities.Should().ContainSingle();

		abilityHandle.TryActivate(out AbilityActivationFailures failureFlags).Should().BeTrue();
		failureFlags.Should().Be(AbilityActivationFailures.None);
		abilityHandle.IsActive.Should().BeTrue();

		entity.EffectsManager.UpdateEffects(10f);

		abilityHandle.Should().NotBeNull();
		entity.Abilities.GrantedAbilities.Should().ContainSingle();

		entity.EffectsManager.RemoveEffect(effectHandle!);

		entity.Abilities.GrantedAbilities.Should().BeEmpty();
		abilityHandle.IsActive.Should().BeFalse();
	}

	[Fact]
	[Trait("TryActivateOnGrant", null)]
	public void Duration_effect_with_TryActivateOnGrant_activates_ability_immediately()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);

		AbilityData abilityData = CreateAbilityData(
			"Fireball",
			[new ScalableFloat(3f)],
			["simple.tag"],
			"TestAttributeSet.Attribute90",
			new ScalableFloat(-1));

		AbilityHandle? abilityHandle = SetupAbility(
			entity,
			abilityData,
			new ScalableInt(1),
			out _,
			tryActivateOnGrant: true);

		abilityHandle.Should().NotBeNull();
		entity.Abilities.GrantedAbilities.Should().ContainSingle();
		abilityHandle.IsActive.Should().BeTrue();
	}

	[Fact]
	[Trait("TryActivateOnGrant", null)]
	public void Instant_effect_with_TryActivateOnGrant_activates_ability_immediately()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);

		AbilityData abilityData = CreateAbilityData(
			"Fireball",
			[new ScalableFloat(3f)],
			["simple.tag"],
			"TestAttributeSet.Attribute90",
			new ScalableFloat(-1));

		AbilityHandle? abilityHandle = SetupAbility(
			entity,
			abilityData,
			new ScalableInt(1),
			out _,
			durationData: new DurationData(DurationType.Instant),
			tryActivateOnGrant: true);

		abilityHandle.Should().NotBeNull();
		entity.Abilities.GrantedAbilities.Should().ContainSingle();
		abilityHandle.IsActive.Should().BeTrue();
	}

	[Fact]
	[Trait("TryActivateOnGrant", null)]
	public void Effect_inhibited_at_grant_does_not_try_to_activate_ability()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);

		AbilityData abilityData = CreateAbilityData(
			"Fireball",
			[new ScalableFloat(3f)],
			["simple.tag"],
			"TestAttributeSet.Attribute90",
			new ScalableFloat(-1));

		TagContainer? ignoreTags = Tag.RequestTag(_tagsManager, "Tag").GetSingleTagContainer();
		ignoreTags.Should().NotBeNull();

		// Apply the inhibiting tag before granting the ability
		CreateAndApplyTagEffect(entity, ignoreTags);

		AbilityHandle? abilityHandle = SetupAbility(
			entity,
			abilityData,
			new ScalableInt(1),
			out _,
			extraComponent: new TargetTagRequirementsEffectComponent(
				ongoingTagRequirements: new TagRequirements(IgnoreTags: ignoreTags)),
			tryActivateOnGrant: true);

		abilityHandle.Should().NotBeNull();
		entity.Abilities.GrantedAbilities.Should().ContainSingle();
		abilityHandle.IsInhibited.Should().BeTrue();
		abilityHandle.IsActive.Should().BeFalse();
	}

	[Fact]
	[Trait("TryActivateOnEnable", null)]
	public void Effect_enabled_from_inhibition_with_TryActivateOnEnable_activates_ability()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);

		AbilityData abilityData = CreateAbilityData(
			"Fireball",
			[new ScalableFloat(3f)],
			["simple.tag"],
			"TestAttributeSet.Attribute90",
			new ScalableFloat(-1));

		TagContainer? ignoreTags = Tag.RequestTag(_tagsManager, "Tag").GetSingleTagContainer();
		ignoreTags.Should().NotBeNull();

		// Apply the inhibiting tag before granting the ability
		ActiveEffectHandle? tagEffectHandle = CreateAndApplyTagEffect(entity, ignoreTags);

		AbilityHandle? abilityHandle = SetupAbility(
			entity,
			abilityData,
			new ScalableInt(1),
			out _,
			extraComponent: new TargetTagRequirementsEffectComponent(
				ongoingTagRequirements: new TagRequirements(IgnoreTags: ignoreTags)),
			tryActivateOnEnable: true);

		abilityHandle.Should().NotBeNull();
		abilityHandle.IsInhibited.Should().BeTrue();
		abilityHandle.IsActive.Should().BeFalse();

		// Remove the inhibiting tag to enable the effect
		entity.EffectsManager.RemoveEffect(tagEffectHandle!);

		abilityHandle.IsInhibited.Should().BeFalse();
		abilityHandle.IsActive.Should().BeTrue();
	}

	[Fact]
	[Trait("TryActivateOnEnable", null)]
	public void Effect_enabled_from_inhibition_without_TryActivateOnEnable_does_not_activate_ability()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);

		AbilityData abilityData = CreateAbilityData(
			"Fireball",
			[new ScalableFloat(3f)],
			["simple.tag"],
			"TestAttributeSet.Attribute90",
			new ScalableFloat(-1));

		TagContainer? ignoreTags = Tag.RequestTag(_tagsManager, "Tag").GetSingleTagContainer();
		ignoreTags.Should().NotBeNull();

		// Apply the inhibiting tag before granting the ability
		ActiveEffectHandle? tagEffectHandle = CreateAndApplyTagEffect(entity, ignoreTags);

		AbilityHandle? abilityHandle = SetupAbility(
			entity,
			abilityData,
			new ScalableInt(1),
			out _,
			extraComponent: new TargetTagRequirementsEffectComponent(
				ongoingTagRequirements: new TagRequirements(IgnoreTags: ignoreTags)),
			tryActivateOnEnable: false);

		abilityHandle.Should().NotBeNull();
		abilityHandle.IsInhibited.Should().BeTrue();
		abilityHandle.IsActive.Should().BeFalse();

		// Remove the inhibiting tag to enable the effect
		entity.EffectsManager.RemoveEffect(tagEffectHandle!);

		abilityHandle.IsInhibited.Should().BeFalse();
		abilityHandle.IsActive.Should().BeFalse();
	}

	[Fact]
	[Trait("TryActivateOnGrant", null)]
	public void TryActivateOnGrant_does_not_activate_if_CanActivate_fails()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);

		// Create ability that requires a tag that the entity doesn't have
		AbilityData abilityData = CreateAbilityData(
			"Fireball",
			[new ScalableFloat(3f)],
			["simple.tag"],
			"TestAttributeSet.Attribute90",
			new ScalableFloat(-1),
			activationRequiredTags: new TagContainer(
				_tagsManager, TestUtils.StringToTag(_tagsManager, ["tag"])));

		AbilityHandle? abilityHandle = SetupAbility(
			entity,
			abilityData,
			new ScalableInt(1),
			out _,
			tryActivateOnGrant: true);

		abilityHandle.Should().NotBeNull();
		entity.Abilities.GrantedAbilities.Should().ContainSingle();

		// Ability should be granted but not active because CanActivate fails (required tag)
		abilityHandle.IsActive.Should().BeFalse();
	}

	[Fact]
	[Trait("TryActivateOnGrant", null)]
	public void Both_TryActivateOnGrant_and_TryActivateOnEnable_work_together()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);

		AbilityData abilityData = CreateAbilityData(
			"Fireball",
			[new ScalableFloat(3f)],
			["simple.tag"],
			"TestAttributeSet.Attribute90",
			new ScalableFloat(-1));

		TagContainer? ignoreTags = Tag.RequestTag(_tagsManager, "Tag").GetSingleTagContainer();
		ignoreTags.Should().NotBeNull();

		// Grant ability without inhibition should activate on grant
		AbilityHandle? abilityHandle = SetupAbility(
			entity,
			abilityData,
			new ScalableInt(1),
			out _,
			extraComponent: new TargetTagRequirementsEffectComponent(
				ongoingTagRequirements: new TagRequirements(IgnoreTags: ignoreTags)),
			tryActivateOnGrant: true,
			tryActivateOnEnable: true);

		abilityHandle.Should().NotBeNull();
		abilityHandle.IsActive.Should().BeTrue();

		// Cancel the ability
		abilityHandle.Cancel();
		abilityHandle.IsActive.Should().BeFalse();

		// Inhibit the effect
		ActiveEffectHandle? tagEffectHandle = CreateAndApplyTagEffect(entity, ignoreTags);
		abilityHandle.IsInhibited.Should().BeTrue();

		// Remove inhibition - should activate on enable
		entity.EffectsManager.RemoveEffect(tagEffectHandle!);
		abilityHandle.IsInhibited.Should().BeFalse();
		abilityHandle.IsActive.Should().BeTrue();
	}

	[Fact]
	[Trait("TryActivateOnEnable", null)]
	public void TryActivateOnEnable_does_not_activate_if_CanActivate_fails()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);

		TagContainer? requiredTag = Tag.RequestTag(_tagsManager, "other.tag").GetSingleTagContainer();
		requiredTag.Should().NotBeNull();

		// Create ability that requires a tag that the entity doesn't have
		AbilityData abilityData = CreateAbilityData(
			"Fireball",
			[new ScalableFloat(3f)],
			["simple.tag"],
			"TestAttributeSet.Attribute90",
			new ScalableFloat(-1),
			activationRequiredTags: requiredTag);

		TagContainer? ignoreTags = Tag.RequestTag(_tagsManager, "Tag").GetSingleTagContainer();
		ignoreTags.Should().NotBeNull();

		// Apply the inhibiting tag before granting the ability
		ActiveEffectHandle? tagEffectHandle = CreateAndApplyTagEffect(entity, ignoreTags);

		AbilityHandle? abilityHandle = SetupAbility(
			entity,
			abilityData,
			new ScalableInt(1),
			out _,
			extraComponent: new TargetTagRequirementsEffectComponent(
				ongoingTagRequirements: new TagRequirements(IgnoreTags: ignoreTags)),
			tryActivateOnEnable: true);

		abilityHandle.Should().NotBeNull();
		abilityHandle.IsInhibited.Should().BeTrue();
		abilityHandle.IsActive.Should().BeFalse();

		// Remove the inhibiting tag to enable the effect
		entity.EffectsManager.RemoveEffect(tagEffectHandle!);

		// Ability should not activate because CanActivate fails (missing required tag)
		abilityHandle.IsInhibited.Should().BeFalse();
		abilityHandle.IsActive.Should().BeFalse();
	}

	[Fact]
	[Trait("Cleanup", null)]
	public void Removed_ability_with_TagAdded_trigger_does_not_activate_after_removal()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);

		var triggerTag = Tag.RequestTag(_tagsManager, "simple.tag");

		int activationCount = 0;

		AbilityData abilityData = new(
			"Triggered Ability",
			instancingPolicy: AbilityInstancingPolicy.PerEntity,
			abilityTriggerData: AbilityTriggerData.ForTagAdded(triggerTag),
			behaviorFactory: () => new CountingAbilityBehavior(() => activationCount++));

		// Grant the ability via effect
		var grantConfig = new GrantAbilityConfig(
			abilityData,
			new ScalableInt(1),
			AbilityDeactivationPolicy.CancelImmediately,
			AbilityDeactivationPolicy.CancelImmediately);

		var grantEffectData = new EffectData(
			"Grant Ability",
			new DurationData(DurationType.Infinite),
			effectComponents: [new GrantAbilityEffectComponent([grantConfig])]);

		var effect = new Effect(grantEffectData, new EffectOwnership(entity, entity));
		ActiveEffectHandle? effectHandle = entity.EffectsManager.ApplyEffect(effect);

		AbilityHandle abilityHandle = effectHandle!.GetComponent<GrantAbilityEffectComponent>()!.GrantedAbilities[0];
		abilityHandle.IsValid.Should().BeTrue();

		// Create an effect that adds the trigger tag
		TagContainer? triggerTagContainer = triggerTag.GetSingleTagContainer();
		var tagEffectData = new EffectData(
			"Add Trigger Tag",
			new DurationData(DurationType.Infinite),
			effectComponents: [new ModifierTagsEffectComponent(triggerTagContainer!)]);

		var tagEffect = new Effect(tagEffectData, new EffectOwnership(entity, entity));

		// Add tag to trigger the ability
		ActiveEffectHandle? tagEffectHandle = entity.EffectsManager.ApplyEffect(tagEffect);
		activationCount.Should().Be(1);

		// Remove the tag
		entity.EffectsManager.RemoveEffect(tagEffectHandle!);

		// Remove the granting effect (removes the ability)
		entity.EffectsManager.RemoveEffect(effectHandle);
		abilityHandle.IsValid.Should().BeFalse();

		// Add tag again, this should NOT trigger the ability since it's been removed
		entity.EffectsManager.ApplyEffect(tagEffect);
		activationCount.Should().Be(1); // Should still be 1, not 2
	}

	[Fact]
	[Trait("Cleanup", null)]
	public void Removed_ability_with_TagPresent_trigger_does_not_activate_after_removal()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);

		var triggerTag = Tag.RequestTag(_tagsManager, "simple.tag");

		int activationCount = 0;

		AbilityData abilityData = new(
			"Triggered Ability",
			instancingPolicy: AbilityInstancingPolicy.PerEntity,
			abilityTriggerData: AbilityTriggerData.ForTagPresent(triggerTag),
			behaviorFactory: () => new CountingAbilityBehavior(() => activationCount++));

		// Grant the ability via effect
		var grantConfig = new GrantAbilityConfig(
			abilityData,
			new ScalableInt(1),
			AbilityDeactivationPolicy.CancelImmediately,
			AbilityDeactivationPolicy.CancelImmediately);

		var grantEffectData = new EffectData(
			"Grant Ability",
			new DurationData(DurationType.Infinite),
			effectComponents: [new GrantAbilityEffectComponent([grantConfig])]);

		var effect = new Effect(grantEffectData, new EffectOwnership(entity, entity));
		ActiveEffectHandle? effectHandle = entity.EffectsManager.ApplyEffect(effect);

		AbilityHandle abilityHandle = effectHandle!.GetComponent<GrantAbilityEffectComponent>()!.GrantedAbilities[0];
		abilityHandle.IsValid.Should().BeTrue();

		// Create an effect that adds the trigger tag
		TagContainer? triggerTagContainer = triggerTag.GetSingleTagContainer();
		var tagEffectData = new EffectData(
			"Add Trigger Tag",
			new DurationData(DurationType.Infinite),
			effectComponents: [new ModifierTagsEffectComponent(triggerTagContainer!)]);

		var tagEffect = new Effect(tagEffectData, new EffectOwnership(entity, entity));

		// Add tag to trigger the ability
		ActiveEffectHandle? tagEffectHandle = entity.EffectsManager.ApplyEffect(tagEffect);
		activationCount.Should().Be(1);

		// Remove the tag (this will cancel the ability for TagPresent)
		entity.EffectsManager.RemoveEffect(tagEffectHandle!);

		// Remove the granting effect (removes the ability)
		entity.EffectsManager.RemoveEffect(effectHandle);
		abilityHandle.IsValid.Should().BeFalse();

		// Add tag again, this should NOT trigger the ability since it's been removed
		entity.EffectsManager.ApplyEffect(tagEffect);
		activationCount.Should().Be(1); // Should still be 1, not 2
	}

	[Fact]
	[Trait("Cleanup", null)]
	public void Removed_ability_with_Event_trigger_does_not_activate_after_removal()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);

		var eventTag = Tag.RequestTag(_tagsManager, "simple.tag");

		int activationCount = 0;

		AbilityData abilityData = new(
			"Triggered Ability",
			instancingPolicy: AbilityInstancingPolicy.PerEntity,
			abilityTriggerData: AbilityTriggerData.ForEvent(eventTag),
			behaviorFactory: () => new CountingAbilityBehavior(() => activationCount++));

		// Grant the ability via effect
		var grantConfig = new GrantAbilityConfig(
			abilityData,
			new ScalableInt(1),
			AbilityDeactivationPolicy.CancelImmediately,
			AbilityDeactivationPolicy.CancelImmediately);

		var grantEffectData = new EffectData(
			"Grant Ability",
			new DurationData(DurationType.Infinite),
			effectComponents: [new GrantAbilityEffectComponent([grantConfig])]);

		var effect = new Effect(grantEffectData, new EffectOwnership(entity, entity));
		ActiveEffectHandle? effectHandle = entity.EffectsManager.ApplyEffect(effect);

		AbilityHandle abilityHandle = effectHandle!.GetComponent<GrantAbilityEffectComponent>()!.GrantedAbilities[0];
		abilityHandle.IsValid.Should().BeTrue();

		// Raise event to trigger the ability
		entity.Events.Raise(new EventData
		{
			EventTags = eventTag.GetSingleTagContainer()!,
			Source = entity,
			Target = entity,
		});
		activationCount.Should().Be(1);

		// Remove the granting effect (removes the ability)
		entity.EffectsManager.RemoveEffect(effectHandle);
		abilityHandle.IsValid.Should().BeFalse();

		// Raise event again, this should NOT trigger the ability since it's been removed
		entity.Events.Raise(new EventData
		{
			EventTags = eventTag.GetSingleTagContainer()!,
			Source = entity,
			Target = entity,
		});

		activationCount.Should().Be(1); // Should still be 1, not 2
	}

	[Fact]
	[Trait("Cleanup", null)]
	public void Removed_ability_with_typed_Event_trigger_does_not_activate_after_removal()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);

		var eventTag = Tag.RequestTag(_tagsManager, "simple.tag");

		int activationCount = 0;

		AbilityData abilityData = new(
			"Triggered Ability",
			instancingPolicy: AbilityInstancingPolicy.PerEntity,
			abilityTriggerData: AbilityTriggerData.ForEvent<int>(eventTag),
			behaviorFactory: () => new CountingAbilityBehavior(() => activationCount++));

		// Grant the ability via effect
		var grantConfig = new GrantAbilityConfig(
			abilityData,
			new ScalableInt(1),
			AbilityDeactivationPolicy.CancelImmediately,
			AbilityDeactivationPolicy.CancelImmediately);

		var grantEffectData = new EffectData(
			"Grant Ability",
			new DurationData(DurationType.Infinite),
			effectComponents: [new GrantAbilityEffectComponent([grantConfig])]);

		var effect = new Effect(grantEffectData, new EffectOwnership(entity, entity));
		ActiveEffectHandle? effectHandle = entity.EffectsManager.ApplyEffect(effect);

		AbilityHandle abilityHandle = effectHandle!.GetComponent<GrantAbilityEffectComponent>()!.GrantedAbilities[0];
		abilityHandle.IsValid.Should().BeTrue();

		// Raise typed event to trigger the ability
		entity.Events.Raise(new EventData<int>
		{
			EventTags = eventTag.GetSingleTagContainer()!,
			Source = entity,
			Target = entity,
			Payload = 42,
		});
		activationCount.Should().Be(1);

		// Remove the granting effect (removes the ability)
		entity.EffectsManager.RemoveEffect(effectHandle);
		abilityHandle.IsValid.Should().BeFalse();

		// Raise typed event again, this should NOT trigger the ability since it's been removed
		entity.Events.Raise(new EventData<int>
		{
			EventTags = eventTag.GetSingleTagContainer()!,
			Source = entity,
			Target = entity,
			Payload = 100,
		});

		activationCount.Should().Be(1); // Should still be 1, not 2
	}

	private static AbilityHandle? SetupAbility(
		TestEntity targetEntity,
		AbilityData abilityData,
		ScalableInt abilityLevelScaling,
		out ActiveEffectHandle? effectHandle,
		AbilityDeactivationPolicy grantedAbilityRemovalPolicy = AbilityDeactivationPolicy.CancelImmediately,
		AbilityDeactivationPolicy grantedAbilityInhibitionPolicy = AbilityDeactivationPolicy.CancelImmediately,
		IForgeEntity? sourceEntity = null,
		DurationData? durationData = null,
		PeriodicData? periodicData = null,
		IEffectComponent? extraComponent = null,
		int effectLevel = 1,
		bool tryActivateOnGrant = false,
		bool tryActivateOnEnable = false,
		LevelComparison levelOverridePolicy = LevelComparison.Higher)
	{
		GrantAbilityConfig grantAbilityConfig = new(
			abilityData,
			abilityLevelScaling,
			grantedAbilityRemovalPolicy,
			grantedAbilityInhibitionPolicy,
			tryActivateOnGrant,
			tryActivateOnEnable,
			levelOverridePolicy);

		Effect grantAbilityEffect = CreateAbilityApplierEffect(
			"Grant Ability Effect",
			grantAbilityConfig,
			sourceEntity,
			durationData,
			periodicData,
			extraComponent,
			effectLevel);

		effectHandle = targetEntity.EffectsManager.ApplyEffect(grantAbilityEffect);

		targetEntity.Abilities.TryGetAbility(abilityData, out AbilityHandle? abilityHandle, sourceEntity);
		return abilityHandle;
	}

	private static Effect CreateAbilityApplierEffect(
		string effectName,
		GrantAbilityConfig grantAbilityConfig,
		IForgeEntity? sourceEntity,
		DurationData? durationData,
		PeriodicData? periodicData,
		IEffectComponent? extraComponent,
		int effectLevel)
	{
		durationData ??= new DurationData(DurationType.Infinite);

		List<IEffectComponent> effectComponents = [new GrantAbilityEffectComponent([grantAbilityConfig])];

		if (extraComponent is not null)
		{
			effectComponents.Add(extraComponent);
		}

		var grantAbilityEffectData = new EffectData(
			effectName,
			durationData.Value,
			periodicData: periodicData,
			effectComponents: [.. effectComponents]);

		return new Effect(
			grantAbilityEffectData,
			new EffectOwnership(null, sourceEntity),
			effectLevel);
	}

	private static ActiveEffectHandle? CreateAndApplyTagEffect(TestEntity entity, TagContainer tags)
	{
		var tagEffectData = new EffectData(
			"Tag Effect",
			new DurationData(DurationType.Infinite),
			effectComponents: [new ModifierTagsEffectComponent(tags)]);

		var tagEffect = new Effect(
			tagEffectData,
			new EffectOwnership(entity, null));

		return entity.EffectsManager.ApplyEffect(tagEffect);
	}

	// Costs 10 and cools down for 3 seconds at the first level, and that much more at each level from there. The
	// cooldown adds its level to another attribute, and follows the ability to a new level.
	private AbilityData CreateLevelingAbility()
	{
		var perLevel = new Curve([new CurveKey(1, 1), new CurveKey(2, 2), new CurveKey(3, 3)]);
		var cooldown = new EffectData(
			"Cooldown",
			new DurationData(
				DurationType.HasDuration,
				new ModifierMagnitude(MagnitudeCalculationType.ScalableFloat, new ScalableFloat(3f, perLevel))),
			[
				new Modifier(
					"TestAttributeSet.Attribute2",
					ModifierOperation.FlatBonus,
					new ModifierMagnitude(MagnitudeCalculationType.ScalableFloat, new ScalableFloat(1f, perLevel))),
			],
			snapshotLevel: false,
			effectComponents:
			[
				new ModifierTagsEffectComponent(Tag.RequestTag(_tagsManager, "simple.tag").GetSingleTagContainer()!),
			]);
		var cost = new EffectData(
			"Cost",
			new DurationData(DurationType.Instant),
			[
				new Modifier(
					"TestAttributeSet.Attribute90",
					ModifierOperation.FlatBonus,
					new ModifierMagnitude(MagnitudeCalculationType.ScalableFloat, new ScalableFloat(-10, perLevel))),
			]);

		return new AbilityData("Fireball", cost, [cooldown]);
	}

	private TagContainer TagsOf(params string[] tagKeys)
	{
		return new TagContainer(_tagsManager, TestUtils.StringToTag(_tagsManager, tagKeys));
	}

	// Grants a cooldown-free ability carrying the given ability tags and activates it, so cancellation tests only have
	// to reason about the tag filtering.
	private AbilityHandle ActivateTaggedAbility(TestEntity entity, string abilityName, string[] abilityTagKeys)
	{
		AbilityData abilityData = CreateAbilityData(
			abilityName,
			[],
			[],
			"TestAttributeSet.Attribute5",
			new ScalableFloat(-1),
			abilityTags: abilityTagKeys.Length > 0 ? TagsOf(abilityTagKeys) : null);

		AbilityHandle? handle = SetupAbility(entity, abilityData, new ScalableInt(1), out _);

		handle.Should().NotBeNull();
		handle.TryActivate(out AbilityActivationFailures failureFlags).Should().BeTrue();
		failureFlags.Should().Be(AbilityActivationFailures.None);
		handle.IsActive.Should().BeTrue();

		return handle;
	}

	private AbilityData CreateAbilityData(
		string abilityName,
		ScalableFloat[] cooldownDurations,
		string[] cooldownTags,
		string costAttribute,
		ScalableFloat costAmount,
		TagContainer? abilityTags = null,
		AbilityInstancingPolicy instancingPolicy = AbilityInstancingPolicy.PerEntity,
		bool retriggerInstancedAbility = false,
		AbilityTriggerData? abilityTriggerData = null,
		TagContainer? cancelAbilitiesWithTag = null,
		TagContainer? blockAbilitiesWithTag = null,
		TagContainer? activationOwnedTags = null,
		TagContainer? activationRequiredTags = null,
		TagContainer? activationBlockedTags = null,
		TagContainer? sourceRequiredTags = null,
		TagContainer? sourceBlockedTags = null,
		TagContainer? targetRequiredTags = null,
		TagContainer? targetBlockedTags = null)
	{
		var cooldownEffectData = new EffectData[cooldownDurations.Length];

		for (int i = 0; i < cooldownDurations.Length; i++)
		{
			cooldownEffectData[i] = new EffectData(
				"Fireball Cooldown",
				new DurationData(
					DurationType.HasDuration,
					new ModifierMagnitude(MagnitudeCalculationType.ScalableFloat, cooldownDurations[i])),
				effectComponents:
				[
					new ModifierTagsEffectComponent(
						new TagContainer(_tagsManager, TestUtils.StringToTag(_tagsManager, [cooldownTags[i]]))),
				]);
		}

		var costEffectData = new EffectData(
			"Fireball Cost",
			new DurationData(DurationType.Instant),
			[
				new Modifier(
					costAttribute,
					ModifierOperation.FlatBonus,
					new ModifierMagnitude(MagnitudeCalculationType.ScalableFloat, costAmount)),
			]);

		return new(
			abilityName,
			costEffectData,
			cooldownEffectData,
			abilityTags: abilityTags,
			instancingPolicy: instancingPolicy,
			retriggerInstancedAbility: retriggerInstancedAbility,
			abilityTriggerData: abilityTriggerData,
			cancelAbilitiesWithTag: cancelAbilitiesWithTag,
			blockAbilitiesWithTag: blockAbilitiesWithTag,
			activationOwnedTags: activationOwnedTags,
			activationRequiredTags: activationRequiredTags,
			activationBlockedTags: activationBlockedTags,
			sourceRequiredTags: sourceRequiredTags,
			sourceBlockedTags: sourceBlockedTags,
			targetRequiredTags: targetRequiredTags,
			targetBlockedTags: targetBlockedTags);
	}

	private sealed class RunBehavior(int run, Action<int> onStarted, Action<int> onEnded) : IAbilityBehavior
	{
		public void OnStarted(AbilityBehaviorContext context)
		{
			onStarted(run);
		}

		public void OnEnded(AbilityBehaviorContext context)
		{
			onEnded(run);
		}
	}

	private sealed class CountingAbilityBehavior(
		Action onStarted,
		bool endsAtOnce = true,
		Action? onEnded = null) : IAbilityBehavior
	{
		private readonly Action _onStarted = onStarted;
		private readonly bool _endsAtOnce = endsAtOnce;
		private readonly Action? _onEnded = onEnded;

		public void OnStarted(AbilityBehaviorContext context)
		{
			_onStarted();

			if (_endsAtOnce)
			{
				context.InstanceHandle.End();
			}
		}

		public void OnEnded(AbilityBehaviorContext context)
		{
			_onEnded?.Invoke();
		}
	}
}
