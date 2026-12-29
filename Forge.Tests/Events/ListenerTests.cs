// Copyright © Gamesmiths Guild.

using FluentAssertions;
using Gamesmiths.Forge.Abilities;
using Gamesmiths.Forge.Core;
using Gamesmiths.Forge.Effects;
using Gamesmiths.Forge.Effects.Components;
using Gamesmiths.Forge.Effects.Duration;
using Gamesmiths.Forge.Effects.Magnitudes;
using Gamesmiths.Forge.Effects.Modifiers;
using Gamesmiths.Forge.Events;
using Gamesmiths.Forge.Tags;
using Gamesmiths.Forge.Tests.Helpers;

namespace Gamesmiths.Forge.Tests.Events;

// A game's listener that throws keeps no other from hearing, Forge's own among them.
public class ListenerTests(TagsAndCuesFixture tagsAndCuesFixture) : IClassFixture<TagsAndCuesFixture>
{
	private const string Followed = "TestAttributeSet.Attribute2";

	private readonly TestEntity _entity = new(tagsAndCuesFixture.TagsManager, tagsAndCuesFixture.CuesManager);
	private readonly TagsManager _tagsManager = tagsAndCuesFixture.TagsManager;

	private Tag Red => Tag.RequestTag(_tagsManager, "color.red");

	[Fact]
	[Trait("Lifecycle", null)]
	public void A_tag_reaches_effects_and_abilities_though_a_listener_throws()
	{
		_entity.Tags.OnTagsChanged += _ => throw new InvalidOperationException("listener");
		AbilityHandle ability = _entity.Abilities.GrantAbilityPermanently(
			new AbilityData("Rage", abilityTriggerData: AbilityTriggerData.ForTagPresent(Red)),
			1,
			LevelComparison.None,
			sourceEntity: null);
		ActiveEffectHandle calm = Apply(new EffectData(
			"Calm",
			new DurationData(DurationType.Infinite),
			effectComponents:
			[
				new TargetTagRequirementsEffectComponent(
					ongoingTagRequirements: new TagRequirements(IgnoreTags: new TagContainer(_tagsManager, [Red]))),
			]));

		_entity.Invoking(_ => Apply(new EffectData(
			"Blood",
			new DurationData(DurationType.Infinite),
			effectComponents: [new ModifierTagsEffectComponent(new TagContainer(_tagsManager, [Red]))])))
			.Should().Throw<InvalidOperationException>()
			.WithMessage("listener");

		ability.IsActive.Should().BeTrue();
		calm.IsInhibited.Should().BeTrue();
	}

	[Fact]
	[Trait("Lifecycle", null)]
	public void A_value_reaches_the_effects_that_follow_it_though_a_listener_throws()
	{
		int value = _entity.PlayerAttributeSet.Attribute1.CurrentValue;
		_entity.PlayerAttributeSet.Attribute2.OnValueChanged +=
			(_, _) => throw new InvalidOperationException("listener");
		Apply(new EffectData(
			"Bond",
			new DurationData(DurationType.Infinite),
			[
				new Modifier(
					"TestAttributeSet.Attribute1",
					ModifierOperation.FlatBonus,
					new ModifierMagnitude(
						MagnitudeCalculationType.AttributeBased,
						attributeBasedFloat: new AttributeBasedFloat(
							new AttributeCaptureDefinition(Followed, AttributeCaptureSource.Target, false),
							AttributeCalculationType.CurrentValue,
							new ScalableFloat(1),
							new ScalableFloat(0),
							new ScalableFloat(0)))),
			]));
		int bonus = _entity.PlayerAttributeSet.Attribute1.CurrentValue - value;

		_entity.Invoking(_ => Apply(new EffectData(
			"Surge",
			new DurationData(DurationType.Instant),
			[
				new Modifier(
					Followed,
					ModifierOperation.FlatBonus,
					new ModifierMagnitude(MagnitudeCalculationType.ScalableFloat, new ScalableFloat(7))),
			]))).Should().Throw<InvalidOperationException>().WithMessage("listener");

		_entity.PlayerAttributeSet.Attribute1.CurrentValue.Should().Be(value + bonus + 7);
	}

	[Theory]
	[Trait("Lifecycle", null)]
	[InlineData(true)]
	[InlineData(false)]
	public void An_event_reaches_every_subscription_though_one_throws(bool isTyped)
	{
		var heard = new List<string>();
		_entity.Events.Subscribe<int>(Red, _ => Hear("typed"), priority: 2);
		_entity.Events.Subscribe<int>(Red, _ => heard.Add("typed after"));
		_entity.Events.Subscribe(Red, _ => Hear("any"), priority: 2);
		_entity.Events.Subscribe(Red, _ => heard.Add("any after"));

		Action raise = isTyped
			? () => _entity.Events.Raise(new EventData<int> { EventTags = Red.GetSingleTagContainer()! })
			: () => _entity.Events.Raise(new EventData { EventTags = Red.GetSingleTagContainer()! });

		raise.Should().Throw<InvalidOperationException>().WithMessage(isTyped ? "typed" : "any");
		string[] expected = isTyped ? ["typed", "typed after", "any", "any after"] : ["any", "any after"];
		heard.Should().Equal(expected);

		void Hear(string name)
		{
			heard.Add(name);
			throw new InvalidOperationException(name);
		}
	}

	private ActiveEffectHandle Apply(EffectData effectData)
	{
		return _entity.EffectsManager.ApplyEffect(new Effect(effectData, new EffectOwnership(_entity, _entity)))!;
	}
}
