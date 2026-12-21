// Copyright © Gamesmiths Guild.

using FluentAssertions;
using Gamesmiths.Forge.Attributes;
using Gamesmiths.Forge.Core;
using Gamesmiths.Forge.Cues;
using Gamesmiths.Forge.Effects;
using Gamesmiths.Forge.Effects.Calculator;
using Gamesmiths.Forge.Effects.Components;
using Gamesmiths.Forge.Effects.Duration;
using Gamesmiths.Forge.Effects.Magnitudes;
using Gamesmiths.Forge.Effects.Modifiers;
using Gamesmiths.Forge.Effects.Periodic;
using Gamesmiths.Forge.Tags;
using Gamesmiths.Forge.Tests.Helpers;

namespace Gamesmiths.Forge.Tests.Attributes;

public class AttributeSetExecuteHookTests(TagsAndCuesFixture tagsAndCuesFixture) : IClassFixture<TagsAndCuesFixture>
{
	private const string IncomingDamageKey = "DamageSet.IncomingDamage";

	private readonly TagsManager _tagsManager = tagsAndCuesFixture.TagsManager;
	private readonly CuesManager _cuesManager = tagsAndCuesFixture.CuesManager;

	[Fact]
	[Trait("Hooks", null)]
	public void An_instant_effect_runs_the_hooks_around_its_modifiers_and_post_can_move_a_meta_attribute()
	{
		var entity = new TestEntity(_tagsManager, _cuesManager);
		var set = new DamageSet();
		entity.Attributes.AddAttributeSet(set);

		entity.EffectsManager.ApplyEffect(Hit(entity, new DurationData(DurationType.Instant)));

		set.Calls.Should().Equal("pre Hit 0", "post Hit 30");
		set.Health.CurrentValue.Should().Be(70);
		set.IncomingDamage.CurrentValue.Should().Be(0);
	}

	[Fact]
	[Trait("Hooks", null)]
	public void A_periodic_effect_runs_the_hooks_on_every_execution_and_a_held_modifier_never_does()
	{
		var entity = new TestEntity(_tagsManager, _cuesManager);
		var set = new DamageSet();
		entity.Attributes.AddAttributeSet(set);

		entity.EffectsManager.ApplyEffect(Hit(entity, new DurationData(DurationType.Infinite)));
		set.Calls.Should().BeEmpty("an infinite effect without a period holds its modifier and never executes");

		entity.EffectsManager.ApplyEffect(Hit(
			entity,
			new DurationData(DurationType.Infinite),
			new PeriodicData(new ScalableFloat(1), true, PeriodInhibitionRemovedPolicy.NeverReset)));
		entity.EffectsManager.UpdateEffects(2);

		set.Health.CurrentValue.Should().Be(10, "the application and two periods each deal 30 damage");
		set.Calls.Should().HaveCount(6, "each of the three executions runs both hooks");
	}

	[Fact]
	[Trait("Hooks", null)]
	public void Hook_writes_of_an_effect_applied_during_another_execution_stay_out_of_that_executions_cue()
	{
		var entity = new TestEntity(_tagsManager, _cuesManager);
		var set = new DamageSet();
		entity.Attributes.AddAttributeSet(set);
		TagsAndCuesFixture.TestCue cue = tagsAndCuesFixture.TestCueInstances[0];
		cue.Reset();

		var outerData = new EffectData(
			"Outer",
			new DurationData(DurationType.Instant),
			[],
			customExecutions: [new ApplyHit(Hit(entity, new DurationData(DurationType.Instant)))],
			cues:
			[
				new CueData(
					Tag.RequestTag(_tagsManager, "test.cue1").GetSingleTagContainer(),
					-100,
					100,
					CueMagnitudeType.AttributeValueChange,
					"DamageSet.Health"),
			]);

		entity.EffectsManager.ApplyEffect(new Effect(outerData, new EffectOwnership(entity, entity)));

		set.Health.CurrentValue.Should().Be(70);
		cue.ExecuteData.Count.Should().Be(1);
		cue.ExecuteData.Value.Should().Be(0, "the health loss belongs to the inner effect's hook");
	}

	[Fact]
	[Trait("Hooks", null)]
	public void A_throwing_hook_leaves_no_change_scope_open()
	{
		var entity = new TestEntity(_tagsManager, _cuesManager);
		var set = new DamageSet { ThrowOnPre = true };
		entity.Attributes.AddAttributeSet(set);

		Action apply = () => entity.EffectsManager.ApplyEffect(Hit(entity, new DurationData(DurationType.Instant)));

		apply.Should().Throw<InvalidOperationException>();
		Action teardown = () => EntitySimulation.Teardown(entity);
		teardown.Should().NotThrow("the entity's attributes are no longer changing");
	}

