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
using Gamesmiths.Forge.Events;
using Gamesmiths.Forge.Tags;
using Gamesmiths.Forge.Tests.Helpers;

namespace Gamesmiths.Forge.Tests.Abilities;

public class AbilityBehaviorTests(TagsAndCuesFixture fixture) : IClassFixture<TagsAndCuesFixture>
{
	private readonly TagsManager _tagsManager = fixture.TagsManager;
	private readonly CuesManager _cuesManager = fixture.CuesManager;

	[Fact]
	[Trait("Lifecycle", null)]
	public void Behavior_OnStarted_and_OnEnded_are_invoked_per_instance()
	{
		var entity = new TestEntity(_tagsManager, _cuesManager);
		var behavior = new TrackingBehavior();
		AbilityData data = CreateAbilityData("Tracked", behaviorFactory: () => behavior);
		AbilityHandle? handle = Grant(entity, data);
		handle.Should().NotBeNull();

		handle.TryActivate(out AbilityActivationFailures failureFlags).Should().BeTrue();
		failureFlags.Should().Be(AbilityActivationFailures.None);
		behavior.StartCount.Should().Be(1);
		behavior.EndCount.Should().Be(0);

		handle.Cancel();
		behavior.StartCount.Should().Be(1);
		behavior.EndCount.Should().Be(1);
	}

	[Fact]
	[Trait("Multiple Instances", null)]
	public void PerExecution_creates_distinct_behavior_instances()
	{
		var entity = new TestEntity(_tagsManager, _cuesManager);
		var behaviors = new List<TrackingBehavior>();
		AbilityData data = CreateAbilityData(
			"Multi",
			behaviorFactory: () =>
			{
				var trackingBehavior = new TrackingBehavior();
				behaviors.Add(trackingBehavior);
				return trackingBehavior;
			},
			instancingPolicy: AbilityInstancingPolicy.PerExecution);
		AbilityHandle? handle = Grant(entity, data);
		handle.Should().NotBeNull();

		handle.TryActivate(out _).Should().BeTrue();
		handle.TryActivate(out _).Should().BeTrue();
		handle.TryActivate(out _).Should().BeTrue();
		behaviors.Should().HaveCount(3);
		behaviors.Sum(x => x.StartCount).Should().Be(3);
		behaviors.Sum(x => x.EndCount).Should().Be(0);

		handle.Cancel();
		behaviors.Sum(x => x.EndCount).Should().Be(3);
	}

