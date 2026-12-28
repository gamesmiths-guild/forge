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
using Gamesmiths.Forge.Effects.Stacking;
using Gamesmiths.Forge.Tags;
using Gamesmiths.Forge.Tests.Core;
using Gamesmiths.Forge.Tests.Helpers;

namespace Gamesmiths.Forge.Tests.Effects;

// An effect lands and ends whole: a handler can end it while it lands, and one that throws keeps nothing from
// following.
public class EffectLandingTests(TagsAndCuesFixture tagsAndCuesFixture) : IClassFixture<TagsAndCuesFixture>
{
	private const string TargetAttribute = "TestAttributeSet.Attribute1";
	private const string BackingAttribute = "TestAttributeSet.Attribute2";

	private readonly TagsManager _tagsManager = tagsAndCuesFixture.TagsManager;
	private readonly CuesManager _cuesManager = tagsAndCuesFixture.CuesManager;

	private Tag Burning => Tag.RequestTag(_tagsManager, "simple.tag");

	[Theory]
	[Trait("Lifecycle", null)]
	[InlineData(ModifierOperation.FlatBonus)]
	[InlineData(ModifierOperation.Override)]
	public void An_effect_cleansed_as_it_lands_leaves_no_modifier(ModifierOperation operation)
	{
		TestEntity target = CreateCleansedEntity();
		int value = target.PlayerAttributeSet.Attribute1.CurrentValue;

		Apply(target, CreateBurning(new Modifier(TargetAttribute, operation, Magnitude(50))));

		target.EffectsManager.GetActiveEffects().Should().BeEmpty();
		target.PlayerAttributeSet.Attribute1.CurrentValue.Should().Be(value);
	}

	[Fact]
	[Trait("Lifecycle", null)]
	public void An_effect_cleansed_as_it_lands_follows_no_attribute()
	{
		TestEntity target = CreateCleansedEntity();
		int value = target.PlayerAttributeSet.Attribute1.CurrentValue;
		var capture = new AttributeCaptureDefinition(BackingAttribute, AttributeCaptureSource.Target, false);

		Apply(target, CreateBurning(new Modifier(
			TargetAttribute,
			ModifierOperation.FlatBonus,
			new ModifierMagnitude(
				MagnitudeCalculationType.AttributeBased,
				attributeBasedFloat: new AttributeBasedFloat(
					capture,
					AttributeCalculationType.CurrentValue,
					new ScalableFloat(1),
					new ScalableFloat(0),
					new ScalableFloat(0))))));
		Apply(
			target,
			new EffectData(
				"Surge",
				new DurationData(DurationType.Instant),
				[new Modifier(BackingAttribute, ModifierOperation.FlatBonus, Magnitude(7))]));

		target.PlayerAttributeSet.Attribute1.CurrentValue.Should().Be(value);
	}

	[Fact]
	[Trait("Lifecycle", null)]
	public void An_effect_cleansed_as_it_lands_never_executes()
	{
		TestEntity target = CreateCleansedEntity();
		int value = target.PlayerAttributeSet.Attribute1.CurrentValue;

		Apply(target, CreateBurning(
			new Modifier(TargetAttribute, ModifierOperation.FlatBonus, Magnitude(5)),
			isPeriodic: true));

		target.PlayerAttributeSet.Attribute1.BaseValue.Should().Be(value);
	}

	[Fact]
	[Trait("Lifecycle", null)]
	public void An_effect_cleansed_as_it_lands_leaves_nothing_of_its_components()
	{
		TestEntity target = CreateCleansedEntity();
		var blocked = Tag.RequestTag(_tagsManager, "tag");
		var granted = new AbilityData("Smolder");

		Apply(target, CreateBurning(
			new Modifier(TargetAttribute, ModifierOperation.FlatBonus, Magnitude(5)),
			components:
			[
				new BlockAbilityTagsEffectComponent(new TagContainer(_tagsManager, [blocked])),
				new GrantAbilityEffectComponent([
					new GrantAbilityConfig(
						granted,
						new ScalableInt(1),
						AbilityDeactivationPolicy.CancelImmediately,
						AbilityDeactivationPolicy.CancelImmediately),
				]),
			]));

		target.Abilities.BlockedAbilityTags.AllTags.IsEmpty.Should().BeTrue();
		target.Abilities.GrantedAbilities.Should().BeEmpty();
	}