	[Fact]
	[Trait("Hooks", null)]
	public void An_effect_a_post_hook_applies_does_not_hide_the_executions_change_from_its_components()
	{
		var entity = new TestEntity(_tagsManager, _cuesManager);
		var set = new DamageSet();
		entity.Attributes.AddAttributeSet(set);
		set.OnPost = () => entity.EffectsManager.ApplyEffect(new Effect(
			new EffectData("Ping", new DurationData(DurationType.Instant), []),
			new EffectOwnership(entity, entity)));
		var accumulator = new AttributeAccumulatorEffectComponent(
			"DamageSet.Health",
			Tag.RequestTag(_tagsManager, "other.tag"));

		ActiveEffectHandle handle = entity.EffectsManager.ApplyEffect(Hit(
			entity,
			new DurationData(DurationType.Infinite),
			new PeriodicData(new ScalableFloat(1), false, PeriodInhibitionRemovedPolicy.NeverReset),
			accumulator))!;
		entity.EffectsManager.UpdateEffects(1);

		set.Health.CurrentValue.Should().Be(70);
		handle.GetComponent<AttributeAccumulatorEffectComponent>()!.Total.Should().Be(30);
	}

	[Fact]
	[Trait("Hooks", null)]
	public void An_effect_a_custom_execution_applies_still_announces_its_changes_before_returning()
	{
		var entity = new TestEntity(_tagsManager, _cuesManager);
		var set = new DamageSet();
		entity.Attributes.AddAttributeSet(set);
		int announced = 0;
		set.Health.OnValueChanged += (_, _) => announced++;
		var probe = new ApplyAndProbe(
			new Effect(
				new EffectData(
					"Wound",
					new DurationData(DurationType.Instant),
					[
						new Modifier(
							"DamageSet.Health",
							ModifierOperation.FlatBonus,
							new ModifierMagnitude(MagnitudeCalculationType.ScalableFloat, new ScalableFloat(-10))),
					]),
				new EffectOwnership(entity, entity)),
			() => announced);

		entity.EffectsManager.ApplyEffect(new Effect(
			new EffectData("Outer", new DurationData(DurationType.Instant), [], customExecutions: [probe]),
			new EffectOwnership(entity, entity)));

		probe.AnnouncedAfterApply.Should().Be(1);
	}

	private static Effect Hit(
		TestEntity entity,
		DurationData duration,
		PeriodicData? periodic = null,
		IEffectComponent? component = null)
	{
		var effectData = new EffectData(
			"Hit",
			duration,
			[
				new Modifier(
					IncomingDamageKey,
					ModifierOperation.FlatBonus,
					new ModifierMagnitude(MagnitudeCalculationType.ScalableFloat, new ScalableFloat(30))),
			],
			periodicData: periodic,
			effectComponents: component is null ? null : [component]);

		return new Effect(effectData, new EffectOwnership(entity, entity));
	}

	private sealed class ApplyHit(Effect hit) : CustomExecution
	{
		public override ModifierEvaluatedData[] EvaluateExecution(
			Effect effect,
			IForgeEntity target,
			EffectEvaluatedData? effectEvaluatedData)
		{
			target.EffectsManager.ApplyEffect(hit);
			return [];
		}
	}

	private sealed class ApplyAndProbe(Effect inner, Func<int> announced) : CustomExecution
	{
		public int AnnouncedAfterApply { get; private set; }

		public override ModifierEvaluatedData[] EvaluateExecution(
			Effect effect,
			IForgeEntity target,
			EffectEvaluatedData? effectEvaluatedData)
		{
			target.EffectsManager.ApplyEffect(inner);
			AnnouncedAfterApply = announced();
			return [];
		}
	}

	private sealed class DamageSet : AttributeSet
	{
		public EntityAttribute Health { get; }

		public EntityAttribute IncomingDamage { get; }

		public List<string> Calls { get; } = [];

		public bool ThrowOnPre { get; init; }

		public Action? OnPost { get; set; }

		public DamageSet()
		{
			Health = InitializeAttribute(nameof(Health), 100, 0, 100);
			IncomingDamage = InitializeAttribute(nameof(IncomingDamage), 0, 0, 1000);
		}

		protected override void PreEffectExecute(EffectEvaluatedData effectEvaluatedData)
		{
			if (ThrowOnPre)
			{
				throw new InvalidOperationException("Hook failed.");
			}

			Calls.Add($"pre {effectEvaluatedData.Effect.EffectData.Name} {IncomingDamage.BaseValue}");
		}

		protected override void PostEffectExecute(EffectEvaluatedData effectEvaluatedData)
		{
			Calls.Add($"post {effectEvaluatedData.Effect.EffectData.Name} {IncomingDamage.BaseValue}");
			AddToAttributeBaseValue(Health, -IncomingDamage.BaseValue);
			SetAttributeBaseValue(IncomingDamage, 0);

			if (effectEvaluatedData.Effect.EffectData.Name == "Hit")
			{
				OnPost?.Invoke();
			}
		}
	}
}