	[Fact]
	[Trait("Multiple Instances", null)]
	public void Blocked_ability_tags_are_removed_only_after_last_instance_ends()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);
		var behaviors = new List<TrackingBehavior>();

		var redTags = new TagContainer(_tagsManager, TestUtils.StringToTag(_tagsManager, ["color.red"]));

		AbilityData blocker = CreateAbilityData(
			"BlockerMulti",
			behaviorFactory: () =>
			{
				var trackingBehavior = new TrackingBehavior();
				behaviors.Add(trackingBehavior);
				return trackingBehavior;
			},
			instancingPolicy: AbilityInstancingPolicy.PerExecution,
			blockAbilitiesWithTag: redTags);

		AbilityData blocked = CreateAbilityData(
			"BlockedRed",
			abilityTags: redTags);

		AbilityHandle? blockerHandle = Grant(entity, blocker);
		AbilityHandle? blockedHandle = Grant(entity, blocked);

		blockerHandle!.TryActivate(out _).Should().BeTrue();
		blockerHandle.TryActivate(out _).Should().BeTrue();

		// While any blocker instance active, blocked ability cannot activate.
		blockedHandle!.TryActivate(out AbilityActivationFailures failureFlags).Should().BeFalse();
		failureFlags.Should().Be(AbilityActivationFailures.BlockedByTags);
		blockedHandle.IsActive.Should().BeFalse();

		// End one blocker instance; still blocked.
		behaviors[0].End();
		blockedHandle.TryActivate(out failureFlags).Should().BeFalse();
		failureFlags.Should().Be(AbilityActivationFailures.BlockedByTags);
		blockedHandle.IsActive.Should().BeFalse();

		// End last blocker instance; now unblocked.
		behaviors[1].End();
		blockedHandle.TryActivate(out failureFlags).Should().BeTrue();
		failureFlags.Should().Be(AbilityActivationFailures.None);
		blockedHandle.IsActive.Should().BeTrue();
	}

	[Fact]
	[Trait("Multiple Instances", null)]
	public void Activation_owned_tags_are_applied_on_activation_and_removed_after_last_instance_ends()
	{
		TestEntity entity = new(_tagsManager, _cuesManager);
		var behaviors = new List<TrackingBehavior>();

		var ownedTags = new TagContainer(_tagsManager, TestUtils.StringToTag(_tagsManager, ["tag"]));

		AbilityData abilityWithOwned = CreateAbilityData(
			"OwnedTagsAbility",
			behaviorFactory: () =>
			{
				var trackingBehavior = new TrackingBehavior();
				behaviors.Add(trackingBehavior);
				return trackingBehavior;
			},
			instancingPolicy: AbilityInstancingPolicy.PerExecution,
			activationOwnedTags: ownedTags);

		AbilityHandle? handle = Grant(entity, abilityWithOwned);

		handle!.TryActivate(out _).Should().BeTrue();
		handle.TryActivate(out _).Should().BeTrue();
		handle.TryActivate(out _).Should().BeTrue();

		entity.Tags.AllTags.HasAll(ownedTags).Should().BeTrue();

		behaviors[0].End();
		entity.Tags.AllTags.HasAll(ownedTags).Should().BeTrue();

		behaviors[1].End();
		behaviors[2].End();
		entity.Tags.AllTags.HasAny(ownedTags).Should().BeFalse();
	}

	[Fact]
	[Trait("Retrigger", null)]
	public void PerEntity_retrigger_invokes_previous_OnEnded_before_new_OnStarted()
	{
		var entity = new TestEntity(_tagsManager, _cuesManager);
		bool endedBeforeNew = false;
		TrackingBehavior? previous = null;

		AbilityData data = CreateAbilityData(
			"Retriggered",
			behaviorFactory: () =>
			{
				var behavior = new TrackingBehavior(() =>
				{
					if (previous?.EndCount == 1)
					{
						endedBeforeNew = true;
					}
				});

				previous ??= behavior;
				return behavior;
			},
			instancingPolicy: AbilityInstancingPolicy.PerEntity,
			retriggerInstancedAbility: true);

		AbilityHandle? handle = Grant(entity, data);
		handle.Should().NotBeNull();

		handle.TryActivate(out _).Should().BeTrue();

		// Second activation retriggers: ability should call previous.OnEnded() before new.OnStarted().
		handle.TryActivate(out _).Should().BeTrue();

		endedBeforeNew.Should().BeTrue("the previous instance should have ended before the new one started");
	}

	[Fact]
	[Trait("Context", null)]
	public void Context_provides_expected_values()
	{
		var source = new TestEntity(_tagsManager, _cuesManager);
		var target = new TestEntity(_tagsManager, _cuesManager);
		AbilityBehaviorContext? captured = null;
		var behavior = new CallbackBehavior(x => captured = x);

		AbilityData data = CreateAbilityData("ContextTest", behaviorFactory: () => behavior);
		AbilityHandle? handle = Grant(target, data, sourceEntity: source);
		handle.Should().NotBeNull();

		handle.TryActivate(out AbilityActivationFailures failureFlags, target).Should().BeTrue();
		failureFlags.Should().Be(AbilityActivationFailures.None);
		captured.Should().NotBeNull();
		captured.Owner.Should().Be(target);
		captured.Source.Should().Be(source);
		captured.Target.Should().Be(target);
		captured.Level.Should().Be(handle.Level);
		captured.AbilityHandle.Should().Be(handle);
		captured.InstanceHandle.IsActive.Should().BeTrue();
	}

	[Fact]
	[Trait("EndInsideStart", null)]
	public void Behavior_can_end_instance_during_OnStarted()
	{
		var entity = new TestEntity(_tagsManager, _cuesManager);
		var behavior = new CallbackBehavior(x => x.InstanceHandle.End());

		AbilityData data = CreateAbilityData("EndInsideStart", behaviorFactory: () => behavior);
		AbilityHandle? handle = Grant(entity, data);
		handle.Should().NotBeNull();

		handle.TryActivate(out AbilityActivationFailures failureFlags).Should().BeTrue();
		failureFlags.Should().Be(AbilityActivationFailures.None);
		handle.IsActive.Should().BeFalse();
	}

	[Fact]
	[Trait("TryCommitAbility", null)]
	public void Behavior_commits_cooldown_and_cost_on_start()
	{
		var entity = new TestEntity(_tagsManager, _cuesManager);
		var behavior = new CallbackBehavior(x => x.AbilityHandle.TryCommitAbility());

		AbilityData data = CreateAbilityData(
			"CommitOnStart",
			behaviorFactory: () => behavior,
			instancingPolicy: AbilityInstancingPolicy.PerExecution,
			cooldownSeconds: 2f,
			costMagnitude: -5f);
		int baseBefore = entity.Attributes["TestAttributeSet.Attribute90"].BaseValue;
		AbilityHandle? handle = Grant(entity, data);
		handle.Should().NotBeNull();

		handle.TryActivate(out AbilityActivationFailures failureFlags).Should().BeTrue();
		failureFlags.Should().Be(AbilityActivationFailures.None);

		entity.Attributes["TestAttributeSet.Attribute90"].BaseValue.Should().Be(baseBefore - 5);

		// Attempt re-activate during cooldown should fail.
		handle.TryActivate(out failureFlags).Should().BeFalse();
		failureFlags.Should().Be(AbilityActivationFailures.Cooldown);

		// Advance time until cooldown expires.
		entity.EffectsManager.UpdateEffects(2f);
		handle.TryActivate(out failureFlags).Should().BeTrue();
		failureFlags.Should().Be(AbilityActivationFailures.None);
	}

	[Fact]
	[Trait("ExceptionStart", null)]
	public void Exception_in_OnStarted_cancels_instance_and_does_not_crash()
	{
		var entity = new TestEntity(_tagsManager, _cuesManager);
		var behavior = new ExceptionBehaviorOnStart();

		AbilityData data = CreateAbilityData("ThrowStart", behaviorFactory: () => behavior);
		AbilityHandle? handle = Grant(entity, data);
		handle.Should().NotBeNull();

		// Activation returns success (instance created then canceled).
		handle.TryActivate(out _).Should().BeTrue();
		handle.IsActive.Should().BeFalse();
		behavior.StartAttempts.Should().Be(1);
	}

	[Fact]
	[Trait("ExceptionEnd", null)]
	public void Exception_in_OnEnded_does_not_prevent_deactivation()
	{
		var entity = new TestEntity(_tagsManager, _cuesManager);
		var behavior = new ExceptionBehaviorOnEnd();

		AbilityData data = CreateAbilityData("ThrowEnd", behaviorFactory: () => behavior);
		AbilityHandle? handle = Grant(entity, data);
		handle.Should().NotBeNull();

		handle.TryActivate(out _).Should().BeTrue();
		handle.IsActive.Should().BeTrue();

		handle.Cancel();
		behavior.EndAttempts.Should().Be(1);
		handle.IsActive.Should().BeFalse();
	}

	[Fact]
	[Trait("NullFactoryReturn", null)]
	public void Null_behavior_instance_is_ignored()
	{
		var entity = new TestEntity(_tagsManager, _cuesManager);
		AbilityData data = CreateAbilityData("NullBehavior", behaviorFactory: () =>
		{
#pragma warning disable CS8603 // Possible null reference return.
			return null;
#pragma warning restore CS8603 // Possible null reference return.
		});

		AbilityHandle? handle = Grant(entity, data);
		handle.Should().NotBeNull();

		handle.TryActivate(out _).Should().BeTrue();
		handle.IsActive.Should().BeTrue();

		handle.Cancel();
		handle.IsActive.Should().BeFalse();
	}

	[Fact]
	[Trait("Ability Ended Event", null)]
	public void OnAbilityEnded_fires_when_ability_instance_ends()
	{
		var entity = new TestEntity(_tagsManager, _cuesManager);
		var behavior = new TrackingBehavior();
		AbilityData data = CreateAbilityData("Tracked", behaviorFactory: () => behavior);
		AbilityHandle? handle = Grant(entity, data);
		handle.Should().NotBeNull();

		AbilityEndedData? capturedData = null;
		entity.Abilities.OnAbilityEnded += x => { capturedData = x; };

		handle.TryActivate(out AbilityActivationFailures failureFlags).Should().BeTrue();
		failureFlags.Should().Be(AbilityActivationFailures.None);
		behavior.StartCount.Should().Be(1);
		behavior.EndCount.Should().Be(0);

		behavior.End();
		behavior.StartCount.Should().Be(1);
		behavior.EndCount.Should().Be(1);

		// Verify event was fired
		capturedData.Should().NotBeNull();
		capturedData.Value.Ability.Should().Be(handle);
		capturedData.Value.WasCanceled.Should().BeFalse();
	}

	[Fact]
	[Trait("Ability Ended Event", null)]
	public void Ability_is_granted_and_activated_once()
	{
		var entity = new TestEntity(_tagsManager, _cuesManager);
		var behavior = new TrackingBehavior();

		AbilityData data = CreateAbilityData("Tracked", behaviorFactory: () => behavior);
		entity.Abilities.TryGrantAbilityAndActivateOnce(
			data,
			1,
			LevelComparison.None,
			out AbilityActivationFailures failureFlags,
			out AbilityHandle? grantedAbility).Should().BeTrue();

		failureFlags.Should().Be(AbilityActivationFailures.None);

		// The behavior keeps the instance running, so the transient grant is still in place.
		grantedAbility.Should().NotBeNull();
		entity.Abilities.GrantedAbilities.Should().ContainSingle();
		behavior.StartCount.Should().Be(1);
		behavior.EndCount.Should().Be(0);

		behavior.End();
		behavior.StartCount.Should().Be(1);
		behavior.EndCount.Should().Be(1);
		entity.Abilities.GrantedAbilities.Should().BeEmpty();
	}

	[Fact]
	[Trait("Ability Ended Event", null)]
	public void Ability_is_granted_and_activated_once_with_typed_data()
	{
		var entity = new TestEntity(_tagsManager, _cuesManager);
		TestActivationData? capturedData = null;

		AbilityData data = CreateAbilityData(
			"TypedProc",
			behaviorFactory: () => new TypedPayloadBehavior<TestActivationData>((_, x) => capturedData = x));

		entity.Abilities.TryGrantAbilityAndActivateOnce(
			data,
			1,
			LevelComparison.None,
			new TestActivationData("Proc", 7),
			out AbilityActivationFailures failureFlags,
			out AbilityHandle? grantedAbility).Should().BeTrue();

		failureFlags.Should().Be(AbilityActivationFailures.None);
		capturedData.Should().NotBeNull();
		capturedData.StringValue.Should().Be("Proc");
		capturedData.IntValue.Should().Be(7);

		// Transient grant: the behavior ends the instance, so the ability is removed again and the handle is freed
		// even though the activation succeeded.
		grantedAbility.Should().BeNull();
		entity.Abilities.GrantedAbilities.Should().BeEmpty();
	}

	[Fact]
	[Trait("CustomContext", null)]
	public void Activate_by_tag_passes_typed_data_to_matching_abilities()
	{
		var entity = new TestEntity(_tagsManager, _cuesManager);
		TagContainer abilityTags = new(_tagsManager, TestUtils.StringToTag(_tagsManager, ["color.red"]));
		TestActivationData? capturedData = null;

		AbilityData data = CreateAbilityData(
			"TaggedTyped",
			behaviorFactory: () => new TypedPayloadBehavior<TestActivationData>((_, x) => capturedData = x),
			abilityTags: abilityTags);

		Grant(entity, data).Should().NotBeNull();

		entity.Abilities.TryActivateAbilitiesByTag(
			abilityTags,
			null,
			new TestActivationData("ByTag", 3),
			out _).Should().BeTrue();

		capturedData.Should().NotBeNull();
		capturedData.StringValue.Should().Be("ByTag");
		capturedData.IntValue.Should().Be(3);
	}

	[Fact]
	[Trait("CustomContext", null)]
	public void Activate_by_tag_activates_abilities_that_do_not_accept_the_data()
	{
		var entity = new TestEntity(_tagsManager, _cuesManager);
		TagContainer abilityTags = new(_tagsManager, TestUtils.StringToTag(_tagsManager, ["color.red"]));

		AbilityBehaviorContext? matchingContext = null;
		var mismatchedBehavior = new TrackingBehavior();

		AbilityData matchingData = CreateAbilityData(
			"AcceptsData",
			behaviorFactory: () => new TypedPayloadBehavior<TestActivationData>((ctx, _) => matchingContext = ctx),
			abilityTags: abilityTags);

		// A behavior typed for a different payload, so the by-tag activation cannot hand it the data.
		AbilityData mismatchedData = CreateAbilityData(
			"IgnoresData",
			behaviorFactory: () => mismatchedBehavior,
			abilityTags: abilityTags);

		Grant(entity, matchingData).Should().NotBeNull();
		Grant(entity, mismatchedData).Should().NotBeNull();

		entity.Abilities.TryActivateAbilitiesByTag(
			abilityTags,
			null,
			new TestActivationData("Mixed", 1),
			out _).Should().BeTrue();

		// The matching ability received the typed context...
		matchingContext.Should().BeOfType<AbilityBehaviorContext<TestActivationData>>();

		// ...and the mismatched one still activated, just without the data.
		mismatchedBehavior.StartCount.Should().Be(1);
	}

	[Fact]
	[Trait("CustomContext", null)]
	public void Generic_activate_creates_typed_context_with_payload()
	{
		var entity = new TestEntity(_tagsManager, _cuesManager);
		AbilityBehaviorContext? capturedContext = null;

		AbilityData data = CreateAbilityData(
			"TypedContextAbility",
			behaviorFactory: () => new CallbackBehavior(ctx => capturedContext = ctx));

		AbilityHandle? handle = Grant(entity, data);
		handle.Should().NotBeNull();

		var activationData = new TestActivationData("TestValue", 42);
		handle.TryActivate(activationData, out AbilityActivationFailures failureFlags).Should().BeTrue();
		failureFlags.Should().Be(AbilityActivationFailures.None);

		capturedContext.Should().NotBeNull();
		capturedContext.Should().BeOfType<AbilityBehaviorContext<TestActivationData>>();

		var typedContext = (AbilityBehaviorContext<TestActivationData>)capturedContext;
		typedContext.Data.StringValue.Should().Be("TestValue");
		typedContext.Data.IntValue.Should().Be(42);
	}

	[Fact]
	[Trait("CustomContext", null)]
	public void Non_generic_activate_creates_base_context()
	{
		var entity = new TestEntity(_tagsManager, _cuesManager);
		AbilityBehaviorContext? capturedContext = null;

		AbilityData data = CreateAbilityData(
			"NoContextFactoryAbility",
			behaviorFactory: () => new CallbackBehavior(ctx => capturedContext = ctx));

		AbilityHandle? handle = Grant(entity, data);
		handle.Should().NotBeNull();

		handle.TryActivate(out AbilityActivationFailures failureFlags).Should().BeTrue();
		failureFlags.Should().Be(AbilityActivationFailures.None);

		capturedContext.Should().NotBeNull();
		capturedContext.Should().BeOfType<AbilityBehaviorContext>();
	}

	[Fact]
	[Trait("CustomContext", null)]
	public void Value_type_payload_is_preserved_in_context()
	{
		var entity = new TestEntity(_tagsManager, _cuesManager);
		AbilityBehaviorContext? capturedContext = null;

		AbilityData data = CreateAbilityData(
			"ValueTypeContextAbility",
			behaviorFactory: () => new CallbackBehavior(ctx => capturedContext = ctx));

		AbilityHandle? handle = Grant(entity, data);
		handle.Should().NotBeNull();

		var activationData = new ValueTypeActivationData(1.5f, 2.5f, 3.5f);
		handle.TryActivate(activationData, out AbilityActivationFailures failureFlags).Should().BeTrue();
		failureFlags.Should().Be(AbilityActivationFailures.None);

		capturedContext.Should().NotBeNull();
		capturedContext.Should().BeOfType<AbilityBehaviorContext<ValueTypeActivationData>>();

		var typedContext = (AbilityBehaviorContext<ValueTypeActivationData>)capturedContext;
		typedContext.Data.X.Should().Be(1.5f);
		typedContext.Data.Y.Should().Be(2.5f);
		typedContext.Data.Z.Should().Be(3.5f);
	}

	[Fact]
	[Trait("CustomContext", null)]
	public void Context_data_is_passed_through_for_each_instance_in_PerExecution()
	{
		var entity = new TestEntity(_tagsManager, _cuesManager);
		var capturedContexts = new List<AbilityBehaviorContext>();

		AbilityData data = CreateAbilityData(
			"PerExecutionContextAbility",
			behaviorFactory: () => new CallbackBehavior(ctx => capturedContexts.Add(ctx)),
			instancingPolicy: AbilityInstancingPolicy.PerExecution);

		AbilityHandle? handle = Grant(entity, data);
		handle.Should().NotBeNull();

		var activationData1 = new TestActivationData("First", 1);
		var activationData2 = new TestActivationData("Second", 2);

		handle.TryActivate(activationData1, out _).Should().BeTrue();
		handle.TryActivate(activationData2, out _).Should().BeTrue();

		capturedContexts.Should().HaveCount(2);

		capturedContexts[0].Should().BeOfType<AbilityBehaviorContext<TestActivationData>>();
		capturedContexts[1].Should().BeOfType<AbilityBehaviorContext<TestActivationData>>();

		var context1 = (AbilityBehaviorContext<TestActivationData>)capturedContexts[0];
		var context2 = (AbilityBehaviorContext<TestActivationData>)capturedContexts[1];

		context1.Data.StringValue.Should().Be("First");
		context1.Data.IntValue.Should().Be(1);
		context2.Data.StringValue.Should().Be("Second");
		context2.Data.IntValue.Should().Be(2);
	}

	[Fact]
	[Trait("CustomContext", null)]
	public void PerEntity_retrigger_passes_new_context_data()
	{
		var entity = new TestEntity(_tagsManager, _cuesManager);
		var capturedContexts = new List<AbilityBehaviorContext>();

		AbilityData data = CreateAbilityData(
			"RetriggerContextAbility",
			behaviorFactory: () => new CallbackBehavior(ctx => capturedContexts.Add(ctx)),
			retriggerInstancedAbility: true);

		AbilityHandle? handle = Grant(entity, data);
		handle.Should().NotBeNull();

		var activationData1 = new TestActivationData("First", 1);
		var activationData2 = new TestActivationData("Second", 2);

		handle.TryActivate(activationData1, out _).Should().BeTrue();
		handle.TryActivate(activationData2, out _).Should().BeTrue();

		// Both activations should have succeeded with their own context data
		capturedContexts.Should().HaveCount(2);

		var context1 = (AbilityBehaviorContext<TestActivationData>)capturedContexts[0];
		var context2 = (AbilityBehaviorContext<TestActivationData>)capturedContexts[1];

		context1.Data.StringValue.Should().Be("First");
		context2.Data.StringValue.Should().Be("Second");
	}

	[Fact]
	[Trait("EventTrigger", null)]
	public void Event_triggered_ability_activates_on_event()
	{
		var entity = new TestEntity(_tagsManager, _cuesManager);
		var behavior = new TrackingBehavior();
		var eventTag = Tag.RequestTag(_tagsManager, "color.red");

		AbilityData data = CreateAbilityData(
			"EventTriggered",
			behaviorFactory: () => behavior,
			abilityTriggerData: AbilityTriggerData.ForEvent(eventTag));

		AbilityHandle? handle = Grant(entity, data);
		handle.Should().NotBeNull();

		behavior.StartCount.Should().Be(0);

		// Raise the event
		entity.Events.Raise(new EventData
		{
			EventTags = eventTag.GetSingleTagContainer()!,
		});

		behavior.StartCount.Should().Be(1);
		handle.IsActive.Should().BeTrue();

		handle.Cancel();
		behavior.EndCount.Should().Be(1);
	}

	[Fact]
	[Trait("EventTrigger", null)]
	public void Event_triggered_ability_with_typed_payload_receives_payload()
	{
		var entity = new TestEntity(_tagsManager, _cuesManager);
		TestEventPayload? capturedPayload = null;
		AbilityBehaviorContext? capturedContext = null;

		var eventTag = Tag.RequestTag(_tagsManager, "color.green");

		AbilityData data = CreateAbilityData(
			"TypedEventTriggered",
			behaviorFactory: () => new TypedPayloadBehavior<TestEventPayload>((ctx, payload) =>
			{
				capturedContext = ctx;
				capturedPayload = payload;
			}),
			abilityTriggerData: AbilityTriggerData.ForEvent<TestEventPayload>(eventTag));

		AbilityHandle? handle = Grant(entity, data);
		handle.Should().NotBeNull();

		var expectedPayload = new TestEventPayload("Damage received", 42, true);

		// Raise the typed event
		entity.Events.Raise(new EventData<TestEventPayload>
		{
			EventTags = eventTag.GetSingleTagContainer()!,
			Payload = expectedPayload,
		});

		capturedContext.Should().NotBeNull();
		capturedPayload.Should().NotBeNull();
		capturedPayload.Message.Should().Be("Damage received");
		capturedPayload.Value.Should().Be(42);
		capturedPayload.IsActive.Should().BeTrue();
	}

	[Fact]
	[Trait("EventTrigger", null)]
	public void Event_triggered_ability_with_value_type_payload_receives_payload()
	{
		var entity = new TestEntity(_tagsManager, _cuesManager);
		ValueTypeActivationData capturedPayload = default;

		var eventTag = Tag.RequestTag(_tagsManager, "color.blue");

		AbilityData data = CreateAbilityData(
			"ValueTypeEventTriggered",
			behaviorFactory: () => new TypedPayloadBehavior<ValueTypeActivationData>((_, payload) =>
			{
				capturedPayload = payload;
			}),
			abilityTriggerData: AbilityTriggerData.ForEvent<ValueTypeActivationData>(eventTag));

		AbilityHandle? handle = Grant(entity, data);
		handle.Should().NotBeNull();

		var expectedPayload = new ValueTypeActivationData(1.5f, 2.5f, 3.5f);

		// Raise the typed event
		entity.Events.Raise(new EventData<ValueTypeActivationData>
		{
			EventTags = eventTag.GetSingleTagContainer()!,
			Payload = expectedPayload,
		});

		capturedPayload.X.Should().Be(1.5f);
		capturedPayload.Y.Should().Be(2.5f);
		capturedPayload.Z.Should().Be(3.5f);
	}

	[Fact]
	[Trait("EventTrigger", null)]
	public void Untyped_event_trigger_carries_any_payload_as_untyped_data()
	{
		var entity = new TestEntity(_tagsManager, _cuesManager);
		var contexts = new List<AbilityBehaviorContext>();
		var eventTag = Tag.RequestTag(_tagsManager, "color.green");

		AbilityData data = CreateAbilityData(
			"UntypedEventTriggered",
			behaviorFactory: () => new CallbackBehavior(contexts.Add),
			instancingPolicy: AbilityInstancingPolicy.PerExecution,
			abilityTriggerData: AbilityTriggerData.ForEvent(eventTag));

		Grant(entity, data).Should().NotBeNull();

		var typedPayload = new TestEventPayload("Damage received", 42, true);
		entity.Events.Raise(new EventData<TestEventPayload>
		{
			EventTags = eventTag.GetSingleTagContainer()!,
			Payload = typedPayload,
		});
		entity.Events.Raise(new EventData { EventTags = eventTag.GetSingleTagContainer()!, Payload = 7 });
		entity.Events.Raise(new EventData { EventTags = eventTag.GetSingleTagContainer()! });

		contexts.Select(x => x.UntypedData).Should().Equal(typedPayload, 7, null);
		contexts.Should().AllSatisfy(x => x.DataType.Should().BeNull());
	}

	[Fact]
	[Trait("ActivationData", null)]
	public void Typed_activation_data_is_also_untyped_data()
	{
		var entity = new TestEntity(_tagsManager, _cuesManager);
		AbilityBehaviorContext? captured = null;

		AbilityData data = CreateAbilityData(
			"TypedActivation",
			behaviorFactory: () => new CallbackBehavior(x => captured = x));

		AbilityHandle? handle = Grant(entity, data);
		var activationData = new ValueTypeActivationData(1.5f, 2.5f, 3.5f);
		handle!.TryActivate(activationData, out _).Should().BeTrue();

		captured!.UntypedData.Should().Be(activationData);
	}

	[Fact]
	[Trait("EventTrigger", null)]
	public void Event_triggered_ability_respects_cooldown()
	{
		var entity = new TestEntity(_tagsManager, _cuesManager);
		var behavior = new CallbackBehavior(x => x.AbilityHandle.TryCommitAbility());
		var eventTag = Tag.RequestTag(_tagsManager, "color.dark.red");

		AbilityData data = CreateAbilityData(
			"EventWithCooldown",
			behaviorFactory: () => behavior,
			cooldownSeconds: 5f,
			abilityTriggerData: AbilityTriggerData.ForEvent(eventTag));

		AbilityHandle? handle = Grant(entity, data);
		handle.Should().NotBeNull();

		// First event should activate
		entity.Events.Raise(new EventData { EventTags = eventTag.GetSingleTagContainer()! });
		handle.IsActive.Should().BeTrue();
		handle.Cancel();

		// Second event should fail due to cooldown
		entity.Events.Raise(new EventData { EventTags = eventTag.GetSingleTagContainer()! });
		handle.IsActive.Should().BeFalse();

		// After cooldown expires, should work again
		entity.EffectsManager.UpdateEffects(5f);
		entity.Events.Raise(new EventData { EventTags = eventTag.GetSingleTagContainer()! });
		handle.IsActive.Should().BeTrue();
	}

	[Fact]
	[Trait("EventTrigger", null)]
	public void Event_triggered_ability_multiple_events_with_PerExecution()
	{
		var entity = new TestEntity(_tagsManager, _cuesManager);
		int activationCount = 0;
		var eventTag = Tag.RequestTag(_tagsManager, "color.dark.green");

		AbilityData data = CreateAbilityData(
			"MultiEventPerExecution",
			behaviorFactory: () => new CallbackBehavior(_ => activationCount++),
			instancingPolicy: AbilityInstancingPolicy.PerExecution,
			abilityTriggerData: AbilityTriggerData.ForEvent(eventTag));

		AbilityHandle? handle = Grant(entity, data);
		handle.Should().NotBeNull();

		// Raise multiple events
		entity.Events.Raise(new EventData { EventTags = eventTag.GetSingleTagContainer()! });
		entity.Events.Raise(new EventData { EventTags = eventTag.GetSingleTagContainer()! });
		entity.Events.Raise(new EventData { EventTags = eventTag.GetSingleTagContainer()! });

		activationCount.Should().Be(3);
	}

	[Fact]
	[Trait("Magnitude", null)]
	public void Context_contains_magnitude_when_activated_with_magnitude()
	{
		var entity = new TestEntity(_tagsManager, _cuesManager);
		AbilityBehaviorContext? capturedContext = null;

		AbilityData data = CreateAbilityData(
			"MagnitudeAbility",
			behaviorFactory: () => new CallbackBehavior(ctx => capturedContext = ctx));

		AbilityHandle? handle = Grant(entity, data);
		handle.Should().NotBeNull();

		handle.TryActivate(out AbilityActivationFailures failureFlags, magnitude: 75.5f).Should().BeTrue();
		failureFlags.Should().Be(AbilityActivationFailures.None);

		capturedContext.Should().NotBeNull();
		capturedContext.Magnitude.Should().Be(75.5f);
	}

	[Fact]
	[Trait("Magnitude", null)]
	public void Context_magnitude_defaults_to_zero_when_not_specified()
	{
		var entity = new TestEntity(_tagsManager, _cuesManager);
		AbilityBehaviorContext? capturedContext = null;

		AbilityData data = CreateAbilityData(
			"NoMagnitudeAbility",
			behaviorFactory: () => new CallbackBehavior(ctx => capturedContext = ctx));

		AbilityHandle? handle = Grant(entity, data);
		handle.Should().NotBeNull();

		handle.TryActivate(out AbilityActivationFailures failureFlags).Should().BeTrue();
		failureFlags.Should().Be(AbilityActivationFailures.None);

		capturedContext.Should().NotBeNull();
		capturedContext.Magnitude.Should().Be(0f);
	}

	[Fact]
	[Trait("Magnitude", null)]
	public void Event_triggered_ability_receives_magnitude_from_event()
	{
		var entity = new TestEntity(_tagsManager, _cuesManager);
		float capturedMagnitude = 0f;
		var eventTag = Tag.RequestTag(_tagsManager, "simple.tag");

		AbilityData data = CreateAbilityData(
			"EventMagnitudeAbility",
			behaviorFactory: () => new CallbackBehavior(ctx =>
			{
				capturedMagnitude = ctx.Magnitude;
			}),
			abilityTriggerData: AbilityTriggerData.ForEvent(eventTag));

		AbilityHandle? handle = Grant(entity, data);
		handle.Should().NotBeNull();

		entity.Events.Raise(new EventData
		{
			EventTags = eventTag.GetSingleTagContainer()!,
			EventMagnitude = 123.5f,
		});

		capturedMagnitude.Should().Be(123.5f);
		handle.Cancel();
	}

	[Fact]
	[Trait("Magnitude", null)]
	public void Typed_event_triggered_ability_receives_both_magnitude_and_data()
	{
		var entity = new TestEntity(_tagsManager, _cuesManager);
		float capturedMagnitude = 0f;
		TestEventPayload? capturedData = null;
		var eventTag = Tag.RequestTag(_tagsManager, "tag");

		AbilityData data = CreateAbilityData(
			"TypedEventMagnitudeAbility",
			behaviorFactory: () => new TypedPayloadBehavior<TestEventPayload>((ctx, payload) =>
			{
				capturedMagnitude = ctx.Magnitude;
				capturedData = payload;
			}),
			abilityTriggerData: AbilityTriggerData.ForEvent<TestEventPayload>(eventTag));

		AbilityHandle? handle = Grant(entity, data);
		handle.Should().NotBeNull();

		entity.Events.Raise(new EventData<TestEventPayload>
		{
			EventTags = eventTag.GetSingleTagContainer()!,
			EventMagnitude = 50f,
			Payload = new TestEventPayload("Test", 42, true),
		});

		capturedMagnitude.Should().Be(50f);
		capturedData.Should().NotBeNull();
		capturedData.Message.Should().Be("Test");
		capturedData.Value.Should().Be(42);
	}

	[Fact]
	[Trait("Magnitude", null)]
	public void Generic_activate_passes_both_data_and_magnitude()
	{
		var entity = new TestEntity(_tagsManager, _cuesManager);
		AbilityBehaviorContext? capturedContext = null;

		AbilityData data = CreateAbilityData(
			"DataAndMagnitudeAbility",
			behaviorFactory: () => new CallbackBehavior(ctx => capturedContext = ctx));

		AbilityHandle? handle = Grant(entity, data);
		handle.Should().NotBeNull();

		var activationData = new TestActivationData("TestValue", 42);
		handle.TryActivate(activationData, out AbilityActivationFailures failureFlags, magnitude: 100f)
			.Should().BeTrue();
		failureFlags.Should().Be(AbilityActivationFailures.None);

		capturedContext.Should().NotBeNull();
		capturedContext.Should().BeOfType<AbilityBehaviorContext<TestActivationData>>();

		var typedContext = (AbilityBehaviorContext<TestActivationData>)capturedContext;
		typedContext.Magnitude.Should().Be(100f);
		typedContext.Data.StringValue.Should().Be("TestValue");
		typedContext.Data.IntValue.Should().Be(42);
	}

	[Fact]
	[Trait("Magnitude", null)]
	public void Magnitude_is_preserved_across_instances_in_PerExecution()
	{
		var entity = new TestEntity(_tagsManager, _cuesManager);
		var capturedMagnitudes = new List<float>();

		AbilityData data = CreateAbilityData(
			"MultiMagnitudeAbility",
			behaviorFactory: () => new CallbackBehavior(ctx => capturedMagnitudes.Add(ctx.Magnitude)),
			instancingPolicy: AbilityInstancingPolicy.PerExecution);

		AbilityHandle? handle = Grant(entity, data);
		handle.Should().NotBeNull();

		handle.TryActivate(out _, magnitude: 10f).Should().BeTrue();
		handle.TryActivate(out _, magnitude: 20f).Should().BeTrue();
		handle.TryActivate(out _, magnitude: 30f).Should().BeTrue();

		capturedMagnitudes.Should().HaveCount(3);
		capturedMagnitudes.Should().HaveElementAt(0, 10f);
		capturedMagnitudes.Should().HaveElementAt(1, 20f);
		capturedMagnitudes.Should().HaveElementAt(2, 30f);
	}

	[Fact]
	[Trait("Magnitude", null)]
	public void PerEntity_retrigger_uses_new_magnitude()
	{
		var entity = new TestEntity(_tagsManager, _cuesManager);
		var capturedMagnitudes = new List<float>();

		AbilityData data = CreateAbilityData(
			"RetriggerMagnitudeAbility",
			behaviorFactory: () => new CallbackBehavior(ctx => capturedMagnitudes.Add(ctx.Magnitude)),
			retriggerInstancedAbility: true);

		AbilityHandle? handle = Grant(entity, data);
		handle.Should().NotBeNull();

		handle.TryActivate(out _, magnitude: 50f).Should().BeTrue();
		handle.TryActivate(out _, magnitude: 75f).Should().BeTrue();

		capturedMagnitudes.Should().HaveCount(2);
		capturedMagnitudes.Should().HaveElementAt(0, 50f);
		capturedMagnitudes.Should().HaveElementAt(1, 75f);
	}

	private static AbilityHandle? Grant(
		TestEntity target,
		AbilityData data,
		IForgeEntity? sourceEntity = null)
	{
		var grantConfig = new GrantAbilityConfig(
			data,
			new ScalableInt(1),
			AbilityDeactivationPolicy.CancelImmediately,
			AbilityDeactivationPolicy.CancelImmediately,
			false,
			false,
			LevelComparison.Higher);

		Effect grantEffect = CreateGrantEffect("Grant", grantConfig, sourceEntity);
		_ = target.EffectsManager.ApplyEffect(grantEffect);
		target.Abilities.TryGetAbility(data, out AbilityHandle? handle, sourceEntity);
		return handle;
	}

	private static Effect CreateGrantEffect(
		string name,
		GrantAbilityConfig config,
		IForgeEntity? sourceEntity)
	{
		var data = new EffectData(
			name,
			new DurationData(DurationType.Infinite),
			effectComponents: [new GrantAbilityEffectComponent([config])]);

		return new Effect(data, new EffectOwnership(null, sourceEntity));
	}

	private AbilityData CreateAbilityData(
		string name,
		IAbilityBehavior? behavior = null,
		Func<IAbilityBehavior>? behaviorFactory = null,
		AbilityInstancingPolicy instancingPolicy = AbilityInstancingPolicy.PerEntity,
		bool retriggerInstancedAbility = false,
		float cooldownSeconds = 3f,
		float costMagnitude = -1f,
		TagContainer? abilityTags = null,
		TagContainer? blockAbilitiesWithTag = null,
		TagContainer? activationOwnedTags = null,
		AbilityTriggerData? abilityTriggerData = null)
	{
		EffectData[] cooldownEffectData = [
			new EffectData(
			$"{name} Cooldown",
			new DurationData(
				DurationType.HasDuration,
				new ModifierMagnitude(
					MagnitudeCalculationType.ScalableFloat,
					scalableFloatMagnitude: new ScalableFloat(cooldownSeconds))),
			effectComponents:
			[
				new ModifierTagsEffectComponent(
					new TagContainer(_tagsManager, TestUtils.StringToTag(_tagsManager, ["simple.tag"]))),
			]),
		];

		var costEffectData = new EffectData(
			$"{name} Cost",
			new DurationData(DurationType.Instant),
			[
				new Modifier(
					"TestAttributeSet.Attribute90",
					ModifierOperation.FlatBonus,
					new ModifierMagnitude(
						MagnitudeCalculationType.ScalableFloat,
						scalableFloatMagnitude: new ScalableFloat(costMagnitude))),
			]);

		return new AbilityData(
			name,
			costEffectData,
			cooldownEffectData,
			abilityTags: abilityTags,
			instancingPolicy: instancingPolicy,
			retriggerInstancedAbility: retriggerInstancedAbility,
			abilityTriggerData: abilityTriggerData,
			blockAbilitiesWithTag: blockAbilitiesWithTag,
			activationOwnedTags: activationOwnedTags,
			behaviorFactory: behaviorFactory ?? (() => behavior!));
	}

	private sealed record TestActivationData(string StringValue, int IntValue);

	private readonly record struct ValueTypeActivationData(float X, float Y, float Z);

	private sealed record TestEventPayload(string Message, int Value, bool IsActive);

	private sealed class TrackingBehavior(Action? onStartExtra = null) : IAbilityBehavior
	{
		private readonly Action? _onStartExtra = onStartExtra;
		private AbilityBehaviorContext? _context;

		public int StartCount { get; private set; }

		public int EndCount { get; private set; }

		public void OnStarted(AbilityBehaviorContext context)
		{
			_context = context;
			StartCount++;
			_onStartExtra?.Invoke();
		}

		public void OnEnded(AbilityBehaviorContext context)
		{
			EndCount++;
		}

		public void End()
		{
			_context?.InstanceHandle.End();
		}
	}

	private sealed class CallbackBehavior(Action<AbilityBehaviorContext> callback) : IAbilityBehavior
	{
		public void OnStarted(AbilityBehaviorContext context)
		{
			callback(context);
		}

		public void OnEnded(AbilityBehaviorContext context)
		{
			// No-op
		}
	}

	private sealed class TypedPayloadBehavior<TPayload>(
		Action<AbilityBehaviorContext, TPayload> callback) : IAbilityBehavior<TPayload>
	{
		public void OnStarted(AbilityBehaviorContext context, TPayload data)
		{
			callback(context, data);
			context.InstanceHandle.End();
		}

		public void OnEnded(AbilityBehaviorContext context)
		{
			// No-op
		}
	}

	private sealed class ExceptionBehaviorOnStart : IAbilityBehavior
	{
		public int StartAttempts { get; private set; }

		public void OnStarted(AbilityBehaviorContext context)
		{
			StartAttempts++;
			throw new InvalidOperationException("Start failure");
		}

		public void OnEnded(AbilityBehaviorContext context)
		{
			// No-op
		}
	}

	private sealed class ExceptionBehaviorOnEnd : IAbilityBehavior
	{
		public int EndAttempts { get; private set; }

		public void OnStarted(AbilityBehaviorContext context)
		{
			// No-op
		}

		public void OnEnded(AbilityBehaviorContext context)
		{
			EndAttempts++;
			throw new InvalidOperationException("End failure");
		}
	}
}