	[Fact]
	[Trait("Lifecycle", null)]
	public void An_effect_cleansed_as_it_lands_leaves_no_cue()
	{
		TestEntity target = CreateCleansedEntity();
		var cue = Tag.RequestTag(_tagsManager, "test.cue1");
		var handler = new RecordingCueHandler();
		_cuesManager.RegisterCue(cue, handler);

		Apply(target, CreateBurning(
			new Modifier(TargetAttribute, ModifierOperation.FlatBonus, Magnitude(5)),
			cues: [new CueData(new TagContainer(_tagsManager, [cue]), 0, 10, CueMagnitudeType.EffectLevel)]));
		_cuesManager.UnregisterCue(cue, handler);

		handler.IsApplied.Should().BeFalse();
	}

	[Fact]
	[Trait("Lifecycle", null)]
	public void An_effect_that_ends_as_it_executes_grants_nothing_for_good()
	{
		var target = new TestEntity(_tagsManager, _cuesManager);
		ActiveEffectHandle handle = Apply(target, new EffectData(
			"Ember",
			new DurationData(DurationType.Infinite),
			[new Modifier(TargetAttribute, ModifierOperation.FlatBonus, Magnitude(5))],
			periodicData: new PeriodicData(new ScalableFloat(1), false, PeriodInhibitionRemovedPolicy.NeverReset),
			effectComponents:
			[
				new EndingAsItExecutesComponent(throws: false),
				new GrantAbilityEffectComponent([
					new GrantAbilityConfig(
						new AbilityData("Smolder"),
						new ScalableInt(1),
						AbilityDeactivationPolicy.CancelImmediately,
						AbilityDeactivationPolicy.CancelImmediately),
				]),
			]))!;

		target.EffectsManager.UpdateEffects(1);

		handle.IsValid.Should().BeFalse();
		target.Abilities.GrantedAbilities.Should().BeEmpty();
	}

	[Fact]
	[Trait("Lifecycle", null)]
	public void An_effect_a_grants_listener_ends_leaves_none_of_its_grants()
	{
		var target = new TestEntity(_tagsManager, _cuesManager);
		target.Abilities.OnAbilityGranted += _ => RemoveAll(target);

		Apply(target, new EffectData(
			"Loadout",
			new DurationData(DurationType.Infinite),
			effectComponents:
			[
				new GrantAbilityEffectComponent([
					.. new[] { "First", "Second" }.Select(x => new GrantAbilityConfig(
						new AbilityData(x),
						new ScalableInt(1),
						AbilityDeactivationPolicy.CancelImmediately,
						AbilityDeactivationPolicy.CancelImmediately)),
				]),
			]));

		target.EffectsManager.GetActiveEffects().Should().BeEmpty();
		target.Abilities.GrantedAbilities.Should().BeEmpty();
	}

	[Theory]
	[Trait("Lifecycle", null)]
	[InlineData(true)]
	[InlineData(false)]
	public void An_effect_lands_whole_despite_a_throw(bool byComponent)
	{
		var target = new TestEntity(_tagsManager, _cuesManager);
		int value = target.PlayerAttributeSet.Attribute1.CurrentValue;
		ActiveEffectHandle? added = null;
		target.EffectsManager.OnActiveEffectAdded += handle => added = handle;
		target.EffectsManager.OnEffectApplied += _ => throw new InvalidOperationException("handler");

		Action apply = () => Apply(target, CreateBurning(
			new Modifier(TargetAttribute, ModifierOperation.FlatBonus, Magnitude(5)),
			components: byComponent ? [new ThrowingAsItLandsComponent()] : []));

		apply.Should().Throw<InvalidOperationException>().WithMessage(byComponent ? "component" : "handler");
		target.PlayerAttributeSet.Attribute1.CurrentValue.Should().Be(value + 5);
		target.Tags.AllTags.HasTag(Burning).Should().BeTrue();
		added!.IsValid.Should().BeTrue();

		target.EffectsManager.RemoveEffect(added);

		target.PlayerAttributeSet.Attribute1.CurrentValue.Should().Be(value);
		target.Tags.AllTags.HasTag(Burning).Should().BeFalse();
	}

