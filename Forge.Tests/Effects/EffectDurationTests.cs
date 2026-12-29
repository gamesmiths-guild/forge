// Copyright © Gamesmiths Guild.

using FluentAssertions;
using Gamesmiths.Forge.Cues;
using Gamesmiths.Forge.Effects;
using Gamesmiths.Forge.Effects.Duration;
using Gamesmiths.Forge.Effects.Magnitudes;
using Gamesmiths.Forge.Tags;
using Gamesmiths.Forge.Tests.Helpers;

namespace Gamesmiths.Forge.Tests.Effects;

public class EffectDurationTests(TagsAndCuesFixture tagsAndCuesFixture) : IClassFixture<TagsAndCuesFixture>
{
	private readonly TagsManager _tagsManager = tagsAndCuesFixture.TagsManager;
	private readonly CuesManager _cuesManager = tagsAndCuesFixture.CuesManager;

	[Theory]
	[Trait("Duration", null)]
	[InlineData(30)]
	[InlineData(60)]
	[InlineData(128)]
	public void An_effect_lasts_as_many_steps_as_its_duration_takes(int stepsPerSecond)
	{
		for (int steps = 1; steps <= 3 * stepsPerSecond; steps++)
		{
			var target = new TestEntity(_tagsManager, _cuesManager);
			var effectData = new EffectData(
				"Timed",
				new DurationData(
					DurationType.HasDuration,
					new ModifierMagnitude(
						MagnitudeCalculationType.ScalableFloat,
						new ScalableFloat((float)steps / stepsPerSecond))));
			ActiveEffectHandle handle = target.EffectsManager.ApplyEffect(new Effect(effectData, new(target, target)))!;
			int lasted = 0;

			while (handle.IsValid)
			{
				target.EffectsManager.UpdateEffects(1.0 / stepsPerSecond);
				lasted++;
			}

			lasted.Should().Be(steps);
		}
	}
}
