// Copyright © Gamesmiths Guild.

using FluentAssertions;
using Gamesmiths.Forge.Core;
using Gamesmiths.Forge.Cues;
using Gamesmiths.Forge.Effects;
using Gamesmiths.Forge.Effects.Duration;
using Gamesmiths.Forge.Tags;
using Gamesmiths.Forge.Tests.Helpers;

namespace Gamesmiths.Forge.Tests.Cues;

// Every handler of a cue hears of it, whatever the others do as they're called.
public class CueHandlerTests(TagsAndCuesFixture fixture) : IClassFixture<TagsAndCuesFixture>
{
	private readonly TagsManager _tagsManager = fixture.TagsManager;

	[Theory]
	[Trait("Cues", "Handlers")]
	[InlineData(false)]
	[InlineData(true)]
	public void A_handler_can_register_and_unregister_others(bool isDeferred)
	{
		var cues = new CuesManager { DeferDispatch = isDeferred };
		var last = new RecordingCueHandler();
		var late = new RecordingCueHandler();
		CallbackCueHandler first = null!;
		first = new CallbackCueHandler(() =>
		{
			cues.UnregisterCue(Cue(1), first);
			cues.RegisterCue(Cue(1), late);
		});
		cues.RegisterCue(Cue(1), first);
		cues.RegisterCue(Cue(1), last);

		cues.ExecuteCue(Cue(1), null, null);
		cues.PresentCues();

		last.ExecuteCount.Should().Be(1);
		late.ExecuteCount.Should().Be(0, "it registered as the cue was executing");

		cues.ExecuteCue(Cue(1), null, null);
		cues.PresentCues();

		first.Count.Should().Be(1);
		last.ExecuteCount.Should().Be(2);
		late.ExecuteCount.Should().Be(1);
	}

	[Fact]
	[Trait("Cues", "Handlers")]
	public void A_handler_that_throws_keeps_no_other_from_hearing_of_a_cue()
	{
		var cues = new CuesManager();
		var last = new RecordingCueHandler();
		cues.RegisterCue(Cue(1), Throwing());
		cues.RegisterCue(Cue(1), last);

		Throws(() => cues.ExecuteCue(Cue(1), null, null));
		Throws(() => cues.ApplyCue(Cue(1), null, null));
		Throws(() => cues.UpdateCue(Cue(1), null, null));
		Throws(() => cues.RemoveCue(Cue(1), null, false));

		last.ExecuteCount.Should().Be(1);
		last.ApplyCount.Should().Be(1);
		last.UpdateCount.Should().Be(1);
		last.RemoveCount.Should().Be(1);
	}

	[Fact]
	[Trait("Cues", "Handlers")]
	public void A_handler_that_throws_keeps_no_other_cue_of_an_effect_from_starting_or_ending()
	{
		var cues = new CuesManager();
		var last = new RecordingCueHandler();
		cues.RegisterCue(Cue(1), Throwing());
		cues.RegisterCue(Cue(2), last);
		var entity = new TestEntity(_tagsManager, cues);
		var effectData = new EffectData(
			"Shield",
			new DurationData(DurationType.Infinite),
			cues:
			[
				new CueData(new TagContainer(_tagsManager, [Cue(1)]), 0, 3, CueMagnitudeType.EffectLevel),
				new CueData(new TagContainer(_tagsManager, [Cue(2)]), 0, 3, CueMagnitudeType.EffectLevel),
			]);

		Throws(() => entity.EffectsManager.ApplyEffect(new Effect(effectData, new(entity, entity))));
		last.ApplyCount.Should().Be(1);

		Throws(() => entity.EffectsManager.RemoveEffectData(effectData));
		last.RemoveCount.Should().Be(1);
	}

	[Theory]
	[Trait("Cues", "Handlers")]
	[InlineData(false)]
	[InlineData(true)]
	public void A_cue_a_handler_removes_as_it_starts_ends_for_every_handler(bool isDeferred)
	{
		var cues = new CuesManager { DeferDispatch = isDeferred };
		var last = new RecordingCueHandler();
		bool removes = true;
		cues.RegisterCue(Cue(1), new CallbackCueHandler(() =>
		{
			if (removes)
			{
				removes = false;
				cues.RemoveCue(Cue(1), null, false);
			}
		}));
		cues.RegisterCue(Cue(1), last);

		cues.ApplyCue(Cue(1), null, null);
		cues.PresentCues();
		cues.PresentCues();

		last.ApplyCount.Should().Be(1);
		last.RemoveCount.Should().Be(1);
		last.IsApplied.Should().BeFalse();
	}

	private static CallbackCueHandler Throwing()
	{
		return new CallbackCueHandler(() => throw new InvalidOperationException("handler"));
	}

	private static void Throws(Action action)
	{
		action.Should().Throw<InvalidOperationException>().WithMessage("handler");
	}

	private Tag Cue(int number)
	{
		return Tag.RequestTag(_tagsManager, $"test.cue{number}");
	}

	private sealed class CallbackCueHandler(Action callback) : ICueHandler
	{
		public int Count { get; private set; }

		public void OnExecute(IForgeEntity? target, CueParameters? parameters)
		{
			Call();
		}

		public void OnApply(IForgeEntity? target, CueParameters? parameters)
		{
			Call();
		}

		public void OnRemove(IForgeEntity? target, bool interrupted)
		{
			Call();
		}

		public void OnUpdate(IForgeEntity? target, CueParameters? parameters)
		{
			Call();
		}

		private void Call()
		{
			Count++;
			callback();
		}
	}
}