	[Fact]
	[Trait("Lifecycle", null)]
	public void An_instant_effect_executes_despite_a_throw()
	{
		var target = new TestEntity(_tagsManager, _cuesManager);
		int value = target.PlayerAttributeSet.Attribute1.CurrentValue;
		target.EffectsManager.OnEffectApplied += _ => throw new InvalidOperationException("handler");

		Action apply = () => Apply(target, new EffectData(
			"Surge",
			new DurationData(DurationType.Instant),
			[new Modifier(TargetAttribute, ModifierOperation.FlatBonus, Magnitude(7))]));

		apply.Should().Throw<InvalidOperationException>().WithMessage("handler");
		target.PlayerAttributeSet.Attribute1.CurrentValue.Should().Be(value + 7);
	}

	[Fact]
	[Trait("Periodic", null)]
	public void A_periodic_effect_executes_once_a_period_despite_a_throw()
	{
		var target = new TestEntity(_tagsManager, _cuesManager);
		int value = target.PlayerAttributeSet.Attribute1.CurrentValue;
		Apply(target, new EffectData(
			"Regeneration",
			new DurationData(DurationType.Infinite),
			[new Modifier(TargetAttribute, ModifierOperation.FlatBonus, Magnitude(5))],
			periodicData: new PeriodicData(new ScalableFloat(1), false, PeriodInhibitionRemovedPolicy.NeverReset)));
		target.EffectsManager.OnEffectExecuted += _ => throw new InvalidOperationException("handler");

		Action update = () => target.EffectsManager.UpdateEffects(1);
		update.Should().Throw<InvalidOperationException>().WithMessage("handler");
		target.EffectsManager.UpdateEffects(0.5);

		target.PlayerAttributeSet.Attribute1.CurrentValue.Should().Be(value + 5);
	}

	[Fact]
	[Trait("Stacking", null)]
	public void Several_stacks_come_off_despite_a_throw()
	{
		var target = new TestEntity(_tagsManager, _cuesManager);
		int value = target.PlayerAttributeSet.Attribute1.CurrentValue;
		var poison = new EffectData(
			"Poison",
			new DurationData(DurationType.Infinite),
			[new Modifier(TargetAttribute, ModifierOperation.FlatBonus, Magnitude(5))],
			new StackingData(
				new ScalableInt(3),
				new ScalableInt(3),
				StackPolicy.AggregateBySource,
				StackLevelPolicy.SegregateLevels,
				StackMagnitudePolicy.Sum,
				StackOverflowPolicy.DenyApplication,
				StackExpirationPolicy.RemoveSingleStackAndRefreshDuration));
		ActiveEffectHandle handle = Apply(target, poison)!;
		target.EffectsManager.OnActiveEffectChanged += _ => throw new InvalidOperationException("handler");

		Action remove = () => target.EffectsManager.RemoveEffects(new EffectQuery { EffectDefinition = poison }, 2);

		remove.Should().Throw<InvalidOperationException>().WithMessage("handler");
		handle.StackCount.Should().Be(1);
		target.PlayerAttributeSet.Attribute1.CurrentValue.Should().Be(value + 5);
	}

	[Theory]
	[Trait("Level", null)]
	[InlineData(true)]
	[InlineData(false)]
	public void A_change_to_an_effect_reaches_every_target_despite_a_throw(bool isLevel)
	{
		var first = new TestEntity(_tagsManager, _cuesManager);
		var second = new TestEntity(_tagsManager, _cuesManager);
		int value = second.PlayerAttributeSet.Attribute1.CurrentValue;
		var perLevel = new ScalableFloat(5, new Curve([new CurveKey(1, 1), new CurveKey(2, 2)]));
		ModifierMagnitude magnitude = isLevel
			? new ModifierMagnitude(MagnitudeCalculationType.ScalableFloat, perLevel)
			: new ModifierMagnitude(
				MagnitudeCalculationType.SetByCaller,
				setByCallerFloat: new SetByCallerFloat(Burning, false));
		var data = new EffectData(
			"Aura",
			new DurationData(DurationType.Infinite),
			[new Modifier(TargetAttribute, ModifierOperation.FlatBonus, magnitude)],
			snapshotLevel: false);
		var aura = new Effect(data, new EffectOwnership(first, first));
		aura.SetSetByCallerMagnitude(Burning, 5);
		first.EffectsManager.ApplyEffect(aura);
		second.EffectsManager.ApplyEffect(aura);
		int heard = 0;
		aura.OnLevelChanged += _ => heard++;
		aura.OnSetByCallerFloatChanged += (_, _) => heard++;
		first.PlayerAttributeSet.Attribute1.OnValueChanged += (_, _) => throw new InvalidOperationException("handler");
		second.PlayerAttributeSet.Attribute1.OnValueChanged += (_, _) => throw new InvalidOperationException("later");

		Action change = isLevel ? aura.LevelUp : () => aura.SetSetByCallerMagnitude(Burning, 10);

		change.Should().Throw<InvalidOperationException>().WithMessage("handler");
		second.PlayerAttributeSet.Attribute1.CurrentValue.Should().Be(value + 10);
		heard.Should().Be(1);
	}

