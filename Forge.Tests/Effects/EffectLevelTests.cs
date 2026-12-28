// Copyright © Gamesmiths Guild.

using FluentAssertions;
using Gamesmiths.Forge.Core;
using Gamesmiths.Forge.Cues;
using Gamesmiths.Forge.Effects;
using Gamesmiths.Forge.Effects.Duration;
using Gamesmiths.Forge.Effects.Magnitudes;
using Gamesmiths.Forge.Effects.Modifiers;
using Gamesmiths.Forge.Effects.Stacking;
using Gamesmiths.Forge.Tags;
using Gamesmiths.Forge.Tests.Core;
using Gamesmiths.Forge.Tests.Helpers;

namespace Gamesmiths.Forge.Tests.Effects;

public class EffectLevelTests(TagsAndCuesFixture tagsAndCuesFixture) : IClassFixture<TagsAndCuesFixture>
{
	private const string Attribute = "TestAttributeSet.Attribute1";

	private readonly TagsManager _tagsManager = tagsAndCuesFixture.TagsManager;
	private readonly CuesManager _cuesManager = tagsAndCuesFixture.CuesManager;

	[Theory]
	[Trait("Stackable", null)]
	[InlineData(true)]
	[InlineData(false)]
	public void A_level_a_stack_brought_stays_when_the_effect_is_evaluated_again(bool snapshotLevel)
	{
		var target = new TestEntity(_tagsManager, _cuesManager);
		var bonus = Tag.RequestTag(_tagsManager, "tag");
		EffectData buff = Buff(snapshotLevel, StackLevelPolicy.AggregateLevels, bonus);
		var low = new Effect(buff, new EffectOwnership(target, target));
		low.SetSetByCallerMagnitude(bonus, 0);
		var high = new Effect(buff, new EffectOwnership(target, target), 3);
		high.SetSetByCallerMagnitude(bonus, 0);

		target.EffectsManager.ApplyEffect(low);
		target.EffectsManager.ApplyEffect(high);
		target.Attributes[Attribute].Modifier.Should().Be(30);

		low.SetSetByCallerMagnitude(bonus, 1);

		target.Attributes[Attribute].Modifier.Should().Be(31, "only the bonus changed");
		target.EffectsManager.GetEffectStackData(buff).Single().EffectLevel.Should().Be(3);
	}

	[Fact]
	[Trait("Stackable", null)]
	public void An_effect_that_leveled_up_since_does_not_stack_on_a_level_kept_from_before()
	{
		var target = new TestEntity(_tagsManager, _cuesManager);
		var bonus = Tag.RequestTag(_tagsManager, "tag");
		EffectData buff = Buff(true, StackLevelPolicy.SegregateLevels, bonus);
		var effect = new Effect(buff, new EffectOwnership(target, target));
		effect.SetSetByCallerMagnitude(bonus, 0);

		target.EffectsManager.ApplyEffect(effect);
		effect.LevelUp();
		target.EffectsManager.ApplyEffect(effect);

		target.EffectsManager.GetEffectStackData(buff).Select(x => x.EffectLevel).Should().BeEquivalentTo([1, 2]);
	}

	[Fact]
	[Trait("Duration", null)]
	public void What_is_left_of_a_duration_grows_with_the_level()
	{
		var target = new TestEntity(_tagsManager, _cuesManager);
		var effect = new Effect(
			new EffectData(
				"Lasting",
				new DurationData(
					DurationType.HasDuration,
					new ModifierMagnitude(MagnitudeCalculationType.ScalableFloat, PerLevel(10))),
				snapshotLevel: false),
			new EffectOwnership(target, target));

		ActiveEffectHandle handle = target.EffectsManager.ApplyEffect(effect)!;
		target.EffectsManager.UpdateEffects(4);
		handle.RemainingDuration.Should().BeApproximately(6, 0.001);

		effect.LevelUp();

		handle.RemainingDuration.Should().BeApproximately(16, 0.001);
	}

	private static ScalableFloat PerLevel(float value)
	{
		return new ScalableFloat(value, new Curve([new CurveKey(1, 1), new CurveKey(2, 2), new CurveKey(3, 3)]));
	}

	// Adds ten for each level, and the bonus.
	private static EffectData Buff(bool snapshotLevel, StackLevelPolicy levels, Tag bonus)
	{
		bool isAggregated = levels == StackLevelPolicy.AggregateLevels;

		return new EffectData(
			"Buff",
			new DurationData(DurationType.Infinite),
			[
				new Modifier(
					Attribute,
					ModifierOperation.FlatBonus,
					new ModifierMagnitude(MagnitudeCalculationType.ScalableFloat, PerLevel(10))),
				new Modifier(
					Attribute,
					ModifierOperation.FlatBonus,
					new ModifierMagnitude(
						MagnitudeCalculationType.SetByCaller,
						setByCallerFloat: new SetByCallerFloat(bonus, false))),
			],
			new StackingData(
				new ScalableInt(3),
				new ScalableInt(1),
				StackPolicy.AggregateByTarget,
				levels,
				StackMagnitudePolicy.DontStack,
				StackOverflowPolicy.AllowApplication,
				StackExpirationPolicy.ClearEntireStack,
				StackOwnerDenialPolicy.AlwaysAllow,
				StackOwnerOverridePolicy.KeepCurrent,
				LevelDenialPolicy: isAggregated ? LevelComparison.None : null,
				LevelOverridePolicy: isAggregated ? LevelComparison.Higher : null,
				LevelOverrideStackCountPolicy: isAggregated ? StackLevelOverrideStackCountPolicy.IncreaseStacks : null),
			snapshotLevel: snapshotLevel);
	}
}