	[Theory]
	[Trait("Periodic", null)]
	[InlineData(false)]
	[InlineData(true)]
	public void A_periodic_effect_its_own_execution_ends_executes_no_more(bool throws)
	{
		var target = new TestEntity(_tagsManager, _cuesManager);
		int value = target.PlayerAttributeSet.Attribute1.CurrentValue;
		Apply(target, new EffectData(
			"Regeneration",
			new DurationData(DurationType.Infinite),
			[new Modifier(TargetAttribute, ModifierOperation.FlatBonus, Magnitude(5))],
			periodicData: new PeriodicData(new ScalableFloat(1), false, PeriodInhibitionRemovedPolicy.NeverReset),
			effectComponents: [new EndingAsItExecutesComponent(throws)]));

		Action update = () => target.EffectsManager.UpdateEffects(3);

		if (throws)
		{
			update.Should().Throw<InvalidOperationException>().WithMessage("component");
		}
		else
		{
			update();
		}

		target.PlayerAttributeSet.Attribute1.BaseValue.Should().Be(value + 5);
	}

	[Fact]
	[Trait("Lifecycle", null)]
	public void What_an_effect_brings_along_goes_with_it_despite_a_throw()
	{
		var target = new TestEntity(_tagsManager, _cuesManager);
		var chill = new EffectData("Chill", new DurationData(DurationType.Infinite));
		var frost = new EffectData("Frost", new DurationData(DurationType.Infinite));
		var shiver = new AbilityData("Shiver", behaviorFactory: () => new LastingBehavior());
		ConditionalEffect[] brought =
		[
			new ConditionalEffect(chill, RemovalPolicy: ConditionalEffectRemovalPolicy.RemoveOnEnd),
			new ConditionalEffect(frost, RemovalPolicy: ConditionalEffectRemovalPolicy.RemoveOnEnd),
		];
		var storm = new EffectData(
			"Storm",
			new DurationData(DurationType.Infinite),
			effectComponents:
			[
				new AdditionalEffectsEffectComponent(brought),
				new GrantAbilityEffectComponent([
					new GrantAbilityConfig(
						shiver,
						new ScalableInt(1),
						AbilityDeactivationPolicy.CancelImmediately,
						AbilityDeactivationPolicy.CancelImmediately,
						TryActivateOnGrant: true),
				]),
			]);
		ActiveEffectHandle? added = null;
		target.EffectsManager.OnActiveEffectAdded += x => added = x.Effect!.EffectData == storm ? x : added;
		target.EffectsManager.OnEffectApplied += x => throw new InvalidOperationException(x.Effect.EffectData.Name);
		target.Abilities.OnAbilityGranted += _ => throw new InvalidOperationException("granted");

		Action apply = () => Apply(target, storm);

		apply.Should().Throw<InvalidOperationException>().WithMessage("Chill");
		target.EffectsManager.GetActiveEffects().Should().HaveCount(3);
		target.Abilities.TryGetAbility(shiver, out AbilityHandle? handle).Should().BeTrue();
		handle!.IsActive.Should().BeTrue();

		target.EffectsManager.RemoveEffect(added!);

		target.EffectsManager.GetActiveEffects().Should().BeEmpty();
		target.Abilities.GrantedAbilities.Should().BeEmpty();
	}

	[Fact]
	[Trait("Stacking", null)]
	public void What_a_stack_threshold_applies_goes_with_it_despite_a_throw()
	{
		var target = new TestEntity(_tagsManager, _cuesManager);
		var chill = new EffectData("Chill", new DurationData(DurationType.Infinite));
		var frost = new EffectData("Frost", new DurationData(DurationType.Infinite));
		var storm = new EffectData(
			"Storm",
			new DurationData(DurationType.Infinite),
			stackingData: CreateStacking().StackingData,
			effectComponents:
			[
				new StackThresholdEffectComponent(
					2,
					[
						new ConditionalEffect(chill, RemovalPolicy: ConditionalEffectRemovalPolicy.RemoveOnEnd),
						new ConditionalEffect(frost, RemovalPolicy: ConditionalEffectRemovalPolicy.RemoveOnEnd),
					]),
			]);
		ActiveEffectHandle? added = null;
		target.EffectsManager.OnActiveEffectAdded += x => added = x.Effect!.EffectData == storm ? x : added;
		target.EffectsManager.OnEffectApplied += x => throw new InvalidOperationException(x.Effect.EffectData.Name);

		Action apply = () => Apply(target, storm);

		apply.Should().Throw<InvalidOperationException>().WithMessage("Storm");
		target.EffectsManager.GetActiveEffects().Should().HaveCount(3);

		target.EffectsManager.RemoveEffect(added!, 2);

		target.EffectsManager.GetActiveEffects().Should().BeEmpty();
	}

	[Fact]
	[Trait("Stacking", null)]
	public void What_a_stack_threshold_applies_comes_back_if_a_stack_lands_after_a_later_one_took_it_away()
	{
		var target = new TestEntity(_tagsManager, _cuesManager);
		var chill = new EffectData("Chill", new DurationData(DurationType.Infinite));
		var storm = new EffectData(
			"Storm",
			new DurationData(DurationType.Infinite),
			stackingData: CreateStacking().StackingData,
			effectComponents:
			[
				new StackThresholdEffectComponent(
					2,
					[
						new ConditionalEffect(chill, RemovalPolicy: ConditionalEffectRemovalPolicy.RemoveOnEnd),
						new ConditionalEffect(new EffectData("Thaw", new DurationData(DurationType.Instant))),
					]),
			]);
		var landed = new List<string>();
		target.EffectsManager.OnEffectApplied += x => landed.Add(x.Effect.EffectData.Name);
		target.EffectsManager.OnEffectApplied += x =>
		{
			if (x.Effect.EffectData.Name == "Thaw")
			{
				target.EffectsManager.RemoveEffect(FindStorm(target, chill));
				Apply(target, storm);
			}
		};

		Apply(target, storm);

		landed.Should().Equal("Storm", "Chill", "Thaw", "Storm", "Chill");
		target.EffectsManager.GetActiveEffects().Should().HaveCount(2);
	}

	[Theory]
	[Trait("Lifecycle", null)]
	[InlineData(false, false)]
	[InlineData(false, true)]
	[InlineData(true, false)]
	[InlineData(true, true)]
	public void What_an_effect_brings_along_goes_if_it_ends_the_effect_as_it_lands(bool byThreshold, bool throws)
	{
		var target = new TestEntity(_tagsManager, _cuesManager);
		EffectData storm = CreateStorm(byThreshold);
		target.EffectsManager.OnEffectApplied += x =>
		{
			if (x.Effect.EffectData.Name != "Chill")
			{
				return;
			}

			target.EffectsManager.RemoveEffect(FindStorm(target, storm), 2);

			if (throws)
			{
				throw new InvalidOperationException("thawed");
			}
		};
		var landed = new List<string>();
		target.EffectsManager.OnEffectApplied += x => landed.Add(x.Effect.EffectData.Name);

		Action apply = () => Apply(target, storm);

		if (throws)
		{
			apply.Should().Throw<InvalidOperationException>().WithMessage("thawed");
		}
		else
		{
			apply();
		}

		target.EffectsManager.GetActiveEffects().Should().BeEmpty();
		landed.Should().NotContain("Frost", "the storm was over");
	}

	[Theory]
	[Trait("Stacking", null)]
	[InlineData(false)]
	[InlineData(true)]
	public void What_a_stack_threshold_applies_fits_the_stacks_it_leaves(bool adds)
	{
		var target = new TestEntity(_tagsManager, _cuesManager);
		EffectData storm = CreateStorm(byThreshold: true);
		target.EffectsManager.OnEffectApplied += x =>
		{
			if (x.Effect.EffectData.Name != "Chill")
			{
				return;
			}

			if (adds)
			{
				Apply(target, storm);
			}
			else
			{
				target.EffectsManager.RemoveEffect(FindStorm(target, storm), 1);
			}
		};

		Apply(target, storm);

		string[] left = adds ? ["Storm", "Chill", "Frost"] : ["Storm"];
		target.EffectsManager.GetActiveEffects().Select(x => x.Effect!.EffectData.Name)
			.Should().BeEquivalentTo(left);

		target.EffectsManager.RemoveEffect(FindStorm(target, storm), 3);

		target.EffectsManager.GetActiveEffects().Should().BeEmpty();
	}

	[Fact]
	[Trait("Lifecycle", null)]
	public void The_first_exception_of_an_effect_s_end_comes_out()
	{
		var target = new TestEntity(_tagsManager, _cuesManager);
		ActiveEffectHandle handle = Apply(target, CreateStacking())!;
		target.EffectsManager.OnActiveEffectChanged += _ => throw new InvalidOperationException("first");
		target.EffectsManager.OnActiveEffectRemoved += (_, _) => throw new InvalidOperationException("later");

		Action remove = () => target.EffectsManager.RemoveEffect(handle, 2);

		remove.Should().Throw<InvalidOperationException>().WithMessage("first");
		target.EffectsManager.GetActiveEffects().Should().BeEmpty();
	}

	[Fact]
	[Trait("Lifecycle", null)]
	public void An_effect_a_listener_ended_is_not_announced_to_the_next()
	{
		var target = new TestEntity(_tagsManager, _cuesManager);
		var heard = new List<string>();
		target.EffectsManager.OnActiveEffectAdded += x => target.EffectsManager.RemoveEffect(x);
		target.EffectsManager.OnActiveEffectAdded += _ => heard.Add("added");
		target.EffectsManager.OnActiveEffectRemoved += (_, _) => heard.Add("removed");

		Apply(target, CreateBurning(new Modifier(TargetAttribute, ModifierOperation.FlatBonus, Magnitude(5))));

		heard.Should().Equal("removed");
	}

	[Theory]
	[Trait("Lifecycle", null)]
	[InlineData(DurationType.Infinite)]
	[InlineData(DurationType.Instant)]
	public void An_effect_grants_the_rest_though_the_level_of_one_throws(DurationType durationType)
	{
		var target = new TestEntity(_tagsManager, _cuesManager);
		GrantAbilityConfig[] grants =
		[
			.. new[] { "First", "Second", "Third" }.Select(x => new GrantAbilityConfig(
				new AbilityData(x),
				new ScalableInt(1, x == "Second" ? new ThrowingCurve() : null),
				AbilityDeactivationPolicy.CancelImmediately,
				AbilityDeactivationPolicy.CancelImmediately)),
		];

		target.Invoking(x => Apply(
				x,
				new EffectData(
					"Training",
					new DurationData(durationType),
					effectComponents: [new GrantAbilityEffectComponent(grants)])))
			.Should().Throw<InvalidOperationException>().WithMessage("Level");

		target.Abilities.GrantedAbilities.Should().HaveCount(2);
		RemoveAll(target);

		target.Abilities.GrantedAbilities.Should().HaveCount(durationType == DurationType.Instant ? 2 : 0);
	}

	[Fact]
	[Trait("Lifecycle", null)]
	public void An_effect_enabled_again_starts_the_abilities_it_could_grant()
	{
		var target = new TestEntity(_tagsManager, _cuesManager);
		GrantAbilityConfig[] grants =
		[
			.. new[] { "First", "Second" }.Select(x => new GrantAbilityConfig(
				new AbilityData(x, behaviorFactory: () => new LastingBehavior()),
				new ScalableInt(1, x == "First" ? new ThrowingCurve() : null),
				AbilityDeactivationPolicy.CancelImmediately,
				AbilityDeactivationPolicy.CancelImmediately,
				TryActivateOnEnable: true)),
		];
		var tag = new TagContainer(_tagsManager, [Burning]);
		target.Invoking(x => Apply(
				x,
				new EffectData(
					"Training",
					new DurationData(DurationType.Infinite),
					effectComponents:
					[
						new TargetTagRequirementsEffectComponent(
							ongoingTagRequirements: new TagRequirements(IgnoreTags: tag)),
						new GrantAbilityEffectComponent(grants),
					])))
			.Should().Throw<InvalidOperationException>().WithMessage("Level");
		ActiveEffectHandle? pause = Apply(
			target,
			new EffectData(
				"Pause",
				new DurationData(DurationType.Infinite),
				effectComponents: [new ModifierTagsEffectComponent(tag)]));

		target.EffectsManager.RemoveEffect(pause!);

		target.Abilities.GrantedAbilities.Should().ContainSingle().Which.IsActive.Should().BeTrue();
	}

	private static ModifierMagnitude Magnitude(float value)
	{
		return new ModifierMagnitude(MagnitudeCalculationType.ScalableFloat, new ScalableFloat(value));
	}

	private static ActiveEffectHandle? Apply(TestEntity target, EffectData effectData)
	{
		return target.EffectsManager.ApplyEffect(new Effect(effectData, new EffectOwnership(target, target)));
	}

	private static void RemoveAll(TestEntity target)
	{
		foreach (ActiveEffectHandle handle in target.EffectsManager.GetActiveEffects().ToArray())
		{
			target.EffectsManager.RemoveEffect(handle);
		}
	}

	private static ActiveEffectHandle FindStorm(TestEntity target, EffectData storm)
	{
		return target.EffectsManager.GetActiveEffects().Single(x => x.Effect!.EffectData == storm);
	}

	// Brings Chill and Frost along, which go with it.
	private static EffectData CreateStorm(bool byThreshold)
	{
		ConditionalEffect[] brought =
		[
			.. new[] { "Chill", "Frost" }.Select(x => new ConditionalEffect(
				new EffectData(x, new DurationData(DurationType.Infinite)),
				RemovalPolicy: ConditionalEffectRemovalPolicy.RemoveOnEnd)),
		];

		return new EffectData(
			"Storm",
			new DurationData(DurationType.Infinite),
			stackingData: CreateStacking().StackingData,
			effectComponents:
			[
				byThreshold
					? new StackThresholdEffectComponent(2, brought)
					: new AdditionalEffectsEffectComponent(brought),
			]);
	}

	private static EffectData CreateStacking()
	{
		return new EffectData(
			"Poison",
			new DurationData(DurationType.Infinite),
			stackingData: new StackingData(
				new ScalableInt(3),
				new ScalableInt(2),
				StackPolicy.AggregateBySource,
				StackLevelPolicy.SegregateLevels,
				StackMagnitudePolicy.Sum,
				StackOverflowPolicy.DenyApplication,
				StackExpirationPolicy.RemoveSingleStackAndRefreshDuration));
	}

	private EffectData CreateBurning(
		Modifier modifier,
		bool isPeriodic = false,
		IEffectComponent[]? components = null,
		CueData[]? cues = null)
	{
		PeriodicData? periodicData = isPeriodic
			? new PeriodicData(new ScalableFloat(1), true, PeriodInhibitionRemovedPolicy.NeverReset)
			: null;

		return new EffectData(
			"Burning",
			new DurationData(DurationType.Infinite),
			[modifier],
			periodicData: periodicData,
			effectComponents:
			[
				.. components ?? [],
				new ModifierTagsEffectComponent(new TagContainer(_tagsManager, [Burning])),
				.. components ?? [],
			],
			cues: cues);
	}

	// Removes what burns it as soon as it does.
	private TestEntity CreateCleansedEntity()
	{
		var target = new TestEntity(_tagsManager, _cuesManager);

		target.Tags.OnTagsChanged += tags =>
		{
			if (tags.HasTag(Burning))
			{
				RemoveAll(target);
			}
		};

		return target;
	}

	private sealed class EndingAsItExecutesComponent(bool throws) : IEffectComponent
	{
		public void OnEffectExecuted(IForgeEntity target, in EffectEvaluatedData effectEvaluatedData)
		{
			RemoveAll((TestEntity)target);

			if (throws)
			{
				throw new InvalidOperationException("component");
			}
		}
	}

	private sealed class ThrowingCurve : ICurve
	{
		public float Evaluate(float value)
		{
			throw new InvalidOperationException("Level");
		}
	}

	private sealed class LastingBehavior : IAbilityBehavior
	{
		public void OnStarted(AbilityBehaviorContext context)
		{
		}

		public void OnEnded(AbilityBehaviorContext context)
		{
		}
	}

	private sealed class ThrowingAsItLandsComponent : IEffectComponent
	{
		public bool OnActiveEffectAdded(IForgeEntity target, in ActiveEffectEvaluatedData activeEffectEvaluatedData)
		{
			throw new InvalidOperationException("component");
		}
	}
}
