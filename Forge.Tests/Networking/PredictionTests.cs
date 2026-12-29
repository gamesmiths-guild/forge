// Copyright © Gamesmiths Guild.

using System.Numerics;
using FluentAssertions;
using Gamesmiths.Forge.Abilities;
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
using Gamesmiths.Forge.Effects.Stacking;
using Gamesmiths.Forge.Events;
using Gamesmiths.Forge.Networking;
using Gamesmiths.Forge.Networking.Replication;
using Gamesmiths.Forge.Shots;
using Gamesmiths.Forge.Statescript;
using Gamesmiths.Forge.Statescript.Nodes;
using Gamesmiths.Forge.Statescript.Nodes.Action;
using Gamesmiths.Forge.Statescript.Nodes.Condition;
using Gamesmiths.Forge.Statescript.Nodes.State;
using Gamesmiths.Forge.Statescript.Ports;
using Gamesmiths.Forge.Statescript.Properties;
using Gamesmiths.Forge.Tags;
using Gamesmiths.Forge.Tests.Core;
using Gamesmiths.Forge.Tests.Helpers;

namespace Gamesmiths.Forge.Tests.Networking;

/// <summary>
/// A client predicts the entity it owns: it runs the entity's ticks ahead of the server from its own input, checks each
/// state packet against the tick it's of, and where the server's word differs - an effect from elsewhere, damage, a
/// body pushed - rolls the entity back, makes it what the server says and runs the ticks since again.
/// </summary>
public class PredictionTests
{
	private const int TickRate = 60;

	private const double TickLength = 1.0 / TickRate;

	private const string Speed = "TestAttributeSet.Attribute100";

	private const string Health = "TestAttributeSet.Attribute90";

	private const string Morale = "TestAttributeSet.Attribute1000";

	private static readonly string[] _tagNames =
	[
		"state.dashing",
		"state.slowed",
		"state.marked",
		"state.called",
		"state.alarmed",
		"state.alert",
		"state.answering",
		"ability.dash",
		"ability.answer",
		"ability.idol",
		"cue.dash",
		"cue.trail",
		"cue.fire",
		"event.hit",
		"event.shove",
		"event.blow",
	];

	private static readonly InputActionSet _actions =
		new(["right", "dash", "chant", "spark", "guard", "shoot", "volley"]);

	[Theory]
	[InlineData(EffectVisibility.ServerOnly, EffectVisibility.Public)]
	[InlineData(EffectVisibility.Public, EffectVisibility.ServerOnly)]
	[Trait("Networking", "Prediction")]
	public void An_effect_keeps_the_default_visibility_it_went_active_with(EffectVisibility was, EffectVisibility now)
	{
		var rig = new Rig(NetworkConditions.Good);
		rig.JoinWithPlayer();
		rig.Server.Replication!.DefaultEffectVisibility = was;
		rig.Mirror.DefaultEffectVisibility = was;
		Apply(rig, rig.ServerAssets.Shout);
		rig.Idle(20);
		long corrections = rig.Mirror.Corrections;

		rig.Server.Replication.DefaultEffectVisibility = now;
		rig.Mirror.DefaultEffectVisibility = now;
		rig.Idle(20);

		rig.Mirror.Corrections.Should().Be(corrections);
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void A_run_the_owner_does_not_have_stays_the_servers_as_the_owner_gets_its_ability()
	{
		var rig = new Rig(NetworkConditions.Good);
		rig.JoinWithPlayer();
		Player other = rig.AddDummy();
		rig.Idle(10);
		Teach(rig, LessonIn(EffectVisibility.ServerOnly, rig.ServerAssets.Poise), other);
		Run(rig, rig.ServerAssets.Poise, other);
		rig.Idle(10);

		Teach(rig, rig.ServerAssets.Lesson, other);
		rig.Idle(8);
		long corrections = rig.Mirror.Corrections;
		rig.Idle(10);

		rig.Mirror.Corrections.Should().Be(corrections, "only taking the effect in may need one");
		AssertRunsEnd(rig);
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void The_owner_finishes_a_run_of_an_ability_only_a_hidden_grant_still_holds()
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		Player other = rig.AddDummy();
		rig.Idle(10);
		Teach(rig, LessonIn(EffectVisibility.ServerOnly, rig.ServerAssets.Poise), other);
		ActiveEffectHandle heard = Teach(rig, rig.ServerAssets.Lesson, other);
		rig.Idle(10);
		Run(rig, rig.ServerAssets.Poise, other);
		rig.Idle(8);
		AbilityHandle poise = player.Abilities.GrantedAbilities.Single(x => x?.IsActive == true);

		rig.ServerPlayer.EffectsManager.RemoveEffect(heard);
		rig.Idle(7);
		long corrections = rig.Mirror.Corrections;
		rig.Idle(4);

		poise.IsActive.Should().BeTrue();
		rig.Mirror.Corrections.Should().Be(corrections);
		AssertRunsEnd(rig);
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void A_run_whose_grant_came_and_went_between_sends_is_the_owner_s_too()
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		Player other = rig.AddDummy();
		rig.Idle(10);
		ActiveEffectHandle heard = Teach(rig, rig.ServerAssets.Lesson, other);
		rig.Idle(10);
		Run(rig, rig.ServerAssets.Poise, other);
		rig.ServerPlayer.EffectsManager.RemoveEffect(heard);
		rig.Idle(10);
		AbilityHandle poise = player.Abilities.GrantedAbilities.Single(x => x?.IsActive == true);

		heard = Teach(rig, rig.ServerAssets.Lesson, other);
		Run(rig, rig.ServerAssets.Poise, other);
		rig.ServerPlayer.EffectsManager.RemoveEffect(heard);
		rig.Idle(8);
		long corrections = rig.Mirror.Corrections;
		rig.Idle(10);

		poise.IsActive.Should().BeTrue();
		rig.Mirror.Corrections.Should().Be(corrections);
		AssertRunsEnd(rig);
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void A_server_only_run_finishing_without_its_grant_is_the_servers()
	{
		var rig = new Rig(NetworkConditions.Good);
		rig.JoinWithPlayer();
		Player other = rig.AddDummy();
		rig.Idle(10);
		ActiveEffectHandle heard = Teach(rig, rig.ServerAssets.Lesson, other);
		rig.Idle(10);
		Run(rig, rig.ServerAssets.Vigil, other);
		rig.Idle(8);

		rig.ServerPlayer.EffectsManager.RemoveEffect(heard);
		rig.Idle(8);
		long corrections = rig.Mirror.Corrections;
		rig.Idle(10);
		rig.Mirror.Corrections.Should().Be(corrections);

		rig.Idle(40);
		rig.Mirror.Corrections.Should().Be(corrections + 1, "the ability goes as a run the owner doesn't have ends");
		Find(rig.ServerPlayer, rig.ServerAssets.Vigil).Should().BeNull();
		Find(rig.ClientPlayer!, rig.Assets.Vigil).Should().BeNull();
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void A_run_of_an_ability_activated_once_before_registering_is_the_owner_s_too()
	{
		var rig = new Rig(NetworkConditions.Good) { PoisesBeforeRegistering = true };

		rig.JoinWithPlayer();

		rig.Mirror.Corrections.Should().Be(0);
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void The_owner_takes_in_a_run_of_an_ability_the_server_activates_once()
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();

		ActivateOnce(rig.ServerPlayer, rig.ServerAssets.Poise);
		rig.Idle(20);

		Find(rig.ServerPlayer, rig.ServerAssets.Poise)!.IsActive.Should().BeTrue();
		Find(player, rig.Assets.Poise)!.IsActive.Should().BeTrue();
		rig.Mirror.Corrections.Should().Be(1, "only taking it in needs one");
		AssertRunsEnd(rig);
		Find(player, rig.Assets.Poise).Should().BeNull("it goes with its run on both");
	}

	[Theory]
	[Trait("Networking", "Prediction")]
	[InlineData(true)]
	[InlineData(false)]
	public void The_owner_takes_in_a_run_without_a_graph(bool isCoded)
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		Player other = rig.AddDummy();
		rig.Idle(10);
		IForgeEntity mirrored = rig.Mirror.Entities.Single(x => x != player);
		AbilityHandle ability = rig.ServerPlayer.Abilities.GrantAbilityPermanently(
			isCoded ? rig.ServerAssets.Hold : rig.ServerAssets.Stance,
			1,
			LevelComparison.None,
			null);
		rig.Idle(20);
		AbilityHandle here = Find(player, isCoded ? rig.Assets.Hold : rig.Assets.Stance)!;
		long corrections = rig.Mirror.Corrections;

		ability.TryActivate(out _, other, 2.5f).Should().BeTrue();
		rig.Idle(30);

		here.IsActive.Should().BeTrue();
		rig.Mirror.Corrections.Should().Be(corrections + 1, "only taking it in needs one");

		if (isCoded)
		{
			rig.Assets.Held!.Target.Should().Be(mirrored);
			rig.Assets.Held.Magnitude.Should().Be(2.5f);
		}

		ability.Cancel();
		rig.Idle(30);

		here.IsActive.Should().BeFalse();
		here.IsValid.Should().BeTrue();
		rig.Mirror.Corrections.Should().Be(corrections + 2);
	}

	[Theory]
	[Trait("Networking", "Prediction")]
	[InlineData(true)]
	[InlineData(false)]
	public void A_run_the_server_never_had_ends(bool isCoded)
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		AbilityHandle ability = rig.ServerPlayer.Abilities.GrantAbilityPermanently(
			isCoded ? rig.ServerAssets.Hold : rig.ServerAssets.Vow,
			1,
			LevelComparison.None,
			null);
		rig.Idle(20);
		AbilityHandle here = Find(player, isCoded ? rig.Assets.Hold : rig.Assets.Vow)!;

		rig.LosesClientPackets = true;
		rig.Press("right");
		here.IsActive.Should().BeTrue();
		rig.Idle(20);
		rig.LosesClientPackets = false;
		rig.Idle(20);

		ability.IsActive.Should().BeFalse("the press never arrived");
		here.IsActive.Should().BeFalse();
		long corrections = rig.Mirror.Corrections;
		rig.Idle(30);
		rig.Mirror.Corrections.Should().Be(corrections);

		rig.Press("right");
		rig.Idle(30);
		ability.IsActive.Should().BeTrue();
		here.IsActive.Should().BeTrue();
		rig.Mirror.Corrections.Should().Be(corrections, "both ran the press");
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void A_run_a_lost_press_ended_here_goes_on_as_on_the_server()
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		AbilityHandle ability = rig.ServerPlayer.Abilities.GrantAbilityPermanently(
			rig.ServerAssets.Lantern, 1, LevelComparison.None, null);
		rig.Idle(20);
		AbilityHandle here = Find(player, rig.Assets.Lantern)!;
		rig.Press("right");
		rig.Idle(20);
		long corrected = rig.Mirror.Corrections;

		rig.LosesClientPackets = true;
		rig.Press("chant");
		here.IsActive.Should().BeFalse();
		rig.Idle(20);
		rig.LosesClientPackets = false;
		rig.Idle(20);

		ability.IsActive.Should().BeTrue("the press never arrived");
		here.IsActive.Should().BeTrue();
		long corrections = rig.Mirror.Corrections;
		corrections.Should().Be(corrected + 1);
		rig.Idle(30);
		rig.Mirror.Corrections.Should().Be(corrections);

		rig.Press("chant");
		rig.Idle(30);
		ability.IsActive.Should().BeFalse();
		here.IsActive.Should().BeFalse();
		rig.Mirror.Corrections.Should().Be(corrections, "both ran the press");
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void Input_lost_while_the_server_cannot_take_a_checksum_is_replayed_as_lost()
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		rig.ServerPlayer.Abilities.GrantAbilityPermanently(rig.ServerAssets.Lantern, 1, LevelComparison.None, null);
		rig.Idle(20);
		AbilityHandle here = Find(player, rig.Assets.Lantern)!;
		rig.Press("right");
		rig.Idle(20);

		rig.ServerAssets.FailsCapture = true;
		rig.Press("dash");
		rig.LosesClientPackets = true;
		rig.Press("chant");
		here.IsActive.Should().BeFalse();
		rig.Idle(20);

		here.IsActive.Should().BeTrue("the press never arrived, and the server said so without a checksum");
		rig.LosesClientPackets = false;
		int ends = 0;
		player.Abilities.OnAbilityEnded += x => ends += x.Ability == here ? 1 : 0;
		rig.Idle(30);

		here.IsActive.Should().BeTrue();
		ends.Should().Be(0, "no tick ran the press again");
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void A_correction_for_lost_input_is_made_once_though_a_handler_throws()
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		rig.ServerPlayer.Abilities.GrantAbilityPermanently(rig.ServerAssets.Lantern, 1, LevelComparison.None, null);
		rig.Idle(20);
		AbilityHandle here = Find(player, rig.Assets.Lantern)!;
		rig.Press("right");
		rig.Idle(20);
		long corrections = rig.Mirror.Corrections;
		int announced = 0;
		rig.Mirror.Corrected += _ =>
		{
			if (announced++ == 0)
			{
				throw new InvalidOperationException("the handler fails");
			}
		};

		rig.LosesClientPackets = true;
		rig.Press("chant");
		rig.Invoking(x => x.Idle(20)).Should().Throw<InvalidOperationException>().WithMessage("the handler fails");
		rig.LosesClientPackets = false;
		rig.Idle(40);

		here.IsActive.Should().BeTrue();
		announced.Should().Be(1);
		rig.Mirror.Corrections.Should().Be(corrections + 1);
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void A_correction_for_lost_input_that_failed_part_way_is_made_again()
	{
		int steps = 0;
		Rig first = Lose();
		long corrections = first.Mirror.Corrections;

		while (first.Mirror.Corrections == corrections && steps < 60)
		{
			first.Idle(1);
			steps++;
		}

		first.Mirror.Corrections.Should().Be(corrections + 1);

		Rig rig = Lose();
		rig.Idle(steps - 1);
		rig.Assets.FailsCapture = true;
		rig.Invoking(x => x.Idle(1)).Should().Throw<InvalidOperationException>();
		rig.Mirror.Corrections.Should().Be(corrections);
		rig.Assets.FailsCapture = false;
		rig.Idle(30);

		rig.Mirror.Corrections.Should().Be(corrections + 1);
		rig.Mirror.LastCorrectionTicks.Should().BeGreaterThanOrEqualTo(
			first.Mirror.LastCorrectionTicks,
			"it goes back to the lost press");

		static Rig Lose()
		{
			var rig = new Rig(NetworkConditions.Good);
			rig.JoinWithPlayer();
			rig.Press("dash");
			rig.LosesClientPackets = true;
			rig.Press("chant");
			return rig;
		}
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void An_entity_that_joins_while_input_is_lost_runs_with_what_the_server_holds()
	{
		var rig = new Rig(NetworkConditions.Good);
		rig.JoinWithPlayer(holding: "right");
		rig.Hold("right", 20, holdsOn: true);
		rig.LosesClientPackets = true;
		rig.AddPet(holding: "right");
		long corrections = rig.Mirror.Corrections;

		rig.Hold("right", 20);

		rig.Mirror.Corrections.Should().Be(corrections, "both hold it all along");
	}

	[Theory]
	[Trait("Networking", "Prediction")]
	[InlineData(false)]
	[InlineData(true)]
	public void An_entity_that_joins_runs_the_ticks_it_missed_with_what_its_owner_sent(bool fillsTheWindow)
	{
		var rig = new Rig(NetworkConditions.Good) { FillsTheWindow = fillsTheWindow };
		rig.JoinWithPlayer(holding: "right");
		rig.Hold("right", 20, holdsOn: true);
		long corrections = rig.Mirror.Corrections;

		rig.AddPet(holding: "right");

		rig.Mirror.Corrections.Should().Be(corrections + 1, "it only joins");
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void What_the_host_adds_to_an_entity_s_input_stays_as_the_client_s_is_lost()
	{
		var rig = new Rig(NetworkConditions.Good);
		rig.JoinWithPlayer();
		rig.AddPet();
		long corrections = rig.Mirror.Corrections;
		long pressed = rig.Client.Clock.Tick + 5;
		rig.PetInput = (_, x) => x == pressed ? new InputFrame { Held = 1, Pressed = 1 } : null;

		rig.LosesClientPackets = true;
		rig.Idle(30);
		rig.LosesClientPackets = false;
		rig.Idle(40);

		rig.Mirror.Corrections.Should().Be(corrections, "both ran it with the same");
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void Input_only_the_server_s_host_gave_an_entity_runs_here_too()
	{
		var rig = new Rig(NetworkConditions.Good);
		rig.JoinWithPlayer();
		(Player here, Player there) = rig.AddPet();
		int raised = 0;
		here.Events.Subscribe(rig.Assets.Tag("event.hit"), _ => raised++);
		long corrections = rig.Mirror.Corrections;

		long given = rig.Server.Clock.Tick;
		InputFrame frame = new InputFrame { Held = 1 }.WithVector(3, Vector2.UnitY);
		rig.PetInput = (session, tick) => session == rig.Server && tick >= given && tick < given + 3
			? frame.WithEvent(rig.ServerAssets.Tag("event.hit"))
			: null;
		rig.Idle(40);

		there.Position.X.Should().BePositive();
		here.Position.Should().Be(there.Position);
		raised.Should().BeGreaterThanOrEqualTo(3);
		rig.Mirror.Corrections.Should().BeInRange(corrections + 1, corrections + 3, "each tick is put right once");
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void An_event_the_server_refused_is_not_raised_again()
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		int raised = 0;
		player.Events.Subscribe(rig.Assets.Tag("event.hit"), _ => raised++);
		long corrections = rig.Mirror.Corrections;

		player.Input!.SubmitEvent(rig.Assets.Tag("event.hit"));
		rig.Idle(40);

		raised.Should().Be(1);
		rig.Mirror.Corrections.Should().Be(corrections + 1);
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void An_entity_spawned_after_the_tick_s_input_was_taken_runs_that_tick_without_it()
	{
		var rig = new Rig(NetworkConditions.Good);
		rig.JoinWithPlayer();
		int raised = 0;
		rig.Mirror.Spawned += x => x.Events.Subscribe(rig.Assets.Tag("event.hit"), _ => raised++);

		rig.SpawnsPetAfterInputOf = rig.Client.Clock.Tick;
		rig.RaiseInputEvent("event.hit");
		rig.Idle(60);

		rig.ClientPet.Should().NotBeNull();
		raised.Should().Be(0, "the server's never had it");
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void A_correction_says_from_which_tick_it_runs_ticks_again()
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		var froms = new List<long?>();
		var replayed = new List<long>();
		player.Events.Subscribe(rig.Assets.Tag("event.hit"), _ => froms.Add(rig.Mirror.CorrectingFrom));
		rig.Mirror.Replayed += replayed.Add;

		rig.InServerTick(() => rig.ServerPlayer.EffectsManager.ApplyEffect(
			new Effect(rig.ServerAssets.Hurt, new EffectOwnership(null, null))));
		rig.RaiseInputEvent("event.hit");
		rig.Idle(30);

		replayed.Should().ContainSingle();
		froms.Should().Equal(null, replayed[0]);
		rig.Mirror.CorrectingFrom.Should().BeNull();
	}

	[Theory]
	[Trait("Networking", "Prediction")]
	[InlineData(false, false)]
	[InlineData(true, false)]
	[InlineData(false, true)]
	[InlineData(true, true)]
	public void An_entity_the_host_gives_none_of_the_client_s_input_runs_with_none(bool joinsFirst, bool changes)
	{
		var rig = new Rig(NetworkConditions.Good) { MovesPlayerAlone = !changes };
		rig.JoinWithPlayer(holding: "right");
		rig.MovesPlayerAlone = true;
		float farthest = 0;
		rig.Mirror.Spawned += _ => Follow();
		rig.Mirror.Replayed += _ => Follow();

		if (joinsFirst)
		{
			rig.AddPet(holding: "right");
			rig.LosesClientPackets = true;
			rig.Hold("right", 20, holdsOn: true);
			rig.LosesClientPackets = false;
			rig.Hold("right", 30);
		}
		else
		{
			rig.Hold("right", 20, holdsOn: true);
			rig.AddPet(holding: "right");
		}

		rig.ClientPet.Should().NotBeNull();
		farthest.Should().Be(0);

		void Follow()
		{
			farthest = Math.Max(farthest, rig.ClientPet?.Position.X ?? 0);
		}
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void An_entity_that_joins_runs_the_ticks_whose_input_was_lost_as_the_server_did()
	{
		Rig joined = LetGoUnheard(joins: true);
		Rig alone = LetGoUnheard(joins: false);

		joined.Mirror.Corrections.Should().Be(alone.Mirror.Corrections, "it joins in a correction there is anyway");
		joined.Mirror.LastCorrectionTicks.Should().Be(
			alone.Mirror.LastCorrectionTicks,
			"the ticks it joined behind are right already");

		static Rig LetGoUnheard(bool joins)
		{
			var rig = new Rig(NetworkConditions.Good);
			rig.JoinWithPlayer(holding: "right");
			rig.Hold("right", 20, holdsOn: true);
			rig.LosesClientPackets = true;
			rig.LosesServerPackets = true;

			if (joins)
			{
				rig.RegisterPet();
			}

			rig.Idle(12);
			rig.LosesClientPackets = false;
			rig.LosesServerPackets = false;
			rig.Idle(60);
			return rig;
		}
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void A_player_that_respawns_runs_with_what_the_server_held_since_the_last_one()
	{
		var rig = new Rig(NetworkConditions.Good);
		rig.JoinWithPlayer(holding: "right");
		rig.Hold("right", 20, holdsOn: true);
		rig.Server.Replication!.Unregister(rig.ServerPlayer);
		rig.Hold("right", 30, holdsOn: true);
		long corrections = rig.Mirror.Corrections;

		rig.JoinWithPlayer(holding: "right");

		rig.Mirror.Corrections.Should().Be(corrections + 1, "it only joins");
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void Input_given_before_the_client_joined_is_run_nowhere()
	{
		Joins(givesInput: true).Should().Be(Joins(givesInput: false));

		static long Joins(bool givesInput)
		{
			var rig = new Rig(NetworkConditions.Good);

			for (long tick = 100; givesInput && tick < 160; tick++)
			{
				rig.SendsHeld("right", tick);
			}

			rig.JoinWithPlayer();
			return rig.Mirror.Corrections;
		}
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void Input_sent_again_for_a_tick_the_server_ran_without_it_is_not_held_on()
	{
		Skips(sendsAgain: true).Should().Be(Skips(sendsAgain: false));

		static float Skips(bool sendsAgain)
		{
			var rig = new Rig(NetworkConditions.Good);
			Player player = rig.JoinWithPlayer();
			rig.LosesClientPackets = true;
			rig.Hold("right", 1);
			long tick = rig.Client.Input.NewestTick!.Value;

			for (int i = 0; i < 60 && rig.Mirror.LastServerTick < tick; i++)
			{
				rig.Step(waits: true);
			}

			rig.Mirror.LastServerTick.Should().Be(tick);

			if (sendsAgain)
			{
				rig.SendsHeld("right", tick);
			}

			rig.Mirror.Predict(tick + 10, TickLength);
			return player.Position.X;
		}
	}

	[Theory]
	[Trait("Networking", "Prediction")]
	[InlineData(false, 1, false)]
	[InlineData(true, 1, false)]
	[InlineData(true, 3, false)]
	[InlineData(true, 1, true)]
	public void An_entity_that_joins_raises_the_events_its_owner_sent(bool sent, int ticksPerPacket, bool sendsAgain)
	{
		var rig = new Rig(NetworkConditions.Good) { TicksPerPacket = ticksPerPacket };
		rig.JoinWithPlayer();
		rig.KeepsEvents = !sent;
		int raised = 0;
		rig.Mirror.Spawned += x => x.Events.Subscribe(rig.Assets.Tag("event.hit"), _ => raised++);

		while (rig.Client.Clock.Tick % 3 != 1)
		{
			rig.Step();
		}

		if (sendsAgain)
		{
			rig.LosesClientPackets = true;
			rig.Client.SendInput(new InputCommand(rig.Client.Clock.Tick, default));
			rig.LosesClientPackets = false;
			rig.Client.Input.Clear();
		}

		rig.RegisterPet();
		rig.RaiseInputEvent("event.hit");
		rig.Idle(30);

		raised.Should().Be(sent ? 1 : 0);
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void Lost_input_that_changes_nothing_needs_no_correction()
	{
		var rig = new Rig(NetworkConditions.Good);
		rig.JoinWithPlayer();
		long corrections = rig.Mirror.Corrections;

		rig.LosesClientPackets = true;
		rig.Idle(30);
		rig.LosesClientPackets = false;
		rig.Idle(40);

		rig.Mirror.Corrections.Should().Be(corrections);
	}

	[Theory]
	[Trait("Networking", "Prediction")]
	[InlineData(true)]
	[InlineData(false)]
	public void A_run_only_the_server_s_tick_started_starts_here_too(bool isCoded)
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		AbilityHandle ability = rig.ServerPlayer.Abilities.GrantAbilityPermanently(
			isCoded ? rig.ServerAssets.Hold : rig.ServerAssets.Vow,
			1,
			LevelComparison.None,
			null);
		rig.Idle(20);
		AbilityHandle here = Find(player, isCoded ? rig.Assets.Hold : rig.Assets.Vow)!;
		long corrections = rig.Mirror.Corrections;

		rig.InServerTick(() => ability.TryActivate(out _));
		rig.Idle(30);

		ability.IsActive.Should().BeTrue();
		here.IsActive.Should().BeTrue();
		rig.Mirror.Corrections.Should().Be(corrections + 1, "only starting it needs one");

		ability.Cancel();
		rig.Idle(30);
		here.IsActive.Should().BeFalse();
		rig.Mirror.Corrections.Should().Be(corrections + 2);
	}

	[Theory]
	[Trait("Networking", "Prediction")]
	[InlineData("A", "B")]
	[InlineData("A B", "B")]
	[InlineData("B A", "A B")]
	[InlineData("A", "A B")]
	[InlineData("none", "B")]
	[InlineData("A", "none")]
	[InlineData("none A", "B none")]
	public void A_run_here_is_the_server_s_only_with_the_target_it_has_there(string here, string there)
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		Player[] targets = [rig.AddDummy(), rig.AddDummy()];
		rig.Idle(20);
		GrantOnBoth(rig, player, x => x.Charge);
		rig.Idle(20);
		long corrections = rig.Mirror.Corrections;

		EchoOnBoth(
			rig,
			player,
			x => Start(x, rig.Assets, here, y => rig.Mirror.Entities.Single(z => z.NetworkId == y)),
			x => Start(x, rig.ServerAssets, there, y => targets.Single(z => z.NetworkId == y)));

		Targets(rig.ServerAssets).Should().BeEquivalentTo(Named(there));
		Targets(rig.Assets).Should().BeEquivalentTo(Named(there));
		rig.Mirror.Corrections.Should().BeLessThanOrEqualTo(corrections + 1);

		void Start(Player owner, Assets assets, string names, Func<NetworkEntityId, IForgeEntity> find)
		{
			foreach (NetworkEntityId id in Named(names))
			{
				Find(owner, assets.Charge)!.TryActivate(out _, id.IsValid ? find(id) : null).Should().BeTrue();
			}
		}

		NetworkEntityId[] Named(string names)
		{
			return [.. names.Split(' ').Select(x => x == "none" ? default : targets[x[0] - 'A'].NetworkId)];
		}

		static NetworkEntityId[] Targets(Assets assets)
		{
			return
			[
				.. assets.Charges
					.Where(x => x.InstanceHandle.IsActive)
					.Select(x => x.Target?.NetworkId ?? default)
					.Distinct(),
			];
		}
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void A_run_at_a_target_the_server_has_no_id_for_is_the_one_here()
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		rig.AddDummy();
		rig.Idle(20);
		IForgeEntity mirrored = rig.Mirror.Entities.Single(x => x != player);
		var trap = new Player(rig.ServerAssets, rig.ServerCues);
		GrantOnBoth(rig, player, x => x.Charge);

		EchoOnBoth(
			rig,
			player,
			x => Find(x, rig.Assets.Charge)!.TryActivate(out _, mirrored),
			x => Find(x, rig.ServerAssets.Charge)!.TryActivate(out _, trap));

		AbilityBehaviorContext run = rig.Assets.Charges.Should().ContainSingle().Subject;
		run.InstanceHandle.IsActive.Should().BeTrue();
		run.Target.Should().Be(mirrored);
	}

	// A trap is on the server alone, and a decoy here alone.
	[Theory]
	[Trait("Networking", "Prediction")]
	[InlineData("A decoy", "trap B")]
	[InlineData("decoy A", "trap B")]
	[InlineData("A decoy", "B trap")]
	[InlineData("none", "trap")]
	[InlineData("decoy", "trap")]
	[InlineData("none", "unseen")]
	public void Runs_whose_targets_can_be_the_same_go_on(string here, string there)
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		Player[] targets = [rig.AddDummy(), rig.AddDummy()];
		rig.Idle(20);
		GrantOnBoth(rig, player, x => x.Charge);
		rig.Idle(20);

		EchoOnBoth(
			rig,
			player,
			x => Start(x, rig.Assets, here),
			x => Start(x, rig.ServerAssets, there));

		rig.Assets.Charges
			.Should().HaveCount(here.Split(' ').Length)
			.And.OnlyContain(x => x.InstanceHandle.IsActive);

		void Start(Player owner, Assets assets, string names)
		{
			foreach (string name in names.Split(' '))
			{
				Find(owner, assets.Charge)!.TryActivate(out _, Target(assets, name)).Should().BeTrue();
			}
		}

		IForgeEntity? Target(Assets assets, string name)
		{
			return name switch
			{
				"none" => null,
				"trap" or "decoy" => new Player(assets, rig.ServerCues),
				"unseen" => new Player(assets, rig.ServerCues) { NetworkId = rig.Server.Replication!.AllocateId() },
				_ when assets == rig.ServerAssets => targets[name[0] - 'A'],
				_ => rig.Mirror.Entities.Single(x => x.NetworkId == targets[name[0] - 'A'].NetworkId),
			};
		}
	}

	// Its graph listens from the setup for the tag a run both have gives.
	[Theory]
	[Trait("Networking", "Prediction")]
	[InlineData("effect")]
	[InlineData("run")]
	[InlineData("cue")]
	[InlineData("grant")]
	public void What_a_server_only_ability_does_as_a_run_both_have_starts_reaches_the_owner(string what)
	{
		var gifts = new Dictionary<Player, ActiveEffectHandle>();
		var started = new List<Player>();
		var slowed = new List<Player>();
		var rig = new Rig(NetworkConditions.Good) { AtSetup = SetUp };
		Player player = rig.JoinWithPlayer();
		GrantOnBoth(rig, player, x => x.Echo);
		rig.Idle(20);
		long corrections = rig.Mirror.Corrections;

		rig.Press("chant");
		rig.Idle(24);

		started.Count(x => x == player).Should().Be(what == "run" ? 1 : 0);
		slowed.Count(x => x == player).Should().Be(what == "effect" ? 1 : 0);
		rig.ClientCueLog.Executed.Should().HaveCount(what == "cue" ? 1 : 0);
		rig.Mirror.Corrections.Should().BeLessThanOrEqualTo(corrections + 1);

		if (what == "grant")
		{
			AbilityHandle strike = Find(player, rig.Assets.Strike)!;
			corrections = rig.Mirror.Corrections;
			rig.Assets.OnEcho = x => x.EffectsManager.RemoveEffect(gifts[x]);
			rig.ServerAssets.OnEcho = rig.Assets.OnEcho;
			rig.Press("right");
			rig.Idle(24);

			Find(rig.ServerPlayer, rig.ServerAssets.Strike).Should().NotBeNull();
			strike.IsValid.Should().BeTrue();
			rig.Mirror.Corrections.Should().Be(corrections);
		}

		void SetUp(Player player, Assets assets)
		{
			player.Abilities.GrantAbilityPermanently(assets.Poise, 1, LevelComparison.None, player);
			player.Abilities.GrantAbilityPermanently(
				new AbilityData(
					"Rally",
					activationOwnedTags: new TagContainer(assets.Tags, [assets.Tag("state.called")]),
					behaviorFactory: () => new HoldBehavior(assets),
					inputBinding: AbilityInputBinding.ForAction("chant")),
				1,
				LevelComparison.None,
				player);
			player.Abilities.GrantAbilityPermanently(
				new AbilityData(
					"Answer", behaviorFactory: () => new GraphAbilityBehavior(Answer(assets)), serverOnly: true),
				1,
				LevelComparison.None,
				player).TryActivate(out _);

			if (what == "grant")
			{
				gifts[player] = player.EffectsManager.ApplyEffect(new Effect(
					GiftOf(assets.Strike, 1, EffectVisibility.Public, DurationType.Infinite),
					new EffectOwnership(player, player)))!;
			}

			player.Abilities.OnAbilityActivated += x =>
			{
				if (x == Find(player, assets.Poise))
				{
					started.Add(player);
				}
			};
			player.EffectsManager.OnEffectApplied += x =>
			{
				if (x.Effect.EffectData == assets.Slow)
				{
					slowed.Add(player);
				}
			};
		}

		Graph Answer(Assets assets)
		{
			var graph = new Graph();
			var listener = new TagListenerNode();
			Node answer = what == "grant"
				? new GrantAbilityNode()
				: new SchemeActionNode("action", x => Act(x, assets));
			graph.AddNode(listener);
			graph.AddNode(answer);
			graph.VariableDefinitions.DefineObjectVariable("called", assets.Tag("state.called"));
			graph.VariableDefinitions.DefineObjectVariable("strike", assets.Strike);
			graph.VariableDefinitions.DefineObjectProperty("owner", new AbilityOwnerResolver());
			listener.BindInput(TagListenerNode.TagInput, "called");

			if (what == "grant")
			{
				answer.BindInput(GrantAbilityNode.AbilityDataInput, "strike");
				answer.BindInput(GrantAbilityNode.SourceInput, "owner");
			}

			graph.AddConnection(new Connection(
				graph.EntryNode.OutputPorts[EntryNode.OutputPort],
				listener.InputPorts[StateNode<TagListenerNodeContext>.InputPort]));
			graph.AddConnection(new Connection(
				listener.OutputPorts[TagListenerNode.OnTagAddedPort],
				answer.InputPorts[0]));
			return graph;
		}

		void Act(Player player, Assets assets)
		{
			switch (what)
			{
				case "effect":
					player.EffectsManager.ApplyEffect(new Effect(assets.Slow, new EffectOwnership(player, player)));
					break;

				case "run":
					Find(player, assets.Poise)!.TryActivate(out _).Should().BeTrue();
					break;

				default:
					player.CuesManager.ExecuteCue(assets.Tag("cue.dash"), player, null);
					break;
			}
		}
	}

	// As thorns do: the dummy answers what the player raises on it in the player's own tick.
	[Theory]
	[Trait("Networking", "Prediction")]
	[InlineData("effect", "graph")]
	[InlineData("run", "graph")]
	[InlineData("cue", "graph")]
	[InlineData("roll", "graph")]
	[InlineData("effect", "coded")]
	[InlineData("run", "coded")]
	[InlineData("cue", "coded")]
	[InlineData("roll", "coded")]
	[InlineData("effect", "component")]
	[InlineData("run", "component")]
	[InlineData("cue", "component")]
	[InlineData("roll", "component")]
	public void What_another_entity_answers_in_the_owner_s_tick_reaches_the_owner(string what, string from)
	{
		var started = new List<Player>();
		var slowed = new List<Player>();
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		Player dummy = rig.AddDummy();
		GrantOnBoth(rig, player, x => x.Poise);
		var graph = new Graph();
		var answer = new SchemeActionNode("action", _ => Act());
		graph.AddNode(answer);
		graph.AddConnection(new Connection(
			graph.EntryNode.OutputPorts[EntryNode.OutputPort],
			answer.InputPorts[0]));
		dummy.Abilities.GrantAbilityPermanently(
			new AbilityData(
				"Thorns",
				abilityTriggerData: AbilityTriggerData.ForEvent(rig.ServerAssets.Tag("event.blow")),
				behaviorFactory: () => from == "graph" ? new GraphAbilityBehavior(graph) : new ActBehavior(Act)),
			1,
			LevelComparison.None,
			dummy);
		var strike = new EffectData(
			"Strike", new DurationData(DurationType.Instant), effectComponents: [new ActComponent(Act)]);
		rig.Assets.OnEcho = x => Hit(x, rig.Assets, rig.Mirror.Entities.Single(y => y.NetworkId == dummy.NetworkId));
		rig.ServerAssets.OnEcho = x => Hit(x, rig.ServerAssets, dummy);
		GrantOnBoth(rig, player, x => x.Echo);
		rig.Idle(20);
		player.Abilities.OnAbilityActivated += x =>
		{
			if (x == Find(player, rig.Assets.Poise))
			{
				started.Add(player);
			}
		};
		player.EffectsManager.OnEffectApplied += x =>
		{
			if (x.Effect.EffectData == rig.Assets.Slow)
			{
				slowed.Add(player);
			}
		};
		long corrections = rig.Mirror.Corrections;

		rig.Press("right");
		rig.Idle(30);

		started.Should().HaveCount(what == "run" ? 1 : 0);
		slowed.Should().HaveCount(what == "effect" ? 1 : 0);
		rig.ClientCueLog.Executed.Should().HaveCount(what == "cue" ? 1 : 0);
		rig.Mirror.Corrections.Should().BeLessThanOrEqualTo(corrections + (what is "effect" or "run" ? 1 : 0));

		void Hit(Player player, Assets assets, IForgeEntity target)
		{
			if (from == "component")
			{
				target.EffectsManager.ApplyEffect(new Effect(strike, new EffectOwnership(player, player)));
				return;
			}

			target.Events.Raise(new EventData
			{
				EventTags = new TagContainer(assets.Tags, [assets.Tag("event.blow")]),
				Source = player,
				Target = target,
			});
		}

		void Act()
		{
			Player hit = rig.ServerPlayer;

			switch (what)
			{
				case "effect":
					hit.EffectsManager.ApplyEffect(
						new Effect(rig.ServerAssets.Slow, new EffectOwnership(dummy, dummy)));
					break;

				case "run":
					Find(hit, rig.ServerAssets.Poise)!.TryActivate(out _).Should().BeTrue();
					break;

				case "roll":
					hit.Random!.NextSingle();
					break;

				default:
					hit.CuesManager.ExecuteCue(rig.ServerAssets.Tag("cue.dash"), hit, null);
					break;
			}
		}
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void An_ability_stays_for_what_another_entity_s_graph_grants_at_the_setup()
	{
		var gifts = new Dictionary<Player, ActiveEffectHandle>();
		Rig rig = null!;
		rig = new Rig(NetworkConditions.Good)
		{
			AtSetup = (player, assets) =>
			{
				gifts[player] = player.EffectsManager.ApplyEffect(new Effect(
					GiftOf(assets.Strike, 1, EffectVisibility.Public, DurationType.Infinite),
					new EffectOwnership(player, player)))!;

				if (assets != rig.ServerAssets)
				{
					return;
				}

				Graph graph = Assets.Lending(assets.Strike);
				graph.VariableDefinitions.DefineObjectVariable<IForgeEntity>("player", player);
				graph.Nodes[0].BindInput(GrantAbilityNode.EntityInput, "player");
				graph.Nodes[0].BindInput(GrantAbilityNode.SourceInput, "player");
				var keeper = new Player(assets, rig.ServerCues);
				keeper.Abilities.GrantAbilityPermanently(
					new AbilityData("Lend", behaviorFactory: () => new GraphAbilityBehavior(graph)),
					1,
					LevelComparison.None,
					keeper).TryActivate(out _).Should().BeTrue();
			},
		};
		Player player = rig.JoinWithPlayer();
		GrantOnBoth(rig, player, x => x.Echo);
		rig.Idle(15);
		AbilityHandle strike = Find(player, rig.Assets.Strike)!;
		long corrections = rig.Mirror.Corrections;
		rig.Assets.OnEcho = x => x.EffectsManager.RemoveEffect(gifts[x]);
		rig.ServerAssets.OnEcho = rig.Assets.OnEcho;

		rig.Press("right");
		rig.Idle(24);

		Find(rig.ServerPlayer, rig.ServerAssets.Strike).Should().NotBeNull();
		strike.IsValid.Should().BeTrue();
		rig.Mirror.Corrections.Should().Be(corrections);
	}

	// Started by both in a tick after a send, and ended by the server alone before the next one.
	[Theory]
	[Trait("Networking", "Prediction")]
	[InlineData(1)]
	[InlineData(2)]
	[InlineData(3)]
	[InlineData(4)]
	[InlineData(5)]
	[InlineData(6)]
	public void A_run_the_server_ends_between_two_sends_ends_here_too(int wait)
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		GrantOnBoth(rig, player, x => x.Hold);
		rig.Idle(20 + wait);
		rig.Server.Replication!.SendInterval = 6;
		AbilityHandle here = Find(player, rig.Assets.Hold)!;
		AbilityHandle there = Find(rig.ServerPlayer, rig.ServerAssets.Hold)!;
		long corrections = rig.Mirror.Corrections;
		rig.Press("right");

		for (int i = 0; i < 20 && !there.IsActive; i++)
		{
			rig.Idle(1);
		}

		there.Cancel();
		rig.Idle(40);

		here.IsActive.Should().BeFalse();
		rig.Mirror.Corrections.Should().Be(corrections + 1);
	}

	// A run of another ability, which counts the ticks the first one lasts, went on in the ticks the client learns of
	// the end after.
	[Theory]
	[Trait("Networking", "Prediction")]
	[InlineData(2, 1, 9, false)]
	[InlineData(2, 2, 9, false)]
	[InlineData(6, 1, 9, false)]
	[InlineData(6, 2, 9, false)]
	[InlineData(6, 3, 9, false)]
	[InlineData(6, 4, 9, false)]
	[InlineData(6, 1, 2, false)]
	[InlineData(6, 2, 2, false)]
	[InlineData(6, 3, 2, false)]
	[InlineData(6, 4, 2, false)]
	[InlineData(6, 5, 2, false)]
	[InlineData(6, 6, 2, false)]
	[InlineData(2, 1, 3, true)]
	[InlineData(2, 2, 3, true)]
	public void What_watches_a_run_the_server_ends_sees_it_end_as_it_did_there(
		int interval,
		int wait,
		int length,
		bool isStartLost)
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		GrantOnBoth(rig, player, x => x.Hold);
		GrantOnBoth(rig, player, x => x.Lookout);
		rig.Idle(20);
		rig.Press("chant");
		rig.Idle(20 + wait);
		rig.Server.Replication!.SendInterval = interval;
		AbilityHandle here = Find(player, rig.Assets.Hold)!;
		AbilityHandle there = Find(rig.ServerPlayer, rig.ServerAssets.Hold)!;
		long corrections = rig.Mirror.Corrections;
		rig.LosesServerPackets = isStartLost;
		rig.Press("right");

		for (int i = 0; i < 20 && !there.IsActive; i++)
		{
			rig.Idle(1);
		}

		rig.Idle(length - 1);
		there.Cancel();
		rig.Idle(interval);
		rig.LosesServerPackets = false;
		rig.Idle(40);

		here.IsActive.Should().BeFalse();
		rig.ServerAssets.Watcher!.Watched.Should().Be(length);
		rig.Assets.Watcher!.Watched.Should().Be(length);
		rig.Mirror.Corrections.Should().Be(corrections + 1);
	}

	[Theory]
	[Trait("Networking", "Prediction")]
	[InlineData(2, 1)]
	[InlineData(2, 2)]
	[InlineData(2, 5)]
	[InlineData(6, 1)]
	[InlineData(6, 2)]
	[InlineData(6, 9)]
	public void What_watches_a_run_only_the_server_starts_sees_it_too(int interval, int length)
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		GrantOnBoth(rig, player, x => x.Hold);
		GrantOnBoth(rig, player, x => x.Lookout);
		rig.Idle(20);
		rig.Press("chant");
		rig.Idle(21);
		rig.Server.Replication!.SendInterval = interval;
		AbilityHandle there = Find(rig.ServerPlayer, rig.ServerAssets.Hold)!;
		long corrections = rig.Mirror.Corrections;

		there.TryActivate(out _).Should().BeTrue();
		rig.Idle(length);
		there.Cancel();
		rig.Idle(40);

		Find(player, rig.Assets.Hold)!.IsActive.Should().BeFalse();
		rig.ServerAssets.Watcher!.Watched.Should().Be(length);
		rig.Assets.Watcher!.Watched.Should().Be(length);
		rig.Mirror.Corrections.Should().BeLessThanOrEqualTo(corrections + 2);
	}

	// It has seen the tick that started it.
	[Fact]
	[Trait("Networking", "Prediction")]
	public void What_watches_a_run_the_server_refused_sees_no_more_of_it_than_its_first_tick()
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		GrantOnBoth(rig, player, x => x.Charge);
		GrantOnBoth(rig, player, x => x.Lookout);
		rig.Idle(20);
		rig.Press("chant");
		rig.Idle(20);
		rig.LosesServerPackets = true;

		EchoOnBoth(rig, player, x => Find(x, rig.Assets.Charge)!.TryActivate(out _), _ => { });
		rig.LosesServerPackets = false;
		rig.Idle(20);

		Find(player, rig.Assets.Charge)!.IsActive.Should().BeFalse();
		rig.ServerAssets.Watcher!.Watched.Should().Be(0);
		rig.Assets.Watcher!.Watched.Should().Be(1);
	}

	// It shows a cue in the tick it's in for the time given, before or after its owner hears of it.
	[Theory]
	[Trait("Networking", "Prediction")]
	[InlineData(1, 0)]
	[InlineData(1, 1)]
	[InlineData(2, 0)]
	[InlineData(2, 5)]
	[InlineData(5, 0)]
	[InlineData(5, 30)]
	[InlineData(20, 0)]
	[InlineData(20, 5)]
	public void What_a_run_only_the_server_starts_shows_later_shows_once_to_its_owner(int at, int endsAfter)
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		GrantOnBoth(rig, player, x => x.Peal);
		rig.Assets.Peals = rig.ServerAssets.Peals = (at, at + endsAfter);
		rig.Idle(20);
		rig.ClientCueLog.Executed.Clear();

		Find(rig.ServerPlayer, rig.ServerAssets.Peal)!.TryActivate(out _).Should().BeTrue();
		rig.Idle(15);
		rig.ServerPlayer.EffectsManager.ApplyEffect(new Effect(rig.ServerAssets.Hurt, new EffectOwnership(null, null)));
		rig.Idle(60);

		rig.ClientCueLog.Executed.Should().ContainSingle();
	}

	// One as it starts, and one a while later.
	[Theory]
	[Trait("Networking", "Prediction")]
	[InlineData(0.02, NodeRegion.None)]
	[InlineData(0.02, NodeRegion.ClientOnly)]
	[InlineData(0.05, NodeRegion.None)]
	[InlineData(0.05, NodeRegion.ClientOnly)]
	[InlineData(0.5, NodeRegion.None)]
	[InlineData(0.5, NodeRegion.ClientOnly)]
	public void The_actions_of_a_run_only_the_server_starts_show_once_to_its_owner(double wait, NodeRegion region)
	{
		var rig = new Rig(NetworkConditions.Good);
		rig.Assets.SparkWait = rig.ServerAssets.SparkWait = wait;
		rig.Assets.SparkRegion = rig.ServerAssets.SparkRegion = region;
		Player player = rig.JoinWithPlayer();
		GrantOnBoth(rig, player, x => x.Flare);
		rig.Idle(20);

		Find(rig.ServerPlayer, rig.ServerAssets.Flare)!.TryActivate(out _).Should().BeTrue();
		rig.Idle(15);
		rig.ServerPlayer.EffectsManager.ApplyEffect(new Effect(rig.ServerAssets.Hurt, new EffectOwnership(null, null)));
		rig.Idle(60);

		rig.ServerAssets.Log.Should().Equal("spark", "spark");
		rig.Assets.Log.Where(x => x == "spark").Should().HaveCount(2);
	}

	// The press finds the server's run on there, so what it started here ends.
	[Fact]
	[Trait("Networking", "Prediction")]
	public void What_a_press_shows_shows_once_when_the_server_had_started_the_run()
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		GrantOnBoth(rig, player, x => x.Peal);
		GrantOnBoth(rig, player, x => x.Flare);
		rig.Assets.Peals = rig.ServerAssets.Peals = (2, 40);
		rig.Idle(20);
		rig.ClientCueLog.Executed.Clear();

		Find(rig.ServerPlayer, rig.ServerAssets.Peal)!.TryActivate(out _).Should().BeTrue();
		Find(rig.ServerPlayer, rig.ServerAssets.Flare)!.TryActivate(out _).Should().BeTrue();
		EchoOnBoth(
			rig,
			player,
			x =>
			{
				Find(x, rig.Assets.Peal)!.TryActivate(out _).Should().BeTrue();
				Find(x, rig.Assets.Flare)!.TryActivate(out _).Should().BeTrue();
			},
			_ => { });
		rig.Idle(60);

		rig.ClientCueLog.Executed.Should().ContainSingle();
		rig.Assets.Log.Where(x => x == "spark").Should().HaveCount(2);
	}

	// The press does nothing here at first, with the run the server started still on, and one packet tells of the ends
	// of both.
	[Theory]
	[Trait("Networking", "Prediction")]
	[InlineData(0)]
	[InlineData(1)]
	[InlineData(2)]
	[InlineData(3)]
	[InlineData(4)]
	public void What_watches_a_run_a_correction_starts_sees_it_end_as_it_did_there(int wait)
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		GrantOnBoth(rig, player, x => x.Hold);
		GrantOnBoth(rig, player, x => x.Lookout);
		rig.Idle(20);
		rig.Press("chant");
		rig.Idle(20);
		rig.Server.Replication!.SendInterval = 5;
		AbilityHandle there = Find(rig.ServerPlayer, rig.ServerAssets.Hold)!;
		there.TryActivate(out _).Should().BeTrue();
		rig.Idle(20 + wait);
		Find(player, rig.Assets.Hold)!.IsActive.Should().BeTrue();
		rig.Press("right");
		rig.Idle(7);
		there.Cancel();
		rig.Idle(1);
		there.IsActive.Should().BeTrue();
		there.Cancel();
		rig.Idle(40);

		Find(player, rig.Assets.Hold)!.IsActive.Should().BeFalse();
		rig.Assets.Watcher!.Watched.Should().Be(rig.ServerAssets.Watcher!.Watched);
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void What_watches_a_run_that_was_over_here_later_than_there_sees_it_end_as_it_did_there()
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		GrantOnBoth(rig, player, x => x.Toll);
		GrantOnBoth(rig, player, x => x.Lookout);
		GrantOnBoth(rig, player, x => x.Echo);
		rig.Assets.OnEcho = x => Find(x, rig.Assets.Toll)!.TryActivate(out _);
		rig.ServerAssets.OnEcho = x => Find(x, rig.ServerAssets.Toll)!.TryActivate(out _);
		rig.Idle(20);
		rig.Press("chant");
		rig.Idle(20);
		AbilityHandle there = Find(rig.ServerPlayer, rig.ServerAssets.Toll)!;
		long corrections = rig.Mirror.Corrections;
		rig.LosesServerPackets = true;
		rig.Press("right");

		for (int i = 0; i < 20 && !there.IsActive; i++)
		{
			rig.Idle(1);
		}

		rig.Idle(2);
		there.Cancel();
		rig.Idle(TollBehavior.Ticks + 2);
		Find(player, rig.Assets.Toll)!.IsActive.Should().BeFalse();
		rig.Assets.Watcher!.Watched.Should().Be(TollBehavior.Ticks - 1, "it ended in the last one");
		rig.LosesServerPackets = false;
		rig.Idle(30);

		rig.ServerAssets.Watcher!.Watched.Should().Be(3);
		rig.Assets.Watcher.Watched.Should().Be(3);
		rig.Mirror.Corrections.Should().Be(corrections + 1);
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void A_run_that_ended_here_first_runs_as_long_as_the_server_s_when_the_owner_hears_only_of_its_end()
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		GrantOnBoth(rig, player, x => x.Toll);
		GrantOnBoth(rig, player, x => x.Lookout);
		GrantOnBoth(rig, player, x => x.Echo);
		rig.Assets.OnEcho = x => Find(x, rig.Assets.Toll)!.TryActivate(out _);
		rig.ServerAssets.OnEcho = x => Find(x, rig.ServerAssets.Toll)!.TryActivate(out _);
		rig.Idle(20);
		rig.Press("chant");
		rig.Idle(20);
		AbilityHandle here = Find(player, rig.Assets.Toll)!;
		long corrections = rig.Mirror.Corrections;
		rig.LosesServerPackets = true;
		rig.Press("right");

		for (int i = 0; i < 20 && !here.IsActive; i++)
		{
			rig.Idle(1);
		}

		rig.Idle(1);
		here.Cancel();
		rig.Idle(TollBehavior.Ticks + 20);
		rig.Assets.Watcher!.Watched.Should().BeLessThan(TollBehavior.Ticks - 1);
		rig.LosesServerPackets = false;
		rig.Idle(60);

		rig.ServerAssets.Watcher!.Watched.Should().Be(TollBehavior.Ticks - 1);
		rig.Assets.Watcher.Watched.Should().Be(TollBehavior.Ticks - 1);
		rig.Mirror.Corrections.Should().Be(corrections + 1);
	}

	// Over here by the first packet that could tell of it, unless it ends early on the server too.
	[Theory]
	[Trait("Networking", "Prediction")]
	[InlineData(true)]
	[InlineData(false)]
	public void What_watches_a_run_the_server_refused_lets_go_of_it_though_it_ended_here_already(bool isRefused)
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		GrantOnBoth(rig, player, x => x.Toll);
		GrantOnBoth(rig, player, x => x.Lookout);
		GrantOnBoth(rig, player, x => x.Echo);
		rig.Assets.OnEcho = x => Find(x, rig.Assets.Toll)!.TryActivate(out _);
		rig.ServerAssets.OnEcho = x => _ = isRefused || Find(x, rig.ServerAssets.Toll)!.TryActivate(out _);
		rig.Idle(20);
		rig.Press("chant");
		rig.Idle(20);
		long corrections = rig.Mirror.Corrections;

		rig.LosesServerPackets = true;
		rig.Press("right");
		rig.Idle(TollBehavior.Ticks + 20);
		rig.Assets.Watcher!.Watched.Should().Be(TollBehavior.Ticks - 1);
		rig.LosesServerPackets = false;
		rig.Idle(60);

		rig.ServerAssets.Watcher!.Watched.Should().Be(isRefused ? 0 : TollBehavior.Ticks - 1);
		rig.Assets.Watcher.Watched.Should().BeLessThanOrEqualTo(rig.ServerAssets.Watcher.Watched + 1);
		rig.Mirror.Corrections.Should().Be(corrections + (isRefused ? 1 : 0));
	}

	// Applied with other data here than on the server, or not at all by one of them the first time.
	[Theory]
	[Trait("Networking", "Prediction")]
	[InlineData(new[] { 1f }, new[] { 5f })]
	[InlineData(new[] { 1f, 5 }, new[] { 5f })]
	[InlineData(new[] { 5f }, new[] { 1f, 5 })]
	public void An_effect_takes_the_data_the_server_applied_it_with(float[] here, float[] there)
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		rig.Idle(20);

		EchoOnBoth(rig, player, x => Apply(x, here), x => Apply(x, there));
		rig.Idle(60);
		long corrections = rig.Mirror.Corrections;
		rig.Idle(60);

		player.EffectsManager.GetActiveEffects().Select(x => x.TryGetContextData(out float data) ? data : -1)
			.Should().Equal(there);
		player.Attributes[Morale].CurrentValue.Should().Be(rig.ServerPlayer.Attributes[Morale].CurrentValue);
		rig.Mirror.Corrections.Should().Be(corrections);

		void Apply(Player x, float[] amounts)
		{
			foreach (float amount in amounts)
			{
				x.EffectsManager.ApplyEffect(
					new Effect((x == player ? rig.Assets : rig.ServerAssets).Boost, new EffectOwnership(x, x)),
					amount);
			}
		}
	}

	// The server applied it with nothing, with data nothing is registered for, or with the same value as another type.
	[Theory]
	[Trait("Networking", "Prediction")]
	[InlineData(null, false, false)]
	[InlineData("unregistered", true, false)]
	[InlineData(1f, true, true)]
	public void An_effect_has_data_of_its_own_only_where_the_server_s_is_not_known(object? there, bool any, bool typed)
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		rig.Idle(20);

		// The levels differ, so a correction has the effect be as the server's.
		EchoOnBoth(
			rig,
			player,
			x => x.EffectsManager.ApplyEffect<object>(Boost(x, rig.Assets, 2), 1f),
			x => Apply(x, Boost(x, rig.ServerAssets, 1)));
		rig.Idle(60);

		ActiveEffectHandle boost = player.EffectsManager.GetActiveEffects().Should().ContainSingle().Subject;
		boost.Level.Should().Be(1);
		boost.TryGetContextData(out object? own).Should().Be(any && !typed);
		boost.TryGetContextData(out float data).Should().Be(typed);
		data.Should().Be(typed ? 1 : 0);
		(own is null).Should().Be(!any || typed);

		static Effect Boost(Player player, Assets assets, int level)
		{
			return new Effect(assets.Boost, new EffectOwnership(player, player), level);
		}

		void Apply(Player x, Effect effect)
		{
			switch (there)
			{
				case float amount:
					x.EffectsManager.ApplyEffect(effect, amount);
					break;

				case string text:
					x.EffectsManager.ApplyEffect(effect, text);
					break;

				default:
					x.EffectsManager.ApplyEffect(effect);
					break;
			}
		}
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void An_effect_put_back_as_it_was_has_the_data_it_had()
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		GrantOnBoth(rig, player, x => x.Echo);
		rig.Assets.OnEcho = x => Boost(x, rig.Assets, 1);
		rig.ServerAssets.OnEcho = x => Boost(x, rig.ServerAssets, 5);
		rig.Idle(20);
		rig.LosesServerPackets = true;
		rig.Press("right");
		rig.Idle(10);
		ActiveEffectHandle boost = player.EffectsManager.GetActiveEffects().Should().ContainSingle().Subject;
		EntitySnapshot before = EntitySimulation.CaptureSnapshot(player);
		rig.LosesServerPackets = false;
		rig.Idle(60);
		boost.TryGetContextData(out float data).Should().BeTrue();
		data.Should().Be(5);

		EntitySimulation.RestoreSnapshot(player, before);

		boost.TryGetContextData(out data).Should().BeTrue();
		data.Should().Be(1);

		static void Boost(Player player, Assets assets, float amount)
		{
			player.EffectsManager.ApplyEffect(new Effect(assets.Boost, new EffectOwnership(player, player)), amount);
		}
	}

	// The server's data against 1, 2 and 3 here, started in one tick with the same magnitude.
	[Theory]
	[Trait("Networking", "Prediction")]
	[InlineData(new[] { 2, 3 }, 1)]
	[InlineData(new[] { 1, 3 }, 1)]
	[InlineData(new[] { 3, 1, 2 }, 0)]
	public void A_run_as_near_in_magnitude_is_the_server_s_with_the_same_data(int[] server, int corrections)
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		GrantOnBoth(rig, player, x => x.Charge);
		rig.Idle(20);
		long before = rig.Mirror.Corrections;

		EchoOnBoth(rig, player, x => Start(x, rig.Assets, [1, 2, 3]), x => Start(x, rig.ServerAssets, server));
		rig.Idle(60);

		Forces(rig.Assets).Should().Equal(Forces(rig.ServerAssets));
		rig.Mirror.Corrections.Should().Be(before + corrections);

		rig.ServerAssets.Charges[0].InstanceHandle.End();
		rig.Idle(60);

		Forces(rig.Assets).Should().HaveCount(server.Length - 1).And.Equal(Forces(rig.ServerAssets));

		static void Start(Player player, Assets assets, int[] forces)
		{
			foreach (int force in forces)
			{
				Find(player, assets.Charge)!.TryActivate(new BlowData(force, "north"), out _).Should().BeTrue();
			}
		}

		static int[] Forces(Assets assets)
		{
			return
			[
				.. assets.Charges
					.Where(x => x.InstanceHandle.IsActive)
					.Select(x => ((BlowData)x.UntypedData!).Force)
					.Order(),
			];
		}
	}

	// The server refuses one of two with the same magnitude, the other is over here alone, and no packet comes for
	// longer than the client remembers.
	[Theory]
	[Trait("Networking", "Prediction")]
	[InlineData(1, 2)]
	[InlineData(2, 1)]
	public void A_run_the_server_refused_does_not_go_on_with_its_own_data(int accepted, int refused)
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		GrantOnBoth(rig, player, x => x.Charge);
		rig.Idle(20);
		rig.LosesServerPackets = true;
		EchoOnBoth(
			rig,
			player,
			x => Start(x, rig.Assets, [1, 2]),
			x => Start(x, rig.ServerAssets, [accepted]));
		rig.Idle(5);
		rig.Assets.Charges.Single(x => Force(x) == accepted).InstanceHandle.End();
		rig.Idle(200);
		Going(rig.Assets).Should().Equal(refused);
		rig.LosesServerPackets = false;
		rig.Idle(100);

		Going(rig.ServerAssets).Should().Equal(accepted);
		Going(rig.Assets).Should().Equal(accepted);

		static void Start(Player player, Assets assets, int[] forces)
		{
			foreach (int force in forces)
			{
				Find(player, assets.Charge)!.TryActivate(new BlowData(force, "north"), out _).Should().BeTrue();
			}
		}

		static int Force(AbilityBehaviorContext context)
		{
			return ((BlowData)context.UntypedData!).Force;
		}

		static int[] Going(Assets assets)
		{
			return [.. assets.Charges.Where(x => x.InstanceHandle.IsActive).Select(Force)];
		}
	}

	// Its data is of a class without an equality of its own, and arrives rounded.
	[Fact]
	[Trait("Networking", "Prediction")]
	public void A_run_heard_of_late_is_the_server_s_with_the_same_data()
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		GrantOnBoth(rig, player, x => x.Charge);
		rig.Idle(20);
		rig.LosesServerPackets = true;
		EchoOnBoth(rig, player, x => Start(x, rig.Assets), x => Start(x, rig.ServerAssets));
		rig.Idle(200);
		rig.LosesServerPackets = false;
		rig.Idle(60);

		rig.Assets.Charges.Should().ContainSingle().Which.InstanceHandle.IsActive.Should().BeTrue();

		static void Start(Player player, Assets assets)
		{
			Find(player, assets.Charge)!.TryActivate(new Parcel(2.3f), out _).Should().BeTrue();
		}
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void A_run_heard_of_late_is_the_server_s_when_both_have_null_data()
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		GrantOnBoth(rig, player, x => x.Charge);
		rig.Idle(20);
		rig.LosesServerPackets = true;
		EchoOnBoth(rig, player, x => Start(x, rig.Assets), x => Start(x, rig.ServerAssets));
		rig.Idle(200);
		rig.LosesServerPackets = false;
		rig.Idle(60);

		rig.Assets.Charges.Should().ContainSingle().Which.InstanceHandle.IsActive.Should().BeTrue();

		static void Start(Player player, Assets assets)
		{
			Find(player, assets.Charge)!.TryActivate<Purse?>(null, out _).Should().BeTrue();
		}
	}

	// Two runs here, and the server ends or refuses the first: a type derived from the other's, a type nothing is
	// registered for next to no data, and that the other way around.
	[Theory]
	[Trait("Networking", "Prediction")]
	[InlineData("derived", "base", true)]
	[InlineData("base", "derived", true)]
	[InlineData("unregistered", "none", false)]
	[InlineData("none", "unregistered", false)]
	public void A_run_is_the_server_s_with_the_same_kind_of_data(string first, string second, bool refuses)
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		GrantOnBoth(rig, player, x => x.Charge);
		rig.Idle(20);
		EchoOnBoth(
			rig,
			player,
			x => Start(x, rig.Assets, first, second),
			x => Start(x, rig.ServerAssets, refuses ? [second] : [first, second]));
		rig.Idle(60);

		if (!refuses)
		{
			rig.ServerAssets.Charges[0].InstanceHandle.End();
			rig.Idle(60);
		}

		rig.Assets.Charges.Should().HaveCount(2, "neither starts again");
		rig.Assets.Charges[0].InstanceHandle.IsActive.Should().BeFalse();
		rig.Assets.Charges[1].InstanceHandle.IsActive.Should().BeTrue();

		static void Start(Player player, Assets assets, params string[] kinds)
		{
			AbilityHandle charge = Find(player, assets.Charge)!;

			foreach (string kind in kinds)
			{
				_ = kind switch
				{
					"base" => charge.TryActivate(new Toll(7), out _),
					"derived" => charge.TryActivate(new HeavyToll(7, 2), out _),
					"unregistered" => charge.TryActivate(new UnsentData(1), out _),
					_ => charge.TryActivate(out _),
				};
			}
		}
	}

	// The server's magnitudes against 1, 2 and 3 here, started in one tick: the first or the second refused, in another
	// order, slightly off, and one never started here.
	[Theory]
	[Trait("Networking", "Prediction")]
	[InlineData(new[] { 2f, 3 }, new[] { 2f, 3 }, 1)]
	[InlineData(new[] { 1f, 3 }, new[] { 1f, 3 }, 1)]
	[InlineData(new[] { 3f, 1, 2 }, new[] { 1f, 2, 3 }, 0)]
	[InlineData(new[] { 2.01f, 2.99f }, new[] { 2f, 3 }, 1)]
	[InlineData(new[] { 9f, 1, 2, 3 }, new[] { 1f, 2, 3, 9 }, 1)]
	public void A_run_is_the_server_s_with_the_nearest_magnitude(float[] server, float[] kept, int corrections)
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		GrantOnBoth(rig, player, x => x.Charge);
		rig.Idle(20);
		long before = rig.Mirror.Corrections;

		EchoOnBoth(rig, player, x => Start(x, rig.Assets, [1, 2, 3]), x => Start(x, rig.ServerAssets, server));
		rig.Idle(60);

		rig.Assets.Charges.Where(x => x.InstanceHandle.IsActive).Select(x => x.Magnitude).Order()
			.Should().Equal(kept);
		rig.Mirror.Corrections.Should().Be(before + corrections);

		rig.ServerAssets.Charges[0].InstanceHandle.End();
		rig.Idle(60);

		rig.Assets.Charges.Count(x => x.InstanceHandle.IsActive).Should().Be(server.Length - 1);
		rig.Assets.Charges.Where(x => x.InstanceHandle.IsActive)
			.Should().NotContain(x => Math.Abs(x.Magnitude - server[0]) < 0.5f);

		static void Start(Player player, Assets assets, float[] magnitudes)
		{
			foreach (float magnitude in magnitudes)
			{
				Find(player, assets.Charge)!.TryActivate(out _, magnitude: magnitude);
			}
		}
	}

	// In another order on the server, and all over here before the owner hears of any.
	[Fact]
	[Trait("Networking", "Prediction")]
	public void A_run_that_is_over_is_still_the_server_s_with_the_nearest_magnitude()
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		GrantOnBoth(rig, player, x => x.Charge);
		GrantOnBoth(rig, player, x => x.Echo);
		rig.Assets.OnEcho = x => Act(x, rig.Assets, [2, 9]);
		rig.ServerAssets.OnEcho = x => Act(x, rig.ServerAssets, [9, 2]);
		rig.Idle(20);
		long corrections = rig.Mirror.Corrections;

		rig.LosesServerPackets = true;
		rig.Press("right");
		rig.Idle(10);
		rig.Press("right");
		rig.Idle(10);
		rig.Press("right");
		rig.Idle(20);
		rig.LosesServerPackets = false;
		rig.Idle(60);

		rig.ServerAssets.Charges.Should().HaveCount(2).And.NotContain(x => x.InstanceHandle.IsActive);
		rig.Assets.Charges.Should().HaveCount(2).And.NotContain(x => x.InstanceHandle.IsActive);
		rig.Mirror.Corrections.Should().Be(corrections);

		// The first press starts both, the second ends the one of 2, and the third the other.
		static void Act(Player player, Assets assets, float[] magnitudes)
		{
			if (assets.Charges.Count == 0)
			{
				foreach (float magnitude in magnitudes)
				{
					Find(player, assets.Charge)!.TryActivate(out _, magnitude: magnitude);
				}

				return;
			}

			assets.Charges.Where(x => x.InstanceHandle.IsActive).MinBy(x => x.Magnitude)!.InstanceHandle.End();
		}
	}

	// The server refuses one of two started in one tick, and the other is over here before the owner hears of it.
	[Theory]
	[Trait("Networking", "Prediction")]
	[InlineData(1f, 2f)]
	[InlineData(2f, 1f)]
	public void A_run_the_server_refused_is_not_taken_for_one_that_is_over(float accepted, float refused)
	{
		// Those going on here at the second press, as it last ran.
		float[] going = [];
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		GrantOnBoth(rig, player, x => x.Charge);
		GrantOnBoth(rig, player, x => x.Echo);
		rig.Assets.OnEcho = x =>
		{
			going = [.. rig.Assets.Charges.Where(x => x.InstanceHandle.IsActive).Select(x => x.Magnitude)];
			Act(x, rig.Assets, [1, 2]);
		};

		rig.ServerAssets.OnEcho = x => Act(x, rig.ServerAssets, [accepted]);
		rig.Idle(20);

		// The first press starts them, and the second ends the one the server has.
		rig.LosesServerPackets = true;
		rig.Press("right");
		rig.Idle(10);
		rig.Press("right");
		rig.Idle(20);
		rig.Assets.Charges.Should().ContainSingle(x => x.InstanceHandle.IsActive)
			.Which.Magnitude.Should().Be(refused);
		rig.LosesServerPackets = false;
		rig.Idle(60);

		rig.ServerAssets.Charges.Should().ContainSingle().Which.InstanceHandle.IsActive.Should().BeFalse();
		rig.Assets.Charges.Should().NotContain(x => x.InstanceHandle.IsActive);
		going.Should().ContainSingle().Which.Should().Be(accepted);

		void Act(Player player, Assets assets, float[] magnitudes)
		{
			if (assets.Charges.Count == 0)
			{
				foreach (float magnitude in magnitudes)
				{
					Find(player, assets.Charge)!.TryActivate(out _, magnitude: magnitude);
				}

				return;
			}

			assets.Charges.Single(x => x.InstanceHandle.IsActive && Math.Abs(x.Magnitude - accepted) < 0.5f)
				.InstanceHandle.End();
		}
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void A_run_without_a_behavior_is_the_server_s_with_the_same_magnitude_however_late_it_is_heard_of()
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		GrantOnBoth(rig, player, x => x.Burden);
		rig.Idle(20);
		int ended = 0;
		player.Abilities.OnAbilityEnded += x => ended += x.Ability == Find(player, rig.Assets.Burden) ? 1 : 0;
		rig.LosesServerPackets = true;

		EchoOnBoth(
			rig,
			player,
			x => Find(x, rig.Assets.Burden)!.TryActivate(out _, magnitude: 2.5f),
			x => Find(x, rig.ServerAssets.Burden)!.TryActivate(out _, magnitude: 2.5f));
		rig.Idle(200);
		rig.LosesServerPackets = false;
		rig.Idle(60);

		Find(player, rig.Assets.Burden)!.IsActive.Should().BeTrue();
		ended.Should().Be(0);
	}

	// The server refuses one of two, and the other is over here alone. The gap is within what's kept, and beyond it.
	[Theory]
	[Trait("Networking", "Prediction")]
	[InlineData(1f, 2f, 20)]
	[InlineData(2f, 1f, 20)]
	[InlineData(1f, 2f, 90)]
	[InlineData(2f, 1f, 90)]
	[InlineData(1f, 2f, 200)]
	[InlineData(2f, 1f, 200)]
	public void A_run_over_here_alone_does_not_have_the_refused_one_go_on_for_it(float accepted, float refused, int gap)
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		GrantOnBoth(rig, player, x => x.Charge);
		rig.Idle(20);
		rig.LosesServerPackets = true;
		EchoOnBoth(
			rig,
			player,
			x => Start(x, rig.Assets, [1, 2]),
			x => Start(x, rig.ServerAssets, [accepted]));
		rig.Idle(5);
		rig.Assets.Charges.Single(x => Math.Abs(x.Magnitude - accepted) < 0.5f).InstanceHandle.End();
		rig.Idle(gap);
		rig.Assets.Charges.Should().ContainSingle(x => x.InstanceHandle.IsActive)
			.Which.Magnitude.Should().Be(refused);
		rig.LosesServerPackets = false;
		rig.Idle(100);

		rig.ServerAssets.Charges.Should().ContainSingle().Which.InstanceHandle.IsActive.Should().BeTrue();
		rig.Assets.Charges.Where(x => x.InstanceHandle.IsActive).Select(x => x.Magnitude).Should().Equal(accepted);

		static void Start(Player player, Assets assets, float[] magnitudes)
		{
			foreach (float magnitude in magnitudes)
			{
				Find(player, assets.Charge)!.TryActivate(out _, magnitude: magnitude);
			}
		}
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void A_run_gets_the_target_the_server_s_has_once_the_owner_hears_of_it()
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		Player target = rig.AddDummy();
		var relevancy = new SwitchedRelevancy { Hidden = target };
		rig.Server.Replication!.Relevancy = relevancy;
		GrantOnBoth(rig, player, x => x.Charge);
		rig.Idle(60);
		rig.Mirror.Entities.Should().NotContain(x => x.NetworkId == target.NetworkId);

		Find(rig.ServerPlayer, rig.ServerAssets.Charge)!.TryActivate(out _, target).Should().BeTrue();
		rig.Idle(20);
		rig.Assets.Charges.Should().ContainSingle(x => x.InstanceHandle.IsActive).Which.Target.Should().BeNull();

		relevancy.Hidden = null;
		rig.Idle(60);

		rig.Assets.Charges.Should().ContainSingle(x => x.InstanceHandle.IsActive)
			.Which.Target!.NetworkId.Should().Be(target.NetworkId);
	}

	// Before the owner hears of the run, and after.
	[Theory]
	[Trait("Networking", "Prediction")]
	[InlineData(0)]
	[InlineData(1)]
	[InlineData(30)]
	public void A_run_gets_the_target_whose_id_the_server_s_has_only_later(int wait)
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		GrantOnBoth(rig, player, x => x.Charge);
		rig.Idle(20);
		rig.Server.Replication!.SendInterval = 4;
		var target = new Player(rig.ServerAssets, rig.ServerCues);

		Find(rig.ServerPlayer, rig.ServerAssets.Charge)!.TryActivate(out _, target).Should().BeTrue();
		rig.Idle(wait);
		target.NetworkId = rig.Server.Replication.AllocateId();
		rig.Server.Replication.Register(target, 0, PeerId.None);
		rig.Idle(60);

		rig.Assets.Charges.Should().ContainSingle(x => x.InstanceHandle.IsActive)
			.Which.Target!.NetworkId.Should().Be(target.NetworkId);
	}

	// As one the owner spawned does, once the server's spawn arrives.
	[Theory]
	[Trait("Networking", "Prediction")]
	[InlineData(true)]
	[InlineData(false)]
	public void A_run_whose_target_gets_an_id_is_the_server_s_only_with_that_target(bool isSame)
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		NetworkEntityId id = rig.Server.Replication!.AllocateId();
		var there = new Player(rig.ServerAssets, rig.ServerCues) { NetworkId = id };
		var here = new Player(rig.Assets, rig.ClientCues);
		GrantOnBoth(rig, player, x => x.Charge);
		rig.Idle(20);

		EchoOnBoth(
			rig,
			player,
			x => Find(x, rig.Assets.Charge)!.TryActivate(out _, here),
			x => Find(x, rig.ServerAssets.Charge)!.TryActivate(out _, there));
		AbilityBehaviorContext run = rig.Assets.Charges.Should().ContainSingle().Subject;
		run.InstanceHandle.IsActive.Should().BeTrue();

		here.NetworkId = isSame ? id : rig.Server.Replication.AllocateId();
		rig.Idle(20);

		run.InstanceHandle.IsActive.Should().Be(isSame);
		rig.Assets.Charges.Should().ContainSingle(x => x.InstanceHandle.IsActive);
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void A_run_the_server_ends_before_its_owner_hears_it_started_ends_here_too()
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		AbilityHandle ability = rig.ServerPlayer.Abilities.GrantAbilityPermanently(
			rig.ServerAssets.Hold,
			1,
			LevelComparison.None,
			null);
		rig.Idle(20);
		AbilityHandle here = Find(player, rig.Assets.Hold)!;
		long corrections = rig.Mirror.Corrections;

		rig.LosesServerPackets = true;
		rig.Press("right");
		rig.Idle(10);
		ability.IsActive.Should().BeTrue();
		ability.Cancel();
		rig.Idle(10);
		here.IsActive.Should().BeTrue();
		rig.LosesServerPackets = false;
		rig.Idle(30);

		here.IsActive.Should().BeFalse();
		rig.Mirror.Corrections.Should().Be(corrections + 1);
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void What_an_event_only_the_server_raises_grants_stays_as_a_grant_both_have_ends()
	{
		var lends = new Dictionary<Player, AbilityHandle>();
		var rig = new Rig(NetworkConditions.Good) { AtSetup = GrantBoth };
		Player player = rig.JoinWithPlayer();
		rig.Press("spark");
		rig.Idle(20);
		rig.ServerPlayer.Events.Raise(new EventData
		{
			EventTags = new TagContainer(rig.ServerAssets.Tags, [rig.ServerAssets.Tag("event.blow")]),
			Target = rig.ServerPlayer,
		});
		rig.Idle(20);
		AbilityHandle strike = Find(player, rig.Assets.Strike)!;
		strike.IsValid.Should().BeTrue();

		rig.Press("chant");
		rig.Idle(20);
		long corrections = rig.Mirror.Corrections;
		EchoOnBoth(rig, player, x => lends[x].Cancel(), x => lends[x].Cancel());
		rig.Idle(20);

		Find(rig.ServerPlayer, rig.ServerAssets.Strike)!.IsValid.Should().BeTrue();
		strike.IsValid.Should().BeTrue();
		rig.Mirror.Corrections.Should().BeLessThanOrEqualTo(corrections + 1, "only the grant of the echo takes one");

		// One that both run, and one that waits for an event only the server raises.
		void GrantBoth(Player player, Assets assets)
		{
			var graph = new Graph();
			var listener = new EventListenerNode();
			var lend = new GrantAbilityNode();
			graph.AddNode(listener);
			graph.AddNode(lend);
			graph.VariableDefinitions.DefineObjectVariable("blow", assets.Tag("event.blow"));
			graph.VariableDefinitions.DefineObjectVariable("strike", assets.Strike);
			graph.VariableDefinitions.DefineObjectProperty("owner", new AbilityOwnerResolver());
			listener.BindInput(EventListenerNode.EventTagInput, "blow");
			listener.BindInput(EventListenerNode.ListenOnInput, "owner");
			lend.BindInput(GrantAbilityNode.AbilityDataInput, "strike");
			lend.BindInput(GrantAbilityNode.SourceInput, "owner");
			graph.AddConnection(new Connection(
				graph.EntryNode.OutputPorts[EntryNode.OutputPort],
				listener.InputPorts[StateNode<EventListenerNodeContext>.InputPort]));
			graph.AddConnection(new Connection(
				listener.OutputPorts[EventListenerNode.OnEventPort],
				lend.InputPorts[StateNode<GrantAbilityNodeContext>.InputPort]));
			player.Abilities.GrantAbilityPermanently(
				new AbilityData(
					"Avenge",
					behaviorFactory: () => new GraphAbilityBehavior(graph),
					inputBinding: AbilityInputBinding.ForAction("spark")),
				1,
				LevelComparison.None,
				player);
			lends[player] = player.Abilities.GrantAbilityPermanently(
				new AbilityData(
					"Lend",
					behaviorFactory: () => new GraphAbilityBehavior(Assets.Lending(assets.Strike)),
					inputBinding: AbilityInputBinding.ForAction("chant")),
				1,
				LevelComparison.None,
				player);
		}
	}

	[Theory]
	[Trait("Networking", "Prediction")]
	[InlineData(true, 5)]
	[InlineData(false, 5)]
	[InlineData(true, 200)]
	[InlineData(false, 200)]
	public void A_run_that_only_ended_here_starts_again(bool isCoded, int ticks)
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		AbilityHandle ability = rig.ServerPlayer.Abilities.GrantAbilityPermanently(
			isCoded ? rig.ServerAssets.Hold : rig.ServerAssets.Vow,
			1,
			LevelComparison.None,
			null);
		rig.Idle(20);
		AbilityHandle here = Find(player, isCoded ? rig.Assets.Hold : rig.Assets.Vow)!;
		rig.Press("right");
		rig.Idle(ticks);
		here.IsActive.Should().BeTrue();
		long corrections = rig.Mirror.Corrections;

		for (int i = 1; i <= 3; i++)
		{
			here.Cancel();
			rig.Idle(60);

			ability.IsActive.Should().BeTrue();
			here.IsActive.Should().BeTrue();
			rig.Mirror.Corrections.Should().BeLessThanOrEqualTo(corrections + (2 * i));
		}
	}

	[Theory]
	[Trait("Networking", "Prediction")]
	[InlineData(false)]
	[InlineData(true)]
	public void A_run_starts_again_once_nothing_ends_it_here_anymore(bool isFromOutside)
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		AbilityHandle ability = rig.ServerPlayer.Abilities.GrantAbilityPermanently(
			rig.ServerAssets.Hold,
			1,
			LevelComparison.None,
			null);
		rig.Idle(20);
		AbilityHandle here = Find(player, rig.Assets.Hold)!;
		StartHold(rig, ability, isFromOutside);
		bool endsHere = true;

		player.Abilities.OnAbilityActivated += x =>
		{
			if (x == here && endsHere)
			{
				here.Cancel();
			}
		};

		here.Cancel();
		rig.Idle(30);
		endsHere = false;
		rig.Idle(60);
		long corrections = rig.Mirror.Corrections;
		rig.Idle(30);

		ability.IsActive.Should().BeTrue();
		here.IsActive.Should().BeTrue();
		rig.Mirror.Corrections.Should().Be(corrections);
	}

	[Theory]
	[Trait("Networking", "Prediction")]
	[InlineData(false)]
	[InlineData(true)]
	public void A_run_that_ends_here_at_once_is_not_started_at_every_check(bool isFromOutside)
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		AbilityHandle ability = rig.ServerPlayer.Abilities.GrantAbilityPermanently(
			rig.ServerAssets.Hold,
			1,
			LevelComparison.None,
			null);
		rig.Idle(20);
		AbilityHandle here = Find(player, rig.Assets.Hold)!;
		StartHold(rig, ability, isFromOutside);
		int starts = 0;

		player.Abilities.OnAbilityActivated += x =>
		{
			if (x == here)
			{
				starts++;
				here.Cancel();
			}
		};

		here.Cancel();
		rig.Idle(240);

		starts.Should().BeLessThan(20, "each time it waits twice as long");
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void A_run_the_server_ended_that_ends_here_at_once_is_started_again_only_once()
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		GrantOnBoth(rig, player, x => x.Toll);
		GrantOnBoth(rig, player, x => x.Echo);
		rig.Assets.OnEcho = x => Find(x, rig.Assets.Toll)!.TryActivate(out _);
		rig.ServerAssets.OnEcho = x => Find(x, rig.ServerAssets.Toll)!.TryActivate(out _);
		rig.Idle(20);
		AbilityHandle here = Find(player, rig.Assets.Toll)!;
		long corrections = rig.Mirror.Corrections;

		player.Abilities.OnAbilityActivated += x =>
		{
			if (x == here)
			{
				here.Cancel();
			}
		};

		rig.LosesServerPackets = true;
		rig.Press("right");
		rig.Idle(TollBehavior.Ticks + 20);
		rig.LosesServerPackets = false;
		rig.Idle(120);

		rig.Mirror.Corrections.Should().Be(corrections + 1);
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void A_run_starts_here_in_place_of_one_the_server_ended_the_tick_before()
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		AbilityHandle ability = rig.ServerPlayer.Abilities.GrantAbilityPermanently(
			rig.ServerAssets.Vow,
			1,
			LevelComparison.None,
			null);
		rig.Idle(20);
		rig.Press("right");
		rig.Idle(30);
		AbilityHandle here = Find(player, rig.Assets.Vow)!;
		here.IsActive.Should().BeTrue();
		long corrections = rig.Mirror.Corrections;

		ability.Cancel();
		rig.InServerTick(() => ability.TryActivate(out _));
		rig.Idle(30);

		ability.IsActive.Should().BeTrue();
		here.IsActive.Should().BeTrue();
		rig.Mirror.Corrections.Should().Be(corrections + 1, "the old run ends before the new one starts");
	}

	[Theory]
	[InlineData("server code")]
	[InlineData("an instant effect")]
	[InlineData("a hidden instant effect")]
	[InlineData("a hidden effect")]
	[Trait("Networking", "Prediction")]
	public void The_owner_has_what_only_the_server_grants(string by)
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		Player other = rig.AddDummy();
		AbilityData gift = rig.ServerAssets.Gift;

		if (by == "server code")
		{
			rig.ServerPlayer.Abilities.GrantAbilityPermanently(gift, 3, LevelComparison.None, other);
		}
		else
		{
			Teach(
				rig,
				GiftOf(
					gift,
					3,
					by.Contains("hidden") ? EffectVisibility.ServerOnly : EffectVisibility.Public,
					by.Contains("instant") ? DurationType.Instant : DurationType.Infinite),
				other);
		}

		rig.Idle(20);
		long corrections = rig.Mirror.Corrections;
		rig.Idle(20);

		AbilityHandle? mine = Find(player, rig.Assets.Gift);
		mine.Should().NotBeNull();
		mine.Level.Should().Be(3);

		rig.Hold("right", 20);

		Find(rig.ServerPlayer, gift)!.IsActive.Should().BeTrue();
		mine.IsActive.Should().BeTrue("its input started it on both");
		rig.Mirror.Corrections.Should().Be(corrections);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	[Trait("Networking", "Prediction")]
	public void The_owner_s_ability_takes_the_level_the_server_gives_it(bool byHiddenEffect)
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();

		if (byHiddenEffect)
		{
			Teach(
				rig,
				GiftOf(rig.ServerAssets.Dash, 4, EffectVisibility.ServerOnly, DurationType.Infinite),
				rig.ServerPlayer);
		}
		else
		{
			rig.ServerPlayer.Abilities.GrantAbilityPermanently(
				rig.ServerAssets.Dash, 4, LevelComparison.Higher, rig.ServerPlayer);
		}

		rig.Idle(20);
		long corrections = rig.Mirror.Corrections;
		rig.Idle(20);

		Find(player, rig.Assets.Dash)!.Level.Should().Be(4);
		rig.Mirror.Corrections.Should().Be(corrections);
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void The_owner_s_abilities_stay_the_server_s_through_every_change()
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		Player other = rig.AddDummy();
		var trap = new Player(rig.ServerAssets, rig.ServerCues);
		var secondTrap = new Player(rig.ServerAssets, rig.ServerCues);
		EntityAbilities abilities = rig.ServerPlayer.Abilities;
		Assets assets = rig.ServerAssets;

		// Put in after the one the owner grants itself, but before it on the server.
		rig.LosesServerPackets = true;
		AbilityHandle first = abilities.GrantAbilityPermanently(assets.Gift, 1, LevelComparison.None, trap);
		abilities.GrantAbilityPermanently(assets.Gift, 2, LevelComparison.None, secondTrap);
		player.Abilities.GrantAbilityPermanently(rig.Assets.Gift, 3, LevelComparison.None, null);
		rig.Idle(3);
		abilities.GrantAbilityPermanently(assets.Gift, 3, LevelComparison.None, null);
		rig.LosesServerPackets = false;
		AssertSame();

		abilities.ClearAbility(first);
		AssertSame();

		ActiveEffectHandle lesson = Teach(rig, LessonIn(EffectVisibility.ServerOnly, assets.Poise), other);
		Run(rig, assets.Poise, other);
		rig.Idle(12);
		long corrections = rig.Mirror.Corrections;
		rig.ServerPlayer.EffectsManager.RemoveEffect(lesson);
		AssertSame();
		rig.Mirror.Corrections.Should().Be(corrections + 1, "the owner knows the ability goes with its run");

		void AssertSame()
		{
			rig.Idle(60);
			(int Level, bool IsActive)[] onServer = [.. abilities.GrantedAbilities.Select(x => (x.Level, x.IsActive))];
			player.Abilities.GrantedAbilities.Select(x => (x.Level, x.IsActive)).Should().Equal(onServer);
		}
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void An_effect_a_handler_takes_away_as_the_server_changes_it_leaves_nothing()
	{
		var rig = new Rig(NetworkConditions.Good) { OwnerReusesPlayer = true };
		Player player = rig.JoinWithPlayer();
		int morale = player.Attributes[Morale].CurrentValue;
		var effect = new Effect(rig.ServerAssets.Focus, new EffectOwnership(null, null));
		ActiveEffectHandle there = rig.ServerPlayer.EffectsManager.ApplyEffect(effect)!;
		ActiveEffectHandle slow = rig.ServerPlayer.EffectsManager.ApplyEffect(
			new Effect(rig.ServerAssets.Slow, new EffectOwnership(null, null)))!;
		rig.Idle(20);
		ActiveEffectHandle here = player.EffectsManager.GetActiveEffects()
			.Single(x => x.Effect!.EffectData == rig.Assets.Focus);
		here.IsInhibited.Should().BeTrue();
		player.EffectsManager.OnActiveEffectChanged += x =>
		{
			if (x == here)
			{
				player.EffectsManager.RemoveEffect(x);
			}
		};

		effect.SetLevel(2);
		rig.ServerPlayer.EffectsManager.RemoveEffect(slow);
		rig.Idle(20);

		here.IsValid.Should().BeFalse();
		player.Attributes[Morale].CurrentValue.Should().Be(morale + 10, "the server still has it");

		rig.ServerPlayer.EffectsManager.RemoveEffect(there);
		rig.Idle(20);
		rig.Server.Replication!.Unregister(rig.ServerPlayer);
		rig.Idle(20);

		player.EffectsManager.GetActiveEffects().Should().BeEmpty();
		player.Attributes[Morale].CurrentValue.Should().Be(morale);
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void An_effect_a_handler_takes_away_as_it_comes_back_is_there_once()
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		Apply(rig, rig.ServerAssets.Rally);
		rig.Idle(20);
		int removals = 0;

		player.EffectsManager.OnActiveEffectAdded += x =>
		{
			if (removals++ == 0)
			{
				player.EffectsManager.RemoveEffect(x);
			}
		};

		player.EffectsManager.RemoveEffect(player.EffectsManager.GetActiveEffects().Single());
		rig.Idle(40);
		long corrections = rig.Mirror.Corrections;
		rig.Idle(30);

		removals.Should().BePositive();
		player.EffectsManager.GetActiveEffects().Should().ContainSingle();
		rig.Mirror.Corrections.Should().Be(corrections);
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void The_owner_s_abilities_take_the_order_the_server_granted_them_in()
	{
		var rig = new Rig(NetworkConditions.Good) { OwnerGrantsDashLast = true };
		Player player = rig.JoinWithPlayer();
		rig.Idle(30);
		long corrections = rig.Mirror.Corrections;
		rig.Idle(30);

		player.Abilities.GrantedAbilities.First().Should().Be(Find(player, rig.Assets.Dash));
		rig.Mirror.Corrections.Should().Be(corrections);
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void The_owner_s_triggers_answer_an_event_in_the_order_the_server_granted_them_in()
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		EntityAbilities abilities = rig.ServerPlayer.Abilities;

		// The owner has the second one before the server grants both.
		rig.LosesServerPackets = true;
		player.Abilities.GrantAbilityPermanently(rig.Assets.Riposte, 1, LevelComparison.None, null);
		rig.Idle(20);
		abilities.GrantAbilityPermanently(rig.ServerAssets.Strike, 1, LevelComparison.None, null);
		abilities.GrantAbilityPermanently(rig.ServerAssets.Riposte, 1, LevelComparison.None, null);
		rig.LosesServerPackets = false;
		rig.Idle(60);
		long corrections = rig.Mirror.Corrections;

		rig.RaiseInputEvent("event.hit");
		Find(player, rig.Assets.Strike)!.IsActive.Should().BeTrue();
		Find(player, rig.Assets.Riposte)!.IsActive.Should().BeFalse("the first one refuses it");

		rig.Idle(15);
		Find(rig.ServerPlayer, rig.ServerAssets.Strike)!.IsActive.Should().BeTrue();
		rig.Mirror.Corrections.Should().Be(corrections);
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void The_owner_loses_every_ability_when_the_server_never_had_one()
	{
		var rig = new Rig(NetworkConditions.Good) { ServerHasNoAbilities = true };
		Player player = rig.JoinWithPlayer();
		long corrections = rig.Mirror.Corrections;
		rig.Idle(20);

		player.Abilities.GrantedAbilities.Should().BeEmpty();
		rig.Mirror.Corrections.Should().Be(corrections);
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void An_ability_a_handler_grants_as_the_owner_takes_in_the_server_s_is_granted_once()
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		GrantRiposteAfterStrike(rig.ServerPlayer, rig.ServerAssets);
		GrantRiposteAfterStrike(player, rig.Assets);
		var granted = new List<AbilityHandle>();
		player.Abilities.OnAbilityGranted += granted.Add;

		rig.ServerPlayer.Abilities.GrantAbilityPermanently(
			rig.ServerAssets.Strike, 1, LevelComparison.None, rig.ServerPlayer);
		rig.Idle(30);

		granted.Should().BeEquivalentTo([Find(player, rig.Assets.Strike), Find(player, rig.Assets.Riposte)]);

		static void GrantRiposteAfterStrike(Player player, Assets assets)
		{
			player.Abilities.OnAbilityGranted += x =>
			{
				if (x == Find(player, assets.Strike))
				{
					player.Abilities.GrantAbilityPermanently(assets.Riposte, 1, LevelComparison.None, player);
				}
			};
		}
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void An_ability_a_handler_grants_again_as_the_owner_takes_in_another_stands_as_the_server_s()
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		rig.ServerPlayer.Abilities.GrantAbilityPermanently(
			rig.ServerAssets.Gift, 3, LevelComparison.None, rig.ServerPlayer);
		rig.Idle(30);
		AbilityHandle? again = null;
		int moved = 0;
		int wrong = 0;
		player.Abilities.OnAbilityGranted += x =>
		{
			if (again is null && x == Find(player, rig.Assets.Strike))
			{
				player.Abilities.ClearAbility(Find(player, rig.Assets.Gift)!);
				again = player.Abilities.GrantAbilityPermanently(rig.Assets.Gift, 1, LevelComparison.None, player);
			}
		};
		player.Mover.Moving = () =>
		{
			if (again is not null)
			{
				moved++;
				wrong += Find(player, rig.Assets.Gift)?.Level == 3 ? 0 : 1;
			}
		};

		rig.ServerPlayer.Abilities.GrantAbilityPermanently(
			rig.ServerAssets.Strike, 1, LevelComparison.None, rig.ServerPlayer);
		rig.Idle(30);

		moved.Should().BePositive();
		wrong.Should().Be(0, "no tick runs with it at another level than the server's");
		Find(player, rig.Assets.Gift).Should().Be(again);
	}

	[Theory]
	[Trait("Networking", "Prediction")]
	[InlineData(false)]
	[InlineData(true)]
	public void An_ability_a_handler_changes_as_the_owner_takes_in_another_s_level_stands_as_the_server_s(bool clears)
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		Grant(rig.ServerPlayer, rig.ServerAssets.Gift, 3);
		Grant(rig.ServerPlayer, rig.ServerAssets.Strike, 1);
		rig.Idle(30);
		bool changed = false;
		int moved = 0;
		int wrong = 0;
		player.Abilities.OnAbilityChanged += x =>
		{
			if (!changed && x == Find(player, rig.Assets.Strike))
			{
				changed = true;

				if (clears)
				{
					player.Abilities.ClearAbility(Find(player, rig.Assets.Gift)!);
				}
				else
				{
					Grant(player, rig.Assets.Gift, 1);
				}
			}
		};
		player.Mover.Moving = () =>
		{
			if (changed)
			{
				moved++;
				wrong += Find(player, rig.Assets.Gift)?.Level == 3 ? 0 : 1;
			}
		};

		Grant(rig.ServerPlayer, rig.ServerAssets.Strike, 2);
		rig.Idle(30);

		moved.Should().BePositive();
		wrong.Should().Be(0, "no tick runs with it at another level than the server's");

		static void Grant(Player player, AbilityData ability, int level)
		{
			player.Abilities.GrantAbilityPermanently(
				ability, level, LevelComparison.Lower | LevelComparison.Higher, player);
		}
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void A_handler_that_never_leaves_an_ability_as_the_server_has_it_stops_no_correction()
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		int changes = 0;
		player.Abilities.OnAbilityChanged += x =>
		{
			changes++;

			if (x.Level != 1)
			{
				player.Abilities.GrantAbilityPermanently(rig.Assets.Strike, 1, LevelComparison.Lower, player);
			}
		};

		rig.ServerPlayer.Abilities.GrantAbilityPermanently(
			rig.ServerAssets.Strike, 1, LevelComparison.None, rig.ServerPlayer);
		rig.Idle(15);
		rig.ServerPlayer.Abilities.GrantAbilityPermanently(
			rig.ServerAssets.Strike, 3, LevelComparison.Higher, rig.ServerPlayer);
		rig.Idle(15);

		changes.Should().BePositive();
		rig.ServerPlayer.Abilities.RevokeAbility(
			Find(rig.ServerPlayer, rig.ServerAssets.Strike)!, AbilityDeactivationPolicy.CancelImmediately);
		rig.Idle(15);
		Find(player, rig.Assets.Strike).Should().BeNull("the owner goes on taking in what the server says");
	}

	[Theory]
	[Trait("Networking", "Prediction")]
	[InlineData(false)]
	[InlineData(true)]
	public void A_run_the_server_starts_begins_at_the_level_it_began_at_there(bool grantsInTheSameTick)
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();

		if (!grantsInTheSameTick)
		{
			Grant(1);
			rig.Idle(30);
		}

		var levels = new List<int>();
		player.Abilities.OnAbilityActivated += x => levels.Add(x.Level);

		Grant(1);
		Run(rig, rig.ServerAssets.Gift, rig.ServerPlayer);
		Grant(3);
		rig.Idle(15);

		levels.Should().NotBeEmpty().And.OnlyContain(x => x == 1);
		Find(player, rig.Assets.Gift)!.Level.Should().Be(3);

		void Grant(int level)
		{
			rig.ServerPlayer.Abilities.GrantAbilityPermanently(
				rig.ServerAssets.Gift, level, LevelComparison.Higher, rig.ServerPlayer);
		}
	}

	[Theory]
	[Trait("Networking", "Prediction")]
	[InlineData(false, false)]
	[InlineData(true, false)]
	[InlineData(true, true)]
	public void The_owner_s_tick_revokes_a_permanent_grant_only_the_server_made(bool alsoFromAnEffect, bool isInhibited)
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		GrantOnBoth(rig, player, x => x.Echo);
		ActiveEffectHandle? gift = null;
		var revoked = new List<bool>();
		var revokedThere = new List<bool>();
		Tag marked = rig.ServerAssets.Tag("state.marked");
		rig.Assets.OnEcho = x => revoked.Add(Revoke(x, rig.Assets.Strike));
		rig.ServerAssets.OnEcho = x => revokedThere.Add(Revoke(x, rig.ServerAssets.Strike));

		if (alsoFromAnEffect)
		{
			gift = rig.ServerPlayer.EffectsManager.ApplyEffect(new Effect(
				GiftOf(
					rig.ServerAssets.Strike,
					1,
					EffectVisibility.ServerOnly,
					DurationType.Infinite,
					isInhibited ? new TagRequirements(new TagContainer(rig.ServerAssets.Tags, [marked])) : null),
				new EffectOwnership(rig.ServerPlayer, rig.ServerPlayer)));
		}

		rig.ServerPlayer.Abilities.GrantAbilityPermanently(
			rig.ServerAssets.Strike, 1, LevelComparison.None, rig.ServerPlayer);
		rig.Idle(15);
		Find(player, rig.Assets.Strike)!.IsInhibited.Should().BeFalse();
		long corrections = rig.Mirror.Corrections;
		rig.Press("right");

		revoked.Should().Equal(true);
		(Find(player, rig.Assets.Strike)?.IsInhibited).Should().Be(alsoFromAnEffect ? isInhibited : null);

		rig.Idle(20);
		revokedThere.Should().Equal(true);
		(Find(player, rig.Assets.Strike)?.IsInhibited).Should().Be(alsoFromAnEffect ? isInhibited : null);
		rig.Mirror.Corrections.Should().Be(corrections);

		if (gift is not null)
		{
			rig.ServerPlayer.EffectsManager.RemoveEffect(gift);
			rig.Idle(15);
			Find(player, rig.Assets.Strike).Should().BeNull();
		}

		static bool Revoke(Player player, AbilityData ability)
		{
			return Find(player, ability) is AbilityHandle handle
				&& player.Abilities.RevokeAbility(handle, AbilityDeactivationPolicy.CancelImmediately);
		}
	}

	[Theory]
	[Trait("Networking", "Prediction")]
	[InlineData("Poise")]
	[InlineData("Trinket")]
	[InlineData("Lunge")]
	public void A_run_an_unpredicted_ability_starts_as_it_grants_its_ability_starts_here_too(string name)
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		AbilityData child = name switch
		{
			"Poise" => rig.ServerAssets.Poise,
			"Trinket" => rig.ServerAssets.Trinket,
			_ => rig.ServerAssets.Lunge,
		};
		var parent = new AbilityData(
			"Order",
			behaviorFactory: () => new EchoBehavior(rig.ServerAssets),
			inputBinding: AbilityInputBinding.ForAction("right"),
			serverOnly: true);
		rig.ServerPlayer.Abilities.GrantAbilityPermanently(parent, 1, LevelComparison.None, rig.ServerPlayer);
		rig.ServerAssets.OnEcho = x =>
		{
			x.EffectsManager.ApplyEffect(new Effect(
				GiftOf(child, 1, EffectVisibility.ServerOnly, DurationType.Infinite), new EffectOwnership(x, x)));
			Run(rig, child, x);
		};
		rig.Idle(10);
		var started = new List<AbilityHandle>();
		player.Abilities.OnAbilityActivated += started.Add;
		var ended = new List<long>();
		var endedThere = new List<long>();
		player.Abilities.OnAbilityEnded += _ => ended.Add(rig.Client.Clock.Tick);
		long corrections = rig.Mirror.Corrections;

		rig.Press("right");
		rig.ServerPlayer.Abilities.OnAbilityEnded += x =>
		{
			if (x.Ability != Find(rig.ServerPlayer, parent))
			{
				endedThere.Add(rig.Server.Clock.Tick);
			}
		};
		rig.Idle(60);

		started.Should().ContainSingle();
		endedThere.Should().ContainSingle();
		ended.Should().Equal(endedThere, "it runs as many ticks");
		rig.Mirror.Corrections.Should().Be(corrections + 1, "one brings both the ability and its run");
	}

	[Theory]
	[Trait("Networking", "Prediction")]
	[InlineData("region")]
	[InlineData("ability")]
	[InlineData("between ticks")]
	public void A_roll_only_the_server_makes_leaves_the_player_its_own(string where)
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		rig.Server.Replication!.SendInterval = 1;
		var rolls = new List<double>();
		var rollsThere = new List<double>();
		int alone = 0;

		if (where == "ability")
		{
			rig.ServerPlayer.Abilities.GrantAbilityPermanently(
				new AbilityData(
					"Order",
					behaviorFactory: () => new EchoBehavior(rig.ServerAssets),
					inputBinding: AbilityInputBinding.ForAction("right"),
					serverOnly: true),
				1,
				LevelComparison.None,
				rig.ServerPlayer);
			rig.ServerAssets.OnEcho = RollAlone;
		}

		GrantScheme(player, rig.Assets, "start", _ => { });
		GrantScheme(rig.ServerPlayer, rig.ServerAssets, "start", x =>
		{
			if (where == "region")
			{
				RollAlone(x);
			}
		});
		GrantRoll(player, rolls);
		GrantRoll(rig.ServerPlayer, rollsThere);
		rig.Idle(10);
		long corrections = rig.Mirror.Corrections;

		rig.Press("right");

		if (where == "between ticks")
		{
			ulong before = EntitySimulation.Checksum(rig.ServerPlayer);
			RollAlone(rig.ServerPlayer);
			EntitySimulation.Checksum(rig.ServerPlayer).Should().NotBe(before, "a replay has to make the roll too");
		}

		rig.Idle(30);

		alone.Should().Be(1);
		rollsThere.Should().ContainSingle();
		rolls.Should().Equal(rollsThere);
		rig.Mirror.Corrections.Should().Be(corrections);

		void RollAlone(Player player)
		{
			player.Random!.NextDouble();
			alone++;
		}

		// Bound to right after the rest, it rolls in the same tick on both.
		static void GrantRoll(Player player, List<double> rolls)
		{
			player.Abilities.GrantAbilityPermanently(
				new AbilityData(
					"Roll",
					behaviorFactory: () => new RollBehavior(rolls),
					inputBinding: AbilityInputBinding.ForAction("right")),
				1,
				LevelComparison.None,
				player);
		}
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void An_ability_goes_with_the_end_of_its_run()
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		ActiveEffectHandle? gift = null;
		rig.ServerPlayer.Abilities.OnAbilityEnded += _ =>
			rig.ServerPlayer.EffectsManager.RemoveEffect(gift!);

		gift = rig.ServerPlayer.EffectsManager.ApplyEffect(new Effect(
			GiftOf(rig.ServerAssets.Poise, 1, EffectVisibility.ServerOnly, DurationType.Infinite),
			new EffectOwnership(rig.ServerPlayer, rig.ServerPlayer)));
		Run(rig, rig.ServerAssets.Poise, rig.ServerPlayer);
		rig.Idle(15);
		Find(player, rig.Assets.Poise)!.IsActive.Should().BeTrue();
		rig.Idle(60);

		Find(rig.ServerPlayer, rig.ServerAssets.Poise).Should().BeNull();
		Find(player, rig.Assets.Poise).Should().BeNull();
	}

	[Theory]
	[Trait("Networking", "Prediction")]
	[InlineData(false, "effect")]
	[InlineData(true, "effect")]
	[InlineData(false, "graph")]
	[InlineData(true, "graph")]
	[InlineData(false, "region")]
	[InlineData(true, "region")]
	public void An_ability_stays_for_what_only_the_server_has(bool isInhibited, string from)
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		var gifts = new Dictionary<Player, ActiveEffectHandle>();
		EchoOnBoth(rig, player, x => Give(x, rig.Assets), x => Give(x, rig.ServerAssets));
		int abilities = rig.ServerPlayer.Abilities.GrantedAbilities.Count;

		if (from != "effect")
		{
			GrantLend(player, rig.Assets.Strike);
			GrantLend(rig.ServerPlayer, rig.ServerAssets.Strike).TryActivate(out _).Should().BeTrue();
			abilities++;
		}
		else
		{
			rig.ServerPlayer.EffectsManager.ApplyEffect(new Effect(
				GiftOf(rig.ServerAssets.Strike, 1, EffectVisibility.ServerOnly, DurationType.Infinite),
				new EffectOwnership(rig.ServerPlayer, rig.ServerPlayer)));
		}

		rig.ServerPlayer.Abilities.GrantAbilityPermanently(
			rig.ServerAssets.Strike, 1, LevelComparison.None, rig.ServerPlayer);
		rig.Idle(15);
		rig.ServerPlayer.Abilities.GrantedAbilities
			.Should().HaveCount(abilities, "all of the grants are of one ability");
		long corrections = rig.Mirror.Corrections;
		var here = new List<bool?>();
		var there = new List<bool?>();
		rig.Assets.OnEcho = x => here.Add(Take(x, rig.Assets.Strike));
		rig.ServerAssets.OnEcho = x => there.Add(Take(x, rig.ServerAssets.Strike));

		rig.Press("right");
		rig.Idle(24);

		there.Should().Equal(false);
		here.Should().Equal(there);
		rig.Mirror.Corrections.Should().Be(corrections);

		void Give(Player player, Assets assets)
		{
			TagRequirements? needs = isInhibited
				? new TagRequirements(new TagContainer(assets.Tags, [assets.Tag("state.marked")]))
				: null;
			gifts[player] = player.EffectsManager.ApplyEffect(new Effect(
				GiftOf(assets.Strike, 1, EffectVisibility.Public, DurationType.Infinite, needs),
				new EffectOwnership(player, player)))!;
		}

		// Grants another, in what only the server runs, for as long as it runs.
		AbilityHandle GrantLend(Player player, AbilityData ability)
		{
			var lend = new AbilityData(
				"Lend",
				behaviorFactory: () => new GraphAbilityBehavior(
					Assets.Lending(ability, from == "region" ? NodeRegion.ServerOnly : NodeRegion.None)),
				serverOnly: from == "graph");
			return player.Abilities.GrantAbilityPermanently(lend, 1, LevelComparison.None, player);
		}

		// An inhibited gift stays, and the other goes.
		bool? Take(Player player, AbilityData ability)
		{
			player.Abilities.RevokeAbility(Find(player, ability)!, AbilityDeactivationPolicy.CancelImmediately);

			if (!isInhibited)
			{
				player.EffectsManager.RemoveEffect(gifts[player]);
			}

			return Find(player, ability)?.IsInhibited;
		}
	}

	[Theory]
	[Trait("Networking", "Prediction")]
	[InlineData("start", "effect")]
	[InlineData("start", "run")]
	[InlineData("start", "cue")]
	[InlineData("update", "effect")]
	[InlineData("update", "run")]
	[InlineData("update", "cue")]
	[InlineData("action", "effect")]
	[InlineData("action", "run")]
	[InlineData("action", "cue")]
	[InlineData("disabling", "effect")]
	[InlineData("disabling", "run")]
	[InlineData("disabling", "cue")]
	[InlineData("end", "effect")]
	[InlineData("end", "run")]
	[InlineData("end", "cue")]
	public void What_a_server_only_region_of_a_predicted_graph_does_reaches_the_owner(string when, string what)
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		GrantOnBoth(rig, player, x => x.Poise);
		GrantScheme(player, rig.Assets, when, _ => throw new InvalidOperationException("Only the server runs it."));
		GrantScheme(rig.ServerPlayer, rig.ServerAssets, when, x =>
		{
			switch (what)
			{
				case "effect":
					x.EffectsManager.ApplyEffect(new Effect(rig.ServerAssets.Slow, new EffectOwnership(x, x)));
					break;

				case "run":
					Find(x, rig.ServerAssets.Poise)!.TryActivate(out _).Should().BeTrue();
					break;

				default:
					x.CuesManager.ExecuteCue(rig.ServerAssets.Tag("cue.dash"), x, null);
					break;
			}
		});
		rig.Idle(10);
		var started = new List<AbilityHandle>();
		player.Abilities.OnAbilityActivated += x =>
		{
			if (x == Find(player, rig.Assets.Poise))
			{
				started.Add(x);
			}
		};
		int slowed = 0;
		player.EffectsManager.OnEffectApplied += _ => slowed++;
		long corrections = rig.Mirror.Corrections;

		rig.Press("right");
		rig.Idle(60);

		started.Should().HaveCount(what == "run" ? 1 : 0);
		rig.ClientCueLog.Executed.Should().HaveCount(what == "cue" ? 1 : 0);
		slowed.Should().Be(what == "effect" ? 1 : 0);
		rig.Mirror.Corrections.Should().Be(corrections + (what == "cue" ? 0 : 1));
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void A_single_activation_leaves_what_else_grants_its_ability()
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		EchoOnBoth(
			rig,
			player,
			_ => { },
			x => x.EffectsManager.ApplyEffect(new Effect(
				GiftOf(rig.ServerAssets.Strike, 1, EffectVisibility.Public, DurationType.Infinite),
				new EffectOwnership(x, x))));
		Find(player, rig.Assets.Strike).Should().NotBeNull();
		long corrections = rig.Mirror.Corrections;
		rig.Assets.OnEcho = x => Once(x, rig.Assets.Strike);
		rig.ServerAssets.OnEcho = x => Once(x, rig.ServerAssets.Strike);

		rig.Press("right");

		Find(player, rig.Assets.Strike).Should().NotBeNull();
		rig.Idle(24);
		rig.Mirror.Corrections.Should().Be(corrections);

		static void Once(Player player, AbilityData ability)
		{
			player.Abilities.TryGrantAbilityAndActivateOnce(
				ability, 1, LevelComparison.None, out _, out AbilityHandle? handle, sourceEntity: player)
				.Should().BeTrue();
			handle!.Cancel();
		}
	}

	[Theory]
	[Trait("Networking", "Prediction")]
	[InlineData(false)]
	[InlineData(true)]
	public void An_ability_stays_for_what_only_the_server_starts_at_the_setup(bool serverOnly)
	{
		var gifts = new Dictionary<Player, ActiveEffectHandle>();
		var rig = new Rig(NetworkConditions.Good)
		{
			AtSetup = (player, assets) =>
			{
				var lend = new AbilityData(
					"Lend",
					behaviorFactory: () => new GraphAbilityBehavior(
						Assets.Lending(assets.Strike, serverOnly ? NodeRegion.None : NodeRegion.ServerOnly)),
					serverOnly: serverOnly);
				player.Abilities.GrantAbilityPermanently(lend, 1, LevelComparison.None, player).TryActivate(out _);
				gifts[player] = player.EffectsManager.ApplyEffect(new Effect(
					GiftOf(assets.Strike, 1, EffectVisibility.Public, DurationType.Infinite),
					new EffectOwnership(player, player)))!;
			},
		};
		Player player = rig.JoinWithPlayer();
		GrantOnBoth(rig, player, x => x.Echo);
		rig.Idle(15);
		AbilityHandle strike = Find(player, rig.Assets.Strike)!;
		long corrections = rig.Mirror.Corrections;
		rig.Assets.OnEcho = x => x.EffectsManager.RemoveEffect(gifts[x]);
		rig.ServerAssets.OnEcho = rig.Assets.OnEcho;

		rig.Press("right");
		rig.Idle(24);

		Find(rig.ServerPlayer, rig.ServerAssets.Strike).Should().NotBeNull();
		strike.IsValid.Should().BeTrue();
		rig.Mirror.Corrections.Should().Be(corrections);
	}

	[Theory]
	[Trait("Networking", "Prediction")]
	[InlineData(false, "effect")]
	[InlineData(false, "run")]
	[InlineData(false, "cue")]
	[InlineData(true, "effect")]
	[InlineData(true, "run")]
	[InlineData(true, "cue")]
	public void What_only_the_server_does_at_the_setup_reaches_the_owner(bool serverOnly, string what)
	{
		var acted = new List<Player>();
		var started = new List<Player>();
		var slowed = new List<Player>();
		var rig = new Rig(NetworkConditions.Good)
		{
			AtSetup = (player, assets) =>
			{
				Grant(player, assets.Poise);
				Graph graph = assets.Scheming("start", x => Act(x, assets));
				Grant(player, new AbilityData(
					"Scheme", behaviorFactory: () => new GraphAbilityBehavior(graph), serverOnly: serverOnly));
				player.Abilities.OnAbilityActivated += x =>
				{
					if (x == Find(player, assets.Poise))
					{
						started.Add(player);
					}
				};
				player.EffectsManager.OnEffectApplied += _ => slowed.Add(player);
				player.Abilities.GrantedAbilities.Last().TryActivate(out _);
			},
		};

		Player player = rig.JoinWithPlayer();
		rig.Idle(24);

		acted.Should().Equal(rig.ServerPlayer);
		started.Count(x => x == player).Should().Be(what == "run" ? 1 : 0);
		rig.ClientCueLog.Executed.Should().HaveCount(what == "cue" ? 1 : 0);
		slowed.Count(x => x == player).Should().Be(what == "effect" ? 1 : 0);
		long corrections = rig.Mirror.Corrections;
		rig.Idle(12);
		rig.Mirror.Corrections.Should().Be(corrections);

		static void Grant(Player player, AbilityData ability)
		{
			player.Abilities.GrantAbilityPermanently(ability, 1, LevelComparison.None, player);
		}

		void Act(Player player, Assets assets)
		{
			acted.Add(player);

			switch (what)
			{
				case "effect":
					player.EffectsManager.ApplyEffect(new Effect(assets.Slow, new EffectOwnership(player, player)));
					break;

				case "run":
					Find(player, assets.Poise)!.TryActivate(out _).Should().BeTrue();
					break;

				default:
					player.CuesManager.ExecuteCue(assets.Tag("cue.dash"), player, null);
					break;
			}
		}
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void A_run_the_server_starts_late_takes_the_place_of_one_only_the_owner_started()
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		GrantOnBoth(rig, player, x => x.Trinket);
		GrantOnBoth(rig, player, x => x.Echo);
		GrantScheme(player, rig.Assets, "update", _ => { });
		GrantScheme(
			rig.ServerPlayer,
			rig.ServerAssets,
			"update",
			x => Find(x, rig.ServerAssets.Trinket)!.TryActivate(out _).Should().BeTrue());
		rig.Assets.OnEcho = x => Find(x, rig.Assets.Trinket)!.TryActivate(out _).Should().BeTrue();
		rig.Idle(10);
		var ended = new List<long>();
		var endedThere = new List<long>();
		long corrections = rig.Mirror.Corrections;

		rig.Press("right");
		rig.Idle(12);
		player.Abilities.OnAbilityEnded += _ => ended.Add(rig.Client.Clock.Tick);
		rig.ServerPlayer.Abilities.OnAbilityEnded += _ => endedThere.Add(rig.Server.Clock.Tick);
		rig.Idle(60);

		endedThere.Should().HaveCount(2);
		ended.Should().Equal(endedThere, "the run here is the server's");
		rig.Mirror.Corrections.Should().Be(corrections + 1);
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void A_run_the_server_starts_late_starts_though_a_handler_throws_as_the_wrong_one_ends()
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		GrantOnBoth(rig, player, x => x.Trinket);
		GrantOnBoth(rig, player, x => x.Echo);
		GrantScheme(player, rig.Assets, "update", _ => { });
		GrantScheme(
			rig.ServerPlayer,
			rig.ServerAssets,
			"update",
			x => Find(x, rig.ServerAssets.Trinket)!.TryActivate(out _).Should().BeTrue());
		rig.Assets.OnEcho = x => Find(x, rig.Assets.Trinket)!.TryActivate(out _).Should().BeTrue();
		rig.Idle(10);
		int throws = 0;
		player.Abilities.OnAbilityEnded += x =>
		{
			if (x.Ability == Find(player, rig.Assets.Trinket) && throws++ == 0)
			{
				throw new InvalidOperationException("the handler fails");
			}
		};
		long corrections = rig.Mirror.Corrections;

		rig.Invoking(x =>
		{
			x.Press("right");
			x.Idle(24);
		}).Should().Throw<InvalidOperationException>().WithMessage("the handler fails");

		Find(player, rig.Assets.Trinket)!.IsActive.Should().BeTrue();
		rig.Idle(12);
		rig.Mirror.Corrections.Should().Be(corrections + 1, "nothing was left to put right");
	}

	[Theory]
	[Trait("Networking", "Prediction")]
	[InlineData(false)]
	[InlineData(true)]
	public void A_run_the_server_starts_late_replaces_a_single_activation_only_the_owner_made(bool once)
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		GrantOnBoth(rig, player, x => x.Echo);
		GrantScheme(player, rig.Assets, "update", _ => { });
		GrantScheme(rig.ServerPlayer, rig.ServerAssets, "update", x =>
		{
			if (once)
			{
				Once(x, rig.ServerAssets);
				return;
			}

			x.Abilities.GrantAbilityPermanently(rig.ServerAssets.Trinket, 1, LevelComparison.None, x);
			Run(rig, rig.ServerAssets.Trinket, x);
		});
		rig.Assets.OnEcho = x => Once(x, rig.Assets);
		rig.Idle(10);
		var ended = new List<long>();
		var endedThere = new List<long>();
		long corrections = rig.Mirror.Corrections;

		rig.Press("right");
		rig.Idle(20);

		AbilityHandle trinket = Find(player, rig.Assets.Trinket)!;
		AbilityHandle trinketThere = Find(rig.ServerPlayer, rig.ServerAssets.Trinket)!;
		trinket.IsActive.Should().BeTrue();
		trinketThere.IsActive.Should().BeTrue();
		player.Abilities.OnAbilityEnded += x => Note(x, trinket, ended, rig.Client.Clock.Tick);
		rig.ServerPlayer.Abilities.OnAbilityEnded += x => Note(x, trinketThere, endedThere, rig.Server.Clock.Tick);
		rig.Idle(60);

		endedThere.Should().ContainSingle();
		ended.Should().Equal(endedThere, "the run here is the server's");
		trinket.IsValid.Should().Be(!once);
		rig.Mirror.Corrections.Should().Be(corrections + 1);

		static void Note(AbilityEndedData data, AbilityHandle handle, List<long> ended, long tick)
		{
			if (data.Ability == handle)
			{
				ended.Add(tick);
			}
		}

		static void Once(Player player, Assets assets)
		{
			player.Abilities.TryGrantAbilityAndActivateOnce(
				assets.Trinket, 1, LevelComparison.None, out _, out _, sourceEntity: player).Should().BeTrue();
		}
	}

	[Theory]
	[Trait("Networking", "Prediction")]
	[InlineData(EffectVisibility.Public)]
	[InlineData(EffectVisibility.ServerOnly)]
	public void What_the_server_grants_an_ability_by_is_there_as_it_s_announced(EffectVisibility visibility)
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		rig.Idle(10);
		bool? stays = null;
		int removed = 0;
		player.Abilities.OnAbilityGranted += x =>
		{
			if (stays is null)
			{
				player.Abilities.RevokeAbility(x).Should().BeTrue();
				stays = x.IsValid;
			}
		};
		player.Abilities.OnAbilityRemoved += _ => removed++;

		Player there = rig.ServerPlayer;
		there.Abilities.GrantAbilityPermanently(rig.ServerAssets.Trinket, 1, LevelComparison.None, there);
		there.EffectsManager.ApplyEffect(new Effect(
			GiftOf(rig.ServerAssets.Trinket, 1, visibility, DurationType.Infinite),
			new EffectOwnership(there, there)));
		rig.Idle(24);

		stays.Should().BeTrue("the effect grants it too");
		removed.Should().Be(0);
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void An_ability_stays_for_what_a_server_only_region_grants_before_the_session()
	{
		var gifts = new Dictionary<Player, ActiveEffectHandle>();
		var rig = new Rig(NetworkConditions.Good);
		rig.Assets.SetUp = x => Begin(x, rig.Assets);
		rig.ServerAssets.SetUp = x => Begin(x, rig.ServerAssets);
		Player player = rig.JoinWithPlayer();
		GrantOnBoth(rig, player, x => x.Echo);
		rig.Idle(15);
		AbilityHandle strike = Find(player, rig.Assets.Strike)!;
		long corrections = rig.Mirror.Corrections;
		rig.Assets.OnEcho = x => x.EffectsManager.RemoveEffect(gifts[x]);
		rig.ServerAssets.OnEcho = rig.Assets.OnEcho;

		rig.Press("right");
		rig.Idle(24);

		Find(rig.ServerPlayer, rig.ServerAssets.Strike).Should().NotBeNull();
		strike.IsValid.Should().BeTrue();
		rig.Mirror.Corrections.Should().Be(corrections);

		void Begin(Player player, Assets assets)
		{
			var lend = new AbilityData(
				"Lend",
				behaviorFactory: () => new GraphAbilityBehavior(Assets.Lending(assets.Strike, NodeRegion.ServerOnly)));
			player.Abilities.GrantAbilityPermanently(lend, 1, LevelComparison.None, player).TryActivate(out _);
			gifts[player] = player.EffectsManager.ApplyEffect(new Effect(
				GiftOf(assets.Strike, 1, EffectVisibility.Public, DurationType.Infinite),
				new EffectOwnership(player, player)))!;
		}
	}

	[Theory]
	[Trait("Networking", "Prediction")]
	[InlineData(false)]
	[InlineData(true)]
	public void An_ability_goes_with_the_server_s_last_grant_of_it(bool inOwnTick)
	{
		var rig = new Rig(NetworkConditions.Good);
		rig.Assets.SetUp = x => Lend(x, rig.Assets);
		rig.ServerAssets.SetUp = x => Lend(x, rig.ServerAssets);
		Player player = rig.JoinWithPlayer();
		GrantOnBoth(rig, player, x => x.Echo);
		rig.Idle(24);
		rig.Press("spark");
		rig.Idle(24);
		AbilityHandle strike = Find(player, rig.Assets.Strike)!;
		long corrections = rig.Mirror.Corrections;

		if (inOwnTick)
		{
			rig.Assets.OnEcho = x => x.Abilities.RevokeAbility(Find(x, rig.Assets.Strike)!);
			rig.ServerAssets.OnEcho = x => x.Abilities.RevokeAbility(Find(x, rig.ServerAssets.Strike)!);
			rig.Press("right");
		}
		else
		{
			rig.ServerPlayer.Abilities.RevokeAbility(Find(rig.ServerPlayer, rig.ServerAssets.Strike)!);
		}

		rig.Idle(24);

		Find(rig.ServerPlayer, rig.ServerAssets.Strike).Should().BeNull();
		strike.IsValid.Should().BeFalse();
		Find(player, rig.Assets.Strike).Should().BeNull();
		rig.Mirror.Corrections.Should().Be(corrections + 1);

		// The region ends the grant of Strike on the server alone, while the run goes on for the one of Poise.
		static void Lend(Player player, Assets assets)
		{
			Graph graph = Assets.Lending(assets.Poise);
			var lend = new GrantAbilityNode();
			var end = new SchemeNode("update", _ => { }) { Region = NodeRegion.ServerOnly };
			graph.AddNode(lend);
			graph.AddNode(end);
			graph.VariableDefinitions.DefineObjectVariable("strike", assets.Strike);
			lend.BindInput(GrantAbilityNode.AbilityDataInput, "strike");
			lend.BindInput(GrantAbilityNode.SourceInput, "owner");
			graph.AddConnection(new Connection(
				graph.EntryNode.OutputPorts[EntryNode.OutputPort],
				lend.InputPorts[StateNode<GrantAbilityNodeContext>.InputPort]));
			graph.AddConnection(new Connection(
				graph.EntryNode.OutputPorts[EntryNode.OutputPort],
				end.InputPorts[StateNode<StateNodeContext>.InputPort]));
			graph.AddConnection(new Connection(
				end.OutputPorts[StateNode<StateNodeContext>.OnDeactivatePort],
				lend.InputPorts[StateNode<GrantAbilityNodeContext>.AbortPort]));
			player.Abilities.GrantAbilityPermanently(
				new AbilityData(
					"Lend",
					behaviorFactory: () => new GraphAbilityBehavior(graph),
					inputBinding: AbilityInputBinding.ForAction("spark")),
				1,
				LevelComparison.None,
				player);
			player.Abilities.GrantAbilityPermanently(assets.Strike, 1, LevelComparison.None, player);
		}
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void A_run_starts_though_a_handler_throws_as_its_ability_is_granted()
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		GrantScheme(player, rig.Assets, "start", _ => { });
		GrantScheme(rig.ServerPlayer, rig.ServerAssets, "start", x =>
		{
			x.Abilities.GrantAbilityPermanently(rig.ServerAssets.Trinket, 1, LevelComparison.None, x);
			Run(rig, rig.ServerAssets.Trinket, x);
		});
		rig.Idle(10);
		player.Abilities.OnAbilityGranted += _ => throw new InvalidOperationException("the handler fails");
		long corrections = rig.Mirror.Corrections;

		rig.Invoking(x =>
		{
			x.Press("right");
			x.Idle(24);
		}).Should().Throw<InvalidOperationException>().WithMessage("the handler fails");

		Find(player, rig.Assets.Trinket)!.IsActive.Should().BeTrue();
		rig.Idle(12);
		rig.Mirror.Corrections.Should().Be(corrections + 1, "nothing was left to put right");
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void A_permanent_grant_from_the_server_is_permanent_as_it_s_announced()
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		rig.Idle(10);
		bool? revoked = null;
		player.Abilities.OnAbilityGranted += x => revoked ??= player.Abilities.RevokeAbility(x);

		rig.ServerPlayer.Abilities.GrantAbilityPermanently(
			rig.ServerAssets.Trinket, 1, LevelComparison.None, rig.ServerPlayer);
		rig.Idle(24);

		revoked.Should().BeTrue();
		Find(player, rig.Assets.Trinket).Should().NotBeNull("the server still grants it");
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void An_ability_a_run_taken_in_grants_goes_with_the_run()
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		GrantOnBoth(rig, player, x => x.Echo);
		GrantOnBoth(rig, player, x => x.Mentor);
		Find(rig.ServerPlayer, rig.ServerAssets.Mentor)!.TryActivate(out _).Should().BeTrue();
		rig.Idle(15);
		Find(player, rig.Assets.Strike).Should().NotBeNull();
		long corrections = rig.Mirror.Corrections;
		rig.Assets.OnEcho = x => Find(x, rig.Assets.Mentor)!.Cancel();
		rig.ServerAssets.OnEcho = x => Find(x, rig.ServerAssets.Mentor)!.Cancel();

		rig.Press("right");

		Find(player, rig.Assets.Strike).Should().BeNull();
		rig.Idle(24);
		Find(rig.ServerPlayer, rig.ServerAssets.Strike).Should().BeNull();
		rig.Mirror.Corrections.Should().Be(corrections);
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void A_permanent_grant_the_server_never_made_does_not_keep_an_ability()
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		ActiveEffectHandle? gift = rig.ServerPlayer.EffectsManager.ApplyEffect(new Effect(
			GiftOf(rig.ServerAssets.Strike, 1, EffectVisibility.ServerOnly, DurationType.Infinite),
			new EffectOwnership(rig.ServerPlayer, rig.ServerPlayer)));
		rig.Idle(15);
		EchoOnBoth(
			rig,
			player,
			x => x.Abilities.GrantAbilityPermanently(rig.Assets.Strike, 1, LevelComparison.None, x),
			_ => { });

		var revoked = new List<bool>();
		rig.Assets.OnEcho = x => revoked.Add(x.Abilities.RevokeAbility(Find(x, rig.Assets.Strike)!));
		rig.Press("right");

		revoked.Should().Equal(false);
		rig.ServerPlayer.EffectsManager.RemoveEffect(gift!);
		rig.Idle(15);
		Find(player, rig.Assets.Strike).Should().BeNull();
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void What_starts_after_a_restore_on_the_server_starts_after_the_ticks_before_it()
	{
		var rig = new Rig(NetworkConditions.Perfect);
		Player player = rig.JoinWithPlayer();
		int runs = 0;
		int slows = 0;
		player.Abilities.OnAbilityActivated += _ => runs++;
		player.EffectsManager.OnActiveEffectAdded += _ => slows++;
		EntitySnapshot before = EntitySimulation.CaptureSnapshot(rig.ServerPlayer);
		rig.Idle(10);

		// The restore puts the entity's ticks back, and not the server's.
		EntitySimulation.RestoreSnapshot(rig.ServerPlayer, before);
		rig.ServerPlayer.Abilities.GrantAbilityPermanently(
			rig.ServerAssets.Gift, 1, LevelComparison.None, rig.ServerPlayer);
		Run(rig, rig.ServerAssets.Gift, rig.ServerPlayer);
		rig.ServerPlayer.EffectsManager.ApplyEffect(new Effect(rig.ServerAssets.Slow, new EffectOwnership(null, null)));
		rig.Idle(10);

		(runs, slows).Should().Be((1, 1));
		rig.Mirror.LastCorrectionTicks.Should().BeLessThan(10, "nothing started before the restore");
	}

	[Theory]
	[Trait("Networking", "Prediction")]
	[InlineData(false)]
	[InlineData(true)]
	public void Abilities_from_the_setup_are_told_apart_after_the_server_clears_one(bool serverKnowsIds)
	{
		var rig = new Rig(NetworkConditions.Good);
		Player[] items = [new(rig.Assets, rig.ClientCues), new(rig.Assets, rig.ClientCues)];
		Player[] serverItems = [new(rig.ServerAssets, rig.ServerCues), new(rig.ServerAssets, rig.ServerCues)];

		if (serverKnowsIds)
		{
			serverItems[0].NetworkId = new NetworkEntityId(9000);
			serverItems[1].NetworkId = new NetworkEntityId(9001);
		}

		AbilityHandle[] handles = [];
		rig.Assets.SetUp = x => handles = [.. items.Select(y => Grant(x, rig.Assets, y))];
		rig.ServerAssets.SetUp = x =>
		{
			AbilityHandle[] granted = [.. serverItems.Select(y => Grant(x, rig.ServerAssets, y))];
			x.Abilities.ClearAbility(granted[0]);
		};

		rig.JoinWithPlayer();
		rig.Idle(15);
		long corrections = rig.Mirror.Corrections;
		rig.Idle(10);

		handles[0].IsValid.Should().BeFalse();
		handles[1].IsValid.Should().BeTrue();
		rig.Mirror.Corrections.Should().Be(corrections);

		static AbilityHandle Grant(Player player, Assets assets, Player item)
		{
			return player.Abilities.GrantAbilityPermanently(assets.Strike, 1, LevelComparison.None, item);
		}
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void An_ability_from_one_tick_is_not_taken_for_one_from_another()
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		Player[] items = [new(rig.Assets, rig.ClientCues), new(rig.Assets, rig.ClientCues)];
		var serverItem = new Player(rig.ServerAssets, rig.ServerCues);
		rig.Idle(10);
		player.Mover.Moving = () =>
		{
			if (player.Input!.WasPressed("right"))
			{
				Grant(player, rig.Assets, items[0]);
			}

			if (player.Input.WasPressed("spark"))
			{
				Grant(player, rig.Assets, items[1]);
			}
		};
		rig.ServerPlayer.Mover.Moving = () =>
		{
			if (rig.ServerPlayer.Input!.WasPressed("spark"))
			{
				Grant(rig.ServerPlayer, rig.ServerAssets, serverItem);
			}
		};

		// The packets in between are lost, so the first word of the tick that differed comes with the next one's.
		rig.Press("right");
		rig.Press("spark");
		rig.LosesServerPackets = true;

		for (int i = 0; i < 90 && Find(rig.ServerPlayer, rig.ServerAssets.Strike) is null; i++)
		{
			rig.Idle(1);
		}

		rig.LosesServerPackets = false;
		rig.Idle(20);

		player.Abilities.TryGetAbility(rig.Assets.Strike, out _, items[0], exactSourceMatch: true).Should().BeFalse();
		player.Abilities.TryGetAbility(rig.Assets.Strike, out _, items[1], exactSourceMatch: true).Should().BeTrue();

		static void Grant(Player player, Assets assets, Player item)
		{
			player.Abilities.GrantAbilityPermanently(assets.Strike, 1, LevelComparison.None, item);
		}
	}

	[Theory]
	[Trait("Networking", "Prediction")]
	[InlineData(false)]
	[InlineData(true)]
	public void An_ability_is_the_server_s_when_only_one_clears_another_before_granting_it(bool serverClearsFirst)
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		Player[] items = [new(rig.Assets, rig.ClientCues), new(rig.Assets, rig.ClientCues)];
		Player[] serverItems = [new(rig.ServerAssets, rig.ServerCues), new(rig.ServerAssets, rig.ServerCues)];
		rig.Idle(10);
		player.Mover.Moving = () => Swap(player, rig.Assets, items, !serverClearsFirst);
		rig.ServerPlayer.Mover.Moving = () => Swap(rig.ServerPlayer, rig.ServerAssets, serverItems, serverClearsFirst);

		rig.Press("right");
		AbilityHandle here = Find(player, rig.Assets.Strike)!;
		rig.Idle(30);

		here.IsValid.Should().BeTrue();
		player.Abilities.TryGetAbility(rig.Assets.Strike, out _, items[1], exactSourceMatch: true).Should().BeTrue();

		static void Swap(Player player, Assets assets, Player[] items, bool clearsFirst)
		{
			if (!player.Input!.WasPressed("right"))
			{
				return;
			}

			AbilityHandle first = Grant(player, assets, items[0]);

			if (clearsFirst)
			{
				player.Abilities.ClearAbility(first);
			}

			Grant(player, assets, items[1]);

			if (!clearsFirst)
			{
				player.Abilities.ClearAbility(first);
			}
		}

		static AbilityHandle Grant(Player player, Assets assets, Player item)
		{
			return player.Abilities.GrantAbilityPermanently(assets.Strike, 1, LevelComparison.None, item);
		}
	}

	[Theory]
	[Trait("Networking", "Prediction")]
	[InlineData(false)]
	[InlineData(true)]
	public void An_ability_is_the_server_s_when_only_one_had_another_before(bool serverHadIt)
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		Player[] items = [new(rig.Assets, rig.ClientCues), new(rig.Assets, rig.ClientCues)];
		Player[] serverItems = [new(rig.ServerAssets, rig.ServerCues), new(rig.ServerAssets, rig.ServerCues)];
		rig.Idle(10);
		player.Mover.Moving = () => Grant(player, rig.Assets, items, !serverHadIt);
		rig.ServerPlayer.Mover.Moving = () => Grant(rig.ServerPlayer, rig.ServerAssets, serverItems, serverHadIt);

		rig.Press("right");
		rig.Press("spark");
		rig.Idle(30);

		player.Abilities.TryGetAbility(rig.Assets.Strike, out _, items[1], exactSourceMatch: true).Should().BeTrue();

		static void Grant(Player player, Assets assets, Player[] items, bool hadIt)
		{
			if (player.Input!.WasPressed("right") && hadIt)
			{
				player.Abilities.GrantAbilityPermanently(assets.Strike, 1, LevelComparison.None, items[0]);
			}

			if (player.Input.WasPressed("spark"))
			{
				player.Abilities.GrantAbilityPermanently(assets.Strike, 1, LevelComparison.None, items[0]);
				player.Abilities.GrantAbilityPermanently(assets.Strike, 1, LevelComparison.None, items[1]);
			}
		}
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void An_ability_granted_to_a_reused_player_before_it_joins_is_the_server_s()
	{
		var rig = new Rig(NetworkConditions.Good) { OwnerReusesPlayer = true };
		rig.ServerAssets.SetUp = x => x.Abilities.GrantAbilityPermanently(
			rig.ServerAssets.Strike,
			1,
			LevelComparison.None,
			new Player(new Assets(), rig.ServerCues));
		Player player = rig.JoinWithPlayer();
		rig.Idle(30);
		rig.Server.Replication!.Unregister(rig.ServerPlayer);
		rig.Idle(30);
		var item = new Player(rig.Assets, rig.ClientCues);
		player.Abilities.ClearAllAbilities();
		AbilityHandle here = player.Abilities.GrantAbilityPermanently(
			rig.Assets.Strike,
			1,
			LevelComparison.None,
			item);

		rig.JoinWithPlayer().Should().Be(player);
		rig.Idle(15);

		here.IsValid.Should().BeTrue();
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void An_ability_from_a_tick_before_the_session_is_the_server_s()
	{
		var rig = new Rig(NetworkConditions.Good);
		var item = new Player(rig.Assets, rig.ClientCues);
		var serverItem = new Player(rig.ServerAssets, rig.ServerCues);
		AbilityHandle? here = null;
		rig.Assets.SetUp = x => here = GrantInTick(x, rig.Assets, item);
		rig.ServerAssets.SetUp = x => GrantInTick(x, rig.ServerAssets, serverItem);

		rig.JoinWithPlayer();
		rig.Idle(15);

		here!.IsValid.Should().BeTrue();

		static AbilityHandle GrantInTick(Player player, Assets assets, Player item)
		{
			AbilityHandle? granted = null;
			player.Mover.Moving = () => granted = player.Abilities.GrantAbilityPermanently(
				assets.Strike,
				1,
				LevelComparison.None,
				item);
			EntitySimulation.Tick(player, 100_000, 1.0 / TickRate);
			player.Mover.Moving = null;
			return granted!;
		}
	}

	[Theory]
	[Trait("Networking", "Prediction")]
	[InlineData(false)]
	[InlineData(true)]
	public void An_ability_from_a_setup_with_updates_or_ticks_in_it_is_the_server_s(bool ticks)
	{
		var rig = new Rig(NetworkConditions.Good);
		Player[] items = [new(rig.Assets, rig.ClientCues), new(rig.Assets, rig.ClientCues)];
		Player[] serverItems = [new(rig.ServerAssets, rig.ServerCues), new(rig.ServerAssets, rig.ServerCues)];
		AbilityHandle? here = null;
		rig.Assets.SetUp = x => here = Grant(x, rig.Assets, items).Second;
		rig.ServerAssets.SetUp = x => x.Abilities.ClearAbility(Grant(x, rig.ServerAssets, serverItems).First);

		Player player = rig.JoinWithPlayer();
		rig.Idle(15);

		here!.IsValid.Should().BeTrue();
		player.Abilities.TryGetAbility(rig.Assets.Gift, out _, items[0], exactSourceMatch: true).Should().BeFalse();

		(AbilityHandle First, AbilityHandle Second) Grant(Player player, Assets assets, Player[] items)
		{
			AbilityHandle first = player.Abilities.GrantAbilityPermanently(
				assets.Gift, 1, LevelComparison.None, items[0]);

			if (ticks)
			{
				EntitySimulation.Tick(player, 0, 1.0 / TickRate);
			}
			else
			{
				player.EffectsManager.UpdateEffects(0);
			}

			return (first, player.Abilities.GrantAbilityPermanently(assets.Gift, 1, LevelComparison.None, items[1]));
		}
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void An_ability_granted_next_to_one_a_reused_player_kept_is_the_server_s()
	{
		var rig = new Rig(NetworkConditions.Good) { OwnerReusesPlayer = true };
		Player[] items = [new(rig.Assets, rig.ClientCues), new(rig.Assets, rig.ClientCues)];
		Player[] serverItems = [new(rig.ServerAssets, rig.ServerCues), new(rig.ServerAssets, rig.ServerCues)];
		bool again = false;
		rig.Assets.SetUp = x => Grant(x, rig.Assets, items[0]);
		rig.ServerAssets.SetUp = x =>
		{
			AbilityHandle first = Grant(x, rig.ServerAssets, serverItems[0]);

			if (again)
			{
				Grant(x, rig.ServerAssets, serverItems[1]);
				x.Abilities.ClearAbility(first);
			}
		};
		Player player = rig.JoinWithPlayer();
		rig.Idle(30);
		rig.Server.Replication!.Unregister(rig.ServerPlayer);
		rig.Idle(30);
		again = true;
		AbilityHandle here = Grant(player, rig.Assets, items[1]);

		rig.JoinWithPlayer().Should().Be(player);
		rig.Idle(15);

		here.IsValid.Should().BeTrue();
		player.Abilities.TryGetAbility(rig.Assets.Gift, out _, items[0], exactSourceMatch: true).Should().BeFalse();

		static AbilityHandle Grant(Player player, Assets assets, Player item)
		{
			return player.Abilities.GrantAbilityPermanently(assets.Gift, 1, LevelComparison.None, item);
		}
	}

	[Theory]
	[Trait("Networking", "Prediction")]
	[InlineData(false, false)]
	[InlineData(true, false)]
	[InlineData(true, true)]
	public void A_run_the_server_starts_fares_as_there_when_its_tick_lets_no_other_start(bool inhibits, bool cancels)
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		Tag called = rig.ServerAssets.Tag("state.called");
		var lesson = new EffectData(
			"Lesson",
			new DurationData(DurationType.Infinite),
			effectComponents:
			[
				new GrantAbilityEffectComponent(
				[
					new GrantAbilityConfig(
						inhibits ? rig.ServerAssets.Flinch : rig.ServerAssets.Shy,
						new ScalableInt(1),
						AbilityDeactivationPolicy.CancelImmediately,
						cancels ? AbilityDeactivationPolicy.CancelImmediately : AbilityDeactivationPolicy.RemoveOnEnd,
						false,
						false,
						LevelComparison.None),
				]),
				new TargetTagRequirementsEffectComponent(
					ongoingTagRequirements: new TagRequirements(
						IgnoreTags: inhibits ? new TagContainer(rig.ServerAssets.Tags, [called]) : null)),
			],
			visibility: EffectVisibility.ServerOnly);
		Player trap = rig.AddDummy();
		rig.ServerPlayer.EffectsManager.ApplyEffect(new Effect(lesson, new EffectOwnership(trap, trap)));
		rig.Idle(30);
		IForgeEntity source = rig.Mirror.Entities.Single(x => x != player);
		player.Abilities.TryGetAbility(
			inhibits ? rig.Assets.Flinch : rig.Assets.Shy, out AbilityHandle? here, source, exactSourceMatch: true)
			.Should().BeTrue();

		Run(rig, inhibits ? rig.ServerAssets.Flinch : rig.ServerAssets.Shy, trap);
		Apply(rig, rig.ServerAssets.Shout);
		rig.Idle(15);

		here!.IsActive.Should().Be(!cancels);
		rig.Idle(50);
		here.IsActive.Should().BeFalse();
	}

	[Theory]
	[Trait("Networking", "Prediction")]
	[InlineData(false)]
	[InlineData(true)]
	public void An_ability_has_the_source_the_server_names_later(bool isCorrected)
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		var trap = new Player(rig.ServerAssets, rig.ServerCues);
		rig.ServerPlayer.Abilities.GrantAbilityPermanently(rig.ServerAssets.Gift, 1, LevelComparison.None, trap);
		rig.Idle(30);
		AbilityHandle gift = Find(player, rig.Assets.Gift)!;

		trap.NetworkId = rig.Server.Replication!.AllocateId();
		rig.Server.Replication.Register(trap, 0, PeerId.None);
		rig.Idle(isCorrected ? 6 : 30);

		if (isCorrected)
		{
			Apply(rig, rig.ServerAssets.Slow);
			rig.Idle(30);
		}

		IForgeEntity mirrored = rig.Mirror.Entities.Single(x => x != player);
		player.Abilities.TryGetAbility(rig.Assets.Gift, out AbilityHandle? found, mirrored, exactSourceMatch: true)
			.Should().BeTrue();
		found.Should().Be(gift);
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void An_ability_from_a_source_the_server_can_not_name_stays_apart_from_one_without_a_source()
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		var trap = new Player(rig.ServerAssets, rig.ServerCues);
		rig.ServerPlayer.Abilities.GrantAbilityPermanently(rig.ServerAssets.Gift, 1, LevelComparison.None, trap);
		rig.Idle(30);
		Find(player, rig.Assets.Gift).Should().NotBeNull();
		player.Abilities.TryGetAbility(rig.Assets.Gift, out _, null, exactSourceMatch: true).Should().BeFalse();

		rig.ServerPlayer.Abilities.GrantAbilityPermanently(rig.ServerAssets.Gift, 4, LevelComparison.None, null);
		rig.Idle(30);

		player.Abilities.TryGetAbility(rig.Assets.Gift, out AbilityHandle? gift, null, exactSourceMatch: true)
			.Should().BeTrue();
		gift!.Level.Should().Be(4);
	}

	[Theory]
	[Trait("Networking", "Prediction")]
	[InlineData(ModifierOperation.FlatBonus, -20, 70, 60)]
	[InlineData(ModifierOperation.PercentBonus, -0.5f, 45, 40)]
	[InlineData(ModifierOperation.Override, 30, 30, 30)]
	public void The_owner_has_the_values_a_hidden_effect_makes(
		ModifierOperation operation,
		float magnitude,
		int value,
		int hurt)
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		EntityAttribute health = player.Attributes[Health];
		ActiveEffectHandle hidden = rig.ServerPlayer.EffectsManager.ApplyEffect(
			new Effect(HiddenModifier(Health, operation, magnitude), new EffectOwnership(null, null)))!;
		rig.Idle(30);

		health.CurrentValue.Should().Be(value);
		health.ValidModifier.Should().Be(value - 90);
		rig.Mirror.Corrections.Should().Be(1);

		Apply(rig, rig.ServerAssets.Hurt);
		rig.Idle(30);
		health.CurrentValue.Should().Be(hurt);
		health.BaseValue.Should().Be(80);
		long corrections = rig.Mirror.Corrections;
		rig.Idle(30);
		rig.Mirror.Corrections.Should().Be(corrections);

		rig.ServerPlayer.EffectsManager.RemoveEffect(hidden);
		rig.Idle(30);
		health.CurrentValue.Should().Be(80);
		health.Modifier.Should().Be(0);
		rig.Mirror.Corrections.Should().Be(corrections + 1);
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void The_owner_s_value_is_the_server_s_though_a_hidden_effect_took_it_past_its_range()
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		ActiveEffectHandle hidden = rig.ServerPlayer.EffectsManager.ApplyEffect(
			new Effect(HiddenModifier(Morale, ModifierOperation.FlatBonus, 1000), new EffectOwnership(null, null)))!;
		rig.Idle(30);
		player.Attributes[Morale].CurrentValue.Should().Be(1000);
		long corrections = rig.Mirror.Corrections;

		rig.ServerPlayer.EffectsManager.RemoveEffect(hidden);
		Apply(rig, Gain(Morale, 990));
		rig.Idle(30);

		rig.ServerPlayer.Attributes[Morale].CurrentValue.Should().Be(990);
		player.Attributes[Morale].CurrentValue.Should().Be(990);
		player.Attributes[Morale].Modifier.Should().Be(0);
		rig.Mirror.Corrections.Should().Be(corrections + 1);
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void A_value_a_hidden_effect_brings_back_from_its_limit_has_no_overflow()
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		EntityAttribute morale = player.Attributes[Morale];
		Apply(rig, Gain(Morale, 1000));
		Apply(rig, rig.ServerAssets.Cloak);
		rig.Idle(30);
		morale.Overflow.Should().Be(10);

		ActiveEffectHandle hidden = rig.ServerPlayer.EffectsManager.ApplyEffect(
			new Effect(HiddenModifier(Morale, ModifierOperation.FlatBonus, -30), new EffectOwnership(null, null)))!;
		rig.Idle(30);

		morale.CurrentValue.Should().Be(980);
		morale.Overflow.Should().Be(0);
		morale.Modifier.Should().Be(-20);

		rig.ServerPlayer.EffectsManager.RemoveEffect(hidden);
		rig.Idle(30);

		morale.CurrentValue.Should().Be(1000);
		morale.Overflow.Should().Be(10);
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void A_value_a_hidden_effect_makes_stays_in_a_range_as_wide_as_a_number_goes()
	{
		var rig = new Rig(NetworkConditions.Good);
		rig.Assets.SetUp = x => x.Attributes.AddAttributeSet(new WideAttributeSet());
		rig.ServerAssets.SetUp = rig.Assets.SetUp;
		Player player = rig.JoinWithPlayer();
		EntityAttribute wealth = player.Attributes["WideAttributeSet.Wealth"];
		rig.ServerPlayer.EffectsManager.ApplyEffect(new Effect(
			HiddenModifier("WideAttributeSet.Wealth", ModifierOperation.Override, 2_000_000_000),
			new EffectOwnership(null, null)));
		rig.Idle(30);
		wealth.CurrentValue.Should().Be(2_000_000_000);
		var changes = new List<int>();
		wealth.OnValueChanged += (_, change) => changes.Add(change);

		Apply(rig, Gain("WideAttributeSet.Wealth", 500_000_000));
		rig.Idle(30);

		wealth.BaseValue.Should().Be(1_500_000_000);
		wealth.CurrentValue.Should().Be(2_000_000_000);
		changes.Should().BeEmpty();
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void The_owner_s_effects_add_to_the_values_a_hidden_effect_makes()
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		int speed = player.Attributes[Speed].CurrentValue;
		rig.ServerPlayer.EffectsManager.ApplyEffect(
			new Effect(HiddenModifier(Speed, ModifierOperation.FlatBonus, -20), new EffectOwnership(null, null)));
		rig.Idle(20);
		long corrections = rig.Mirror.Corrections;

		EchoOnBoth(
			rig,
			player,
			x => x.EffectsManager.ApplyEffect(new Effect(rig.Assets.Slow, new EffectOwnership(x, x))),
			x => x.EffectsManager.ApplyEffect(new Effect(rig.ServerAssets.Slow, new EffectOwnership(x, x))));

		player.Attributes[Speed].CurrentValue.Should().Be(speed - 70);
		rig.Idle(60);
		player.Attributes[Speed].CurrentValue.Should().Be(speed - 20);
		rig.Mirror.Corrections.Should().Be(corrections, "it predicts its own effect from the server's value");
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void An_effect_follows_an_attribute_a_hidden_effect_changes()
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		Lend(rig, rig.ServerAssets.Rally, rig.ServerPlayer);
		rig.Idle(20);
		long corrections = rig.Mirror.Corrections;

		rig.ServerPlayer.EffectsManager.ApplyEffect(
			new Effect(HiddenModifier(Health, ModifierOperation.FlatBonus, -20), new EffectOwnership(null, null)));
		rig.Idle(30);

		player.Attributes[Health].CurrentValue.Should().Be(70);
		player.Attributes[Morale].CurrentValue.Should().Be(70);
		player.Attributes[Morale].Modifier.Should().Be(70);
		rig.Mirror.Corrections.Should().Be(corrections + 1);
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void The_owner_has_the_value_an_effect_reads_from_a_source_it_never_had()
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		Player source = rig.AddDummy();
		rig.Server.Replication!.Relevancy = new SwitchedRelevancy { Hidden = source };
		rig.Idle(20);
		Lend(rig, rig.ServerAssets.Rally, source);
		rig.Idle(20);

		player.Attributes[Morale].CurrentValue.Should().Be(90);
		long corrections = rig.Mirror.Corrections;
		rig.Idle(30);
		rig.Mirror.Corrections.Should().Be(corrections);

		source.EffectsManager.ApplyEffect(new Effect(rig.ServerAssets.Hurt, new EffectOwnership(null, null)));
		rig.Idle(30);
		player.Attributes[Morale].CurrentValue.Should().Be(80);
		rig.Mirror.Corrections.Should().Be(corrections + 1, "the client can't foresee the change");
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void A_player_let_go_of_goes_back_to_what_its_own_effects_make_its_values()
	{
		var rig = new Rig(NetworkConditions.Good) { OwnerReusesPlayer = true };
		Player player = rig.JoinWithPlayer();
		rig.ServerPlayer.EffectsManager.ApplyEffect(
			new Effect(HiddenModifier(Health, ModifierOperation.FlatBonus, -20), new EffectOwnership(null, null)));
		rig.Idle(30);
		player.Attributes[Health].CurrentValue.Should().Be(70);
		var heard = new List<int>();
		player.Attributes[Health].OnValueChanged += (_, change) => heard.Add(change);

		rig.Server.Replication!.Unregister(rig.ServerPlayer);
		rig.Idle(30);

		player.Attributes[Health].CurrentValue.Should().Be(90);
		heard.Should().Equal(20);
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void A_reused_player_keeps_its_abilities()
	{
		var rig = new Rig(NetworkConditions.Good) { OwnerReusesPlayer = true };
		Player player = rig.JoinWithPlayer();
		EntityAbilities abilities = rig.ServerPlayer.Abilities;
		abilities.ClearAbility(Find(rig.ServerPlayer, rig.ServerAssets.Dash)!);
		abilities.GrantAbilityPermanently(rig.ServerAssets.Dash, 1, LevelComparison.None, rig.ServerPlayer);
		rig.Idle(30);
		AbilityHandle dash = Find(player, rig.Assets.Dash)!;

		rig.Server.Replication!.Unregister(rig.ServerPlayer);
		rig.Idle(30);
		rig.JoinWithPlayer().Should().Be(player);

		dash.IsValid.Should().BeTrue();
	}

	[Theory]
	[Trait("Networking", "Prediction")]
	[InlineData(false)]
	[InlineData(true)]
	public void An_ability_a_handler_takes_away_as_the_owner_takes_in_the_server_s_comes_back(bool asItIsGranted)
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		EntityAbilities abilities = rig.ServerPlayer.Abilities;
		rig.Idle(8);
		bool cleared = false;

		void ClearGift(AbilityHandle handle)
		{
			if (!cleared && Find(player, rig.Assets.Gift) is AbilityHandle gift && (!asItIsGranted || handle == gift))
			{
				cleared = true;
				player.Abilities.ClearAbility(gift);
			}
		}

		if (asItIsGranted)
		{
			player.Abilities.OnAbilityGranted += ClearGift;
		}
		else
		{
			abilities.GrantAbilityPermanently(rig.ServerAssets.Gift, 1, LevelComparison.None, null);
			rig.Idle(20);
			player.Abilities.OnAbilityChanged += ClearGift;
			abilities.GrantAbilityPermanently(rig.ServerAssets.Dash, 4, LevelComparison.Higher, rig.ServerPlayer);
		}

		abilities.GrantAbilityPermanently(rig.ServerAssets.Gift, 2, LevelComparison.Higher, null);
		rig.Idle(30);
		long corrections = rig.Mirror.Corrections;
		rig.Idle(30);

		cleared.Should().BeTrue();
		Find(player, rig.Assets.Gift)!.Level.Should().Be(2);
		rig.Mirror.Corrections.Should().Be(corrections);
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void The_owner_loses_the_ability_the_server_clears()
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		AbilityHandle mine = Find(player, rig.Assets.Dash)!;

		rig.ServerPlayer.Abilities.ClearAbility(Find(rig.ServerPlayer, rig.ServerAssets.Dash)!);
		rig.Idle(20);
		long corrections = rig.Mirror.Corrections;
		rig.Idle(20);

		mine.IsValid.Should().BeFalse();
		rig.Mirror.Corrections.Should().Be(corrections);
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void The_owner_has_an_ability_for_each_grant_the_server_tells_apart()
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		var trap = new Player(rig.ServerAssets, rig.ServerCues);

		foreach (Player? source in new[] { null, trap, rig.ServerPlayer })
		{
			rig.ServerPlayer.Abilities.GrantAbilityPermanently(rig.ServerAssets.Gift, 1, LevelComparison.None, source);
			rig.Idle(5);
		}

		rig.Idle(20);
		long corrections = rig.Mirror.Corrections;
		rig.Idle(20);

		player.Abilities.GrantedAbilities.Count.Should().Be(rig.ServerPlayer.Abilities.GrantedAbilities.Count);
		rig.Mirror.Corrections.Should().Be(corrections);
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void The_owner_catches_up_with_its_abilities_after_a_long_loss()
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		EntityAbilities abilities = rig.ServerPlayer.Abilities;
		rig.LosesServerPackets = true;
		abilities.ClearAbility(Find(rig.ServerPlayer, rig.ServerAssets.Dash)!);

		for (int i = 0; i < 20; i++)
		{
			AbilityHandle gift = abilities.GrantAbilityPermanently(
				rig.ServerAssets.Gift, i, LevelComparison.None, rig.ServerPlayer);
			rig.Idle(5);
			abilities.ClearAbility(gift);
			rig.Idle(5);
		}

		abilities.GrantAbilityPermanently(rig.ServerAssets.Gift, 7, LevelComparison.None, rig.ServerPlayer);
		rig.Idle(5);
		rig.LosesServerPackets = false;
		rig.Idle(60);
		long corrections = rig.Mirror.Corrections;
		rig.Idle(20);

		Find(player, rig.Assets.Gift)!.Level.Should().Be(7);
		Find(player, rig.Assets.Dash).Should().BeNull();
		rig.Mirror.Corrections.Should().Be(corrections);
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void An_ability_the_registry_does_not_list_stays_the_server_s()
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();

		rig.ServerPlayer.Abilities.GrantAbilityPermanently(
			new AbilityData("Secret"), 1, LevelComparison.None, rig.ServerPlayer);
		rig.Idle(40);

		player.Abilities.GrantedAbilities.Should().HaveCount(11);
		rig.Mirror.Corrections.Should().Be(0);
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void A_client_keeps_no_more_ticks_than_its_input_may_lead_by()
	{
		ReplicationClient mirror = new Rig(NetworkConditions.Good).Mirror;
		const int most = (int)(NetworkSession.MaxInputLead * TickRate);

		mirror.PredictionHistoryTicks = most;
		Action more = () => mirror.PredictionHistoryTicks = most + 1;

		more.Should().Throw<ArgumentOutOfRangeException>();
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void The_owner_runs_ahead_of_the_server_and_every_packet_agrees()
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		long corrections = rig.Mirror.Corrections;

		rig.Hold("right", 120);

		rig.Client.Clock.Tick
			.Should().BeGreaterThan(rig.Server.Clock.Tick + 4, "the owner simulates ahead of the server");
		player.Position.X
			.Should().BeGreaterThan(rig.ServerPlayer.Position.X);
		rig.Mirror.Confirmations
			.Should().BeGreaterThan(30);
		rig.Mirror.Corrections
			.Should().Be(corrections, "nothing the owner predicted was wrong");
		rig.ServerPlayer.Position.X
			.Should().BeApproximately(player.PositionAt(rig.Server.Clock.Tick - 1).X, 1e-4f);
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void The_owner_s_entity_agrees_from_the_first_packet_it_is_bound_at()
	{
		var rig = new Rig(NetworkConditions.Good);
		rig.JoinWithPlayer();

		rig.Mirror.Corrections.Should().Be(0, "it starts as the server's did, at the tick the server's began from");
	}

	[Theory]
	[InlineData(0)]
	[InlineData(1)]
	[Trait("Networking", "Prediction")]
	public void What_the_owner_s_entity_starts_at_its_setup_runs_on_the_server_s_ticks(int stepsBeforeSpawn)
	{
		var rig = new Rig(NetworkConditions.Good) { Pulses = true };
		rig.JoinWithPlayer(stepsBeforeSpawn: stepsBeforeSpawn);

		rig.Idle(120);

		rig.Mirror.Corrections
			.Should().Be(0, "its periods fall on the server's ticks, whichever tick the spawn was first sent at");
		rig.Mirror.Confirmations.Should().BeGreaterThan(30);
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void Nothing_is_predicted_before_the_clock_knows_how_far_ahead_to_run()
	{
		var rig = new Rig(new NetworkConditions(0.1, 0, 0));
		Player player = rig.JoinWithPlayer(holding: "right");

		rig.Mirror.Corrections.Should().Be(0, "what it sent before then arrived after the server ran it");
		rig.ServerPlayer.Position.X.Should().BeApproximately(player.PositionAt(rig.Server.Clock.Tick - 1).X, 1e-4f);
		player.Position.X.Should().BePositive("it predicted from then on");
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void The_owner_makes_its_entity_where_the_server_s_was_as_it_was_registered()
	{
		var rig = new Rig(NetworkConditions.Good);
		rig.JoinWithPlayer(movedBeforeSent: new Vector3(0.5f, 0, 0));

		rig.SpawnedAt.Should().Be(
			new BodyState(Vector3.Zero, Quaternion.Identity, Vector3.Zero, Grounded: true),
			"the server's setup ran there, before its body moved");
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void An_effect_from_elsewhere_is_taken_in_at_the_tick_it_landed_after()
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		rig.Hold("right", 30);

		rig.ServerPlayer.EffectsManager.ApplyEffect(new Effect(rig.ServerAssets.Slow, new EffectOwnership(null, null)));
		long corrections = rig.Mirror.Corrections;
		rig.Hold("right", 20);

		rig.Mirror.Corrections.Should().Be(corrections + 1);
		rig.Mirror.LastCorrectionTicks.Should().BePositive();
		player.Tags.AllTags.HasTag(rig.Assets.Tag("state.slowed")).Should().BeTrue();
		player.Attributes[Speed].CurrentValue.Should().Be(50);

		rig.Hold("right", 40);

		player.Tags.AllTags.HasTag(rig.Assets.Tag("state.slowed")).Should().BeFalse("it ended where it did there");
		rig.Mirror.Corrections.Should().Be(corrections + 1, "it ends on its own, at the server's tick");
		rig.ServerPlayer.Position.X.Should().BeApproximately(player.PositionAt(rig.Server.Clock.Tick - 1).X, 1e-4f);
	}

	[Theory]
	[Trait("Networking", "Prediction")]
	[InlineData(true)]
	[InlineData(false)]
	public void An_effect_from_an_entity_the_owner_does_not_have_is_put_right_once(bool isNetworked)
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		var source = new Player(rig.ServerAssets, rig.ServerCues);

		if (isNetworked)
		{
			source = rig.AddDummy();
			rig.Server.Replication!.Unregister(source);
		}

		rig.Idle(10);
		long corrections = rig.Mirror.Corrections;

		rig.ServerPlayer.EffectsManager.ApplyEffect(
			new Effect(rig.ServerAssets.Slow, new EffectOwnership(source, source)));
		rig.Idle(20);

		player.EffectsManager.GetActiveEffects().Should().ContainSingle()
			.Which.Effect!.Ownership.Source.Should().BeNull("this client has nothing of it");
		rig.Mirror.Corrections.Should().Be(corrections + 1, "only taking the effect in needs one");
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void The_source_of_an_effect_on_the_owner_s_entity_is_whatever_the_client_has_of_it()
	{
		var rig = new Rig(NetworkConditions.Good);
		var relevancy = new SwitchedRelevancy();
		rig.Server.Replication!.Relevancy = relevancy;
		Player player = rig.JoinWithPlayer();
		Player source = rig.AddDummy();
		relevancy.Hidden = source;
		rig.Idle(10);

		rig.ServerPlayer.EffectsManager.ApplyEffect(
			new Effect(rig.ServerAssets.Slow, new EffectOwnership(source, source)));
		rig.Idle(8);
		Effect slow = player.EffectsManager.GetActiveEffects().Single().Effect!;
		long corrections = rig.Mirror.Corrections;
		slow.Ownership.Source.Should().BeNull("this client has nothing of it yet");

		relevancy.Hidden = null;
		rig.Idle(8);
		IForgeEntity mirrored = rig.Mirror.Entities.Single(x => x != player);
		slow.Ownership.Should().Be(new EffectOwnership(mirrored, mirrored));

		relevancy.Hidden = source;
		rig.Idle(8);
		slow.Ownership.Source.Should().BeNull("it left, and what's left of it is nothing to query");
		slow.Ownership.Owner.Should().BeNull();
		rig.Mirror.Corrections.Should().Be(corrections, "the effect is the same all along");
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void An_ability_an_input_event_triggers_is_predicted_and_runs_once_through_a_correction()
	{
		var rig = new Rig(NetworkConditions.Good);
		rig.JoinWithPlayer();
		rig.Idle(10);
		long corrections = rig.Mirror.Corrections;

		rig.RaiseInputEvent("event.hit");

		rig.Assets.Log.Should().Equal(["glow on Link", "glow shown"], "the owner runs it in the tick it raised it");

		rig.Idle(10);
		rig.Mirror.Corrections.Should().Be(corrections, "the server ran it in the same tick");

		rig.ServerPlayer.EffectsManager.ApplyEffect(new Effect(rig.ServerAssets.Slow, new EffectOwnership(null, null)));
		rig.Idle(50);

		rig.Mirror.Corrections.Should().Be(corrections + 1);
		rig.Assets.Log.Should().Equal(
			["glow on Link", "glow shown", "glow off", "glow hidden"],
			"the correction runs the event's tick again without starting it twice");
		rig.ServerAssets.Log.Should().Equal("glow on Link", "glow off");
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void A_persistent_cue_of_an_effect_from_elsewhere_ends_when_the_effect_does()
	{
		var rig = new Rig(NetworkConditions.Good);
		rig.JoinWithPlayer();
		rig.Idle(10);

		rig.ServerPlayer.EffectsManager.ApplyEffect(
			new Effect(rig.ServerAssets.Burning, new EffectOwnership(null, null)));
		rig.Idle(90);

		rig.Mirror.Corrections.Should().BeGreaterThan(1, "each burn corrects the owner");
		rig.ClientFireLog.Applied.Should().Equal("cue.fire");
		rig.ClientFireLog.Removed.Should().Equal("cue.fire");
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void Damage_from_elsewhere_reaches_the_owner_as_its_base_value()
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		rig.Hold("right", 30);

		rig.ServerPlayer.EffectsManager.ApplyEffect(new Effect(rig.ServerAssets.Hurt, new EffectOwnership(null, null)));
		rig.Hold("right", 30);

		player.Attributes[Health].BaseValue.Should().Be(80);
		player.Attributes[Health].CurrentValue.Should().Be(80);
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void A_body_the_server_moved_puts_the_owner_right_and_its_ticks_run_again_from_there()
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		rig.Hold("right", 30);

		long pushed = rig.Server.Clock.Tick - 1;
		rig.ServerPlayer.Mover.Push(new Vector3(0, 0, 2));
		rig.Hold("right", 30);

		player.Position.Z.Should().BeApproximately(2, 1e-3f);
		player.PositionAt(pushed + 20).X.Should().BeApproximately(
			rig.ServerPlayer.PositionAt(pushed + 20).X,
			1e-3f,
			"the owner goes on from the server's body as sent, to a thousandth");
	}

	[Theory]
	[Trait("Networking", "Prediction")]
	[InlineData(false, 6, false)]
	[InlineData(true, 6, false)]
	[InlineData(false, 1, false)]
	[InlineData(true, 1, false)]
	[InlineData(false, 6, true)]
	public void A_shot_leaves_its_owner_at_once_and_ends_where_the_server_s_did(
		bool lossy,
		float ownerWall,
		bool corrected)
	{
		var rig = new Rig(lossy ? new NetworkConditions(0.1, 0.01, 0.05f) : NetworkConditions.Good, seed: 3);
		Player player = rig.JoinWithPlayer();
		rig.ServerPlayer.Wall.At = 2;
		player.Wall.At = ownerWall;
		long corrections = rig.Mirror.Corrections;

		rig.Hold("shoot", 1);

		if (corrected)
		{
			rig.ServerPlayer.EffectsManager.ApplyEffect(
				new Effect(rig.ServerAssets.Slow, new EffectOwnership(null, null)));
		}

		ProjectileFlight launched = player.Shots.Flights
			.Should().ContainSingle("it launched on the owner's own tick").Subject;
		launched.IsFlying
			.Should().BeTrue();

		rig.Idle(90);

		ProjectileFlight server = rig.ServerPlayer.Shots.Flights
			.Should().ContainSingle().Subject;
		ProjectileFlight owner = player.Shots.Flights
			.Should().ContainSingle("the server's launch isn't the owner's twice").Subject;
		server.Id
			.Should().Be(launched.Id);
		server.End
			.Should().Be(FlightEnd.Impact);
		owner.End
			.Should().Be(FlightEnd.Impact);
		owner.EndTick
			.Should().Be(server.EndTick);
		owner.EndPoint
			.Should().Be(server.EndPoint, "where the server ended it, wherever this machine's wall is");
		if (corrected)
		{
			rig.Mirror.Corrections
				.Should().BeGreaterThan(corrections, "the slow corrects the owner while the shot flies");
		}
		else if (!lossy)
		{
			rig.Mirror.Corrections
				.Should().Be(corrections, "flights aren't checked: the server's word on them is their end");
		}
	}

	[Theory]
	[Trait("Networking", "Prediction")]
	[InlineData(false)]
	[InlineData(true)]
	public void A_launch_the_owner_doesn_t_predict_reaches_it_beside_its_own(bool corrected)
	{
		var rig = new Rig(NetworkConditions.Good, seed: 3);
		Player player = rig.JoinWithPlayer();
		long corrections = rig.Mirror.Corrections;

		rig.Hold("volley", 1);
		player.Shots.Flights.Should().ContainSingle("the owner predicts one of the two");

		for (int i = 0; i < 60 && player.Shots.Flights.Count < 2; i++)
		{
			rig.Idle(1);
		}

		if (corrected)
		{
			rig.ServerPlayer.EffectsManager.ApplyEffect(
				new Effect(rig.ServerAssets.Slow, new EffectOwnership(null, null)));
		}

		rig.Idle(30);

		ShotId[] server = [.. rig.ServerPlayer.Shots.Flights.Select(x => x.Id)];
		server.Should().HaveCount(2);
		server.Should().Contain(x => x.Sequence < 0, "the server's own shot doesn't take the predicted one's name");
		player.Shots.Flights.Select(x => x.Id).Should().BeEquivalentTo(server);

		if (corrected)
		{
			rig.Mirror.Corrections.Should().BeGreaterThan(corrections, "the server's shot outlasts the correction");
		}
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void A_dash_shows_at_once_on_its_owner_and_the_server_agrees()
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		rig.Hold("right", 30);
		long corrections = rig.Mirror.Corrections;

		rig.Press("dash");

		player.Tags.AllTags.HasTag(rig.Assets.Tag("state.dashing")).Should().BeTrue();
		rig.ServerPlayer.Tags.AllTags.HasTag(rig.Assets.Tag("state.dashing")).Should().BeFalse();

		rig.Hold("right", 60);

		rig.Mirror.Corrections.Should().Be(corrections, "the server dashed where the owner did");
		rig.ClientCueLog.Executed.Should().Equal("cue.dash");
		rig.ServerPlayer.Position.X.Should().BeApproximately(player.PositionAt(rig.Server.Clock.Tick - 1).X, 1e-4f);
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void A_correction_during_a_dash_shows_nothing_twice()
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		rig.Hold("right", 30);

		rig.Press("dash");
		rig.Hold("right", 2);
		rig.ServerPlayer.EffectsManager.ApplyEffect(new Effect(rig.ServerAssets.Hurt, new EffectOwnership(null, null)));
		long corrections = rig.Mirror.Corrections;
		rig.Hold("right", 30);

		rig.Mirror.Corrections.Should().BeGreaterThan(corrections);
		rig.ClientCueLog.Executed.Should().Equal("cue.dash");
		rig.ClientCueLog.Applied.Should().Equal("cue.trail");
		rig.ClientCueLog.Removed.Should().Equal("cue.trail");
		player.Attributes[Health].BaseValue.Should().Be(80);
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void A_graph_s_presentation_action_shows_once_through_a_correction()
	{
		var rig = new Rig(NetworkConditions.Good);
		rig.JoinWithPlayer();

		rig.Press("spark");
		rig.ServerPlayer.EffectsManager.ApplyEffect(new Effect(rig.ServerAssets.Hurt, new EffectOwnership(null, null)));
		long corrections = rig.Mirror.Corrections;
		rig.Idle(30);

		rig.Mirror.Corrections.Should().BeGreaterThan(corrections);
		rig.Assets.Log.Should().Equal("spark", "spark again while correcting");
		rig.ServerAssets.Log.Should().Equal(
			["spark", "summon", "glow on Link", "glow off"],
			"only the server summons and runs the Server Only region");
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void A_Server_Only_ability_runs_on_the_server_and_its_owner_shows_it_as_a_copy()
	{
		var rig = new Rig(NetworkConditions.Good);
		rig.JoinWithPlayer();
		long corrections = rig.Mirror.Corrections;

		rig.Press("chant");

		rig.Assets.Log.Should().BeEmpty("the owner doesn't run it");

		rig.Idle(20);

		rig.Assets.Log.Should().Equal("glow on Replication", "glow shown");

		rig.Idle(40);

		rig.Assets.Log.Should().Equal("glow on Replication", "glow shown", "glow off", "glow hidden");
		rig.ServerAssets.Log.Should().Equal("glow on Link", "glow off");
		rig.Mirror.Corrections.Should().Be(corrections);
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void A_run_the_server_starts_from_elsewhere_is_taken_in_and_its_owner_runs_it()
	{
		var rig = new Rig(NetworkConditions.Good);
		rig.JoinWithPlayer();
		long corrections = rig.Mirror.Corrections;

		rig.ServerPlayer.Events.Raise(new EventData
		{
			EventTags = new TagContainer(rig.ServerAssets.Tags, [rig.ServerAssets.Tag("event.hit")]),
			Target = rig.ServerPlayer,
		});
		rig.Idle(60);

		rig.Assets.Log.Should().Equal("glow on Link", "glow shown", "glow off", "glow hidden");
		rig.ServerAssets.Log.Should().Equal("glow on Link", "glow off");
		rig.Mirror.Corrections.Should().Be(corrections + 1, "taking the run in is the one correction");
	}

	[Theory]
	[Trait("Networking", "Prediction")]
	[InlineData(true)]
	[InlineData(false)]
	public void A_run_taken_in_starts_with_the_data_the_server_s_did(bool isTyped)
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		GrantOnServer(rig, isTyped ? rig.ServerAssets.Recoil : rig.ServerAssets.Startle);
		var blow = new BlowData(7, "north");
		var tags = new TagContainer(rig.ServerAssets.Tags, [rig.ServerAssets.Tag("event.shove")]);

		if (isTyped)
		{
			rig.ServerPlayer.Events.Raise(new EventData<BlowData>
			{
				EventTags = tags,
				Target = rig.ServerPlayer,
				Payload = blow,
			});
		}
		else
		{
			rig.ServerPlayer.Events.Raise(new EventData
			{
				EventTags = tags,
				Target = rig.ServerPlayer,
				Payload = blow,
			});
		}

		rig.Idle(30);

		string started = isTyped ? $"typed {blow}" : $"untyped {blow}";
		rig.ServerAssets.Log.Should().Equal(started);
		rig.Assets.Log.Distinct().Should().Equal(started);
		Find(player, isTyped ? rig.Assets.Recoil : rig.Assets.Startle)!.IsActive.Should().BeTrue();
		rig.Client.MalformedPackets.Should().Be(0);
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void A_run_only_the_server_s_tick_started_starts_here_with_its_data()
	{
		var rig = new Rig(NetworkConditions.Good);
		rig.JoinWithPlayer();
		AbilityHandle recoil = GrantOnServer(rig, rig.ServerAssets.Recoil);

		rig.InServerTick(() => recoil.TryActivate(new BlowData(3, "own"), out _));
		rig.Idle(30);

		rig.ServerAssets.Log.Should().Equal($"typed {new BlowData(3, "own")}");
		rig.Assets.Log.Distinct().Should().Equal(rig.ServerAssets.Log);
	}

	[Theory]
	[Trait("Networking", "Prediction")]
	[InlineData(true)]
	[InlineData(false)]
	public void A_run_whose_data_does_not_travel_is_taken_in_without_it(bool hasCodec)
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		AbilityHandle recoil = GrantOnServer(rig, rig.ServerAssets.Recoil);

		if (hasCodec)
		{
			recoil.TryActivate(new UnwritableData(1), out _).Should().BeTrue();
			FluentActions.Invoking(() => rig.Idle(30)).Should().Throw<InvalidOperationException>("it's said once");
		}
		else
		{
			recoil.TryActivate(new UnsentData(1), out _).Should().BeTrue();
		}

		rig.Idle(30);

		rig.Assets.Log.Distinct().Should().Equal("untyped ");
		Find(player, rig.Assets.Recoil)!.IsActive.Should().BeTrue();
		rig.Client.MalformedPackets.Should().Be(0);
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void Data_that_can_not_be_written_holds_nothing_else_of_its_entity_back()
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		GrantOnBoth(rig, player, x => x.Charge);
		rig.Idle(20);
		AbilityHandle charge = Find(rig.ServerPlayer, rig.ServerAssets.Charge)!;
		charge.TryActivate(new BlowData(7, "north"), out _).Should().BeTrue();
		charge.TryActivate(new UnwritableData(1), out _).Should().BeTrue();
		int sent = 0;

		while (rig.Assets.Charges.Count == 0 && sent < 20)
		{
			sent++;

			try
			{
				rig.Idle(1);
			}
			catch (InvalidOperationException)
			{
				rig.LosesServerPackets = true;
			}
		}

		rig.Assets.Charges.Should().HaveCount(2, "the send that threw brought both runs");
	}

	// The behavior changes the object as it starts, on the server before anything is sent, and here before the run
	// starts again: it ended here longer ago than the client remembers.
	[Fact]
	[Trait("Networking", "Prediction")]
	public void A_run_starts_with_its_data_as_it_was_when_the_server_s_started()
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		AbilityHandle recoil = GrantOnServer(rig, rig.ServerAssets.Recoil);
		var purse = new Purse { Coins = 7 };

		recoil.TryActivate(purse, out _).Should().BeTrue();
		rig.Idle(60);

		purse.Coins.Should().Be(8);
		rig.Assets.Log.Should().Equal("untyped 7");

		rig.LosesServerPackets = true;
		Find(player, rig.Assets.Recoil)!.Cancel();
		rig.Idle(200);
		rig.LosesServerPackets = false;
		rig.Idle(60);

		rig.Assets.Log.Should().Equal("untyped 7", "untyped 7");
	}

	// The behavior changes the object as it starts, before the session the player joins has the run. A session between
	// can have no codec for it, or one that rounds it.
	[Theory]
	[Trait("Networking", "Prediction")]
	[InlineData(false, null)]
	[InlineData(true, null)]
	[InlineData(true, 5)]
	public void A_run_that_went_on_from_another_session_starts_here_with_its_data(bool hasOneBetween, int? step)
	{
		var rig = new Rig(NetworkConditions.Good)
		{
			BeforeRegistering = (player, assets) =>
			{
				NetworkSession first = AnotherSession(assets, purseStep: 1);
				first.Replication!.Register(player, 0, new PeerId(5));
				StartChangingPurse(player, assets);
				first.Replication.Unregister(player);

				if (hasOneBetween)
				{
					NetworkSession second = AnotherSession(assets, step);
					second.Replication!.Register(player, 0, new PeerId(5));
					second.Replication.Send(10);
					second.Replication.Unregister(player);
				}
			},
		};

		rig.JoinWithPlayer();

		rig.Assets.Log.Distinct().Should().Equal("untyped 7");
		rig.Client.MalformedPackets.Should().Be(0);
	}

	[Theory]
	[Trait("Networking", "Prediction")]
	[InlineData(false)]
	[InlineData(true)]
	public void A_run_started_between_sessions_has_its_data_written_in_the_next_one(bool closes)
	{
		var rig = new Rig(NetworkConditions.Good)
		{
			BeforeRegistering = (player, assets) =>
			{
				NetworkSession before = AnotherSession(assets, purseStep: 1);
				before.Replication!.Register(player, 0, new PeerId(5));

				if (closes)
				{
					before.Disconnect();
				}
				else
				{
					before.Replication.Unregister(player);
				}

				StartChangingPurse(player, assets);
			},
		};

		rig.JoinWithPlayer();

		rig.Assets.Log.Distinct().Should().Equal("untyped 8");
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void What_writing_data_threw_is_said_of_a_run_that_ended_as_it_started()
	{
		var rig = new Rig(NetworkConditions.Good);
		rig.JoinWithPlayer();
		AbilityHandle echo = GrantOnServer(rig, rig.ServerAssets.Echo);

		echo.TryActivate(new UnwritableData(1), out _).Should().BeTrue();

		echo.IsActive.Should().BeFalse();
		FluentActions.Invoking(() => rig.Idle(30)).Should().Throw<InvalidOperationException>("it's said once");
		rig.Idle(30);
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void What_writing_data_threw_is_said_while_a_behavior_can_t_be_captured()
	{
		var rig = new Rig(NetworkConditions.Good);
		rig.JoinWithPlayer();
		AbilityHandle echo = GrantOnServer(rig, rig.ServerAssets.Echo);
		rig.Press("dash");

		for (int i = 0; i < 30 && !rig.ServerPlayer.Tags.AllTags.HasTag(rig.ServerAssets.Tag("state.dashing")); i++)
		{
			rig.Idle(1);
		}

		long tick = rig.Server.Clock.Tick + 10;
		rig.ServerAssets.FailsCapture = true;
		echo.TryActivate(new UnwritableData(1), out _).Should().BeTrue();

		Send(tick).Should().Throw<InvalidOperationException>().WithMessage("*written*");
		Send(tick + 10).Should().Throw<InvalidOperationException>().WithMessage("*captured*");

		Action Send(long at)
		{
			return () => rig.Server.Replication!.Send(at);
		}
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void Data_read_past_its_end_is_refused()
	{
		var rig = new Rig(NetworkConditions.Good);
		rig.JoinWithPlayer();
		AbilityHandle recoil = GrantOnServer(rig, rig.ServerAssets.Recoil);

		recoil.TryActivate(new ShortData(true), out _).Should().BeTrue();
		rig.Idle(30);

		rig.Assets.Log.Should().BeEmpty();
		rig.Client.MalformedPackets.Should().BePositive();
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void An_action_a_predicted_run_executes_outside_its_owner_s_tick_shows_on_the_owner_once()
	{
		var rig = new Rig(NetworkConditions.Good);
		rig.JoinWithPlayer();
		rig.Press("guard");
		rig.Idle(30);

		for (int blows = 1; blows <= 2; blows++)
		{
			rig.ServerPlayer.Events.Raise(new EventData
			{
				EventTags = new TagContainer(rig.ServerAssets.Tags, [rig.ServerAssets.Tag("event.blow")]),
				Target = rig.ServerPlayer,
			});
			rig.Idle(30);
		}

		rig.ServerAssets.Log.Should().Equal("spark 0", "spark 7");
		rig.Assets.Log.Should().Equal(
			["spark 0", "spark 7"],
			"its own run never had the event, so the server's word shows it, with what the run set in between");

		rig.Press("guard");
		rig.Idle(30);

		rig.ClientPlayer!.Abilities.TryGetAbility(rig.Assets.Guard, out AbilityHandle? guard, rig.ClientPlayer)
			.Should().BeTrue();
		guard!.IsActive.Should().BeTrue("what it was sent is only what to show: the run is its own");
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void An_action_outside_its_owner_s_tick_reads_the_level_the_ability_has_then()
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		GrantOnBoth(rig, player, x => x.Sally);
		rig.Press("right");
		rig.Idle(30);
		Blow();

		rig.ServerPlayer.Abilities.GrantAbilityPermanently(rig.ServerAssets.Sally, 3, LevelComparison.Higher, null);
		rig.Idle(30);
		Blow();

		rig.ServerAssets.Log.Should().Equal("spark 1", "spark 3");
		rig.Assets.Log.Should().Equal("spark 1", "spark 3");

		void Blow()
		{
			rig.ServerPlayer.Events.Raise(new EventData
			{
				EventTags = new TagContainer(rig.ServerAssets.Tags, [rig.ServerAssets.Tag("event.blow")]),
				Target = rig.ServerPlayer,
			});
			rig.Idle(30);
		}
	}

	[Theory]
	[Trait("Networking", "Prediction")]
	[InlineData(true)]
	[InlineData(false)]
	public void An_action_a_run_from_elsewhere_sets_off_shows_on_the_owner_once(bool isEnding)
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		GrantOnBoth(rig, player, x => x.Vow);
		rig.Press("guard");
		rig.Idle(30);
		Listen(player, rig.Assets);
		Listen(rig.ServerPlayer, rig.ServerAssets);
		AbilityHandle vow = Find(rig.ServerPlayer, rig.ServerAssets.Vow)!;

		vow.TryActivate(out _).Should().BeTrue();
		rig.Idle(30);

		if (isEnding)
		{
			vow.Cancel();
			rig.Idle(30);
		}

		rig.ServerAssets.Log.Should().ContainSingle();
		rig.Assets.Log.Should().Equal(rig.ServerAssets.Log);

		void Listen(Player owner, Assets assets)
		{
			AbilityHandle ability = Find(owner, assets.Vow)!;

			if (isEnding)
			{
				owner.Abilities.OnAbilityEnded += x => Blow(x.Ability);
			}
			else
			{
				owner.Abilities.OnAbilityActivated += Blow;
			}

			void Blow(AbilityHandle changed)
			{
				if (changed == ability)
				{
					owner.Events.Raise(new EventData
					{
						EventTags = new TagContainer(assets.Tags, [assets.Tag("event.blow")]),
						Target = owner,
					});
				}
			}
		}
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void An_action_the_setup_of_the_owner_s_entity_executes_shows_on_the_owner_once()
	{
		var rig = new Rig(NetworkConditions.Good) { SparksAtSetup = true };
		rig.JoinWithPlayer();

		rig.ServerAssets.Log.Should().ContainSingle(x => x == "spark");
		rig.Assets.Log.Should().Equal(["spark"], "its own setup showed it, so the server doesn't send it");
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void A_Server_Only_region_of_a_predicted_graph_runs_on_the_server_alone_and_every_packet_agrees()
	{
		var rig = new Rig(NetworkConditions.Good);
		rig.JoinWithPlayer();
		long corrections = rig.Mirror.Corrections;

		rig.Press("spark");
		rig.Idle(60);

		rig.Assets.Log.Should().Equal("spark");
		rig.ServerAssets.Log.Should().Equal("spark", "summon", "glow on Link", "glow off");
		rig.Mirror.Corrections.Should().Be(corrections, "the checksum leaves the region out");
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void A_checksum_the_server_cannot_take_costs_only_that_check_and_the_send_goes_out()
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		rig.Press("dash");

		for (int i = 0; i < 30 && !rig.ServerPlayer.Tags.AllTags.HasTag(rig.ServerAssets.Tag("state.dashing")); i++)
		{
			rig.Idle(1);
		}

		long corrections = rig.Mirror.Corrections;
		long failing = rig.Server.Clock.Tick + 10;
		rig.ServerPlayer.EffectsManager.ApplyEffect(new Effect(rig.ServerAssets.Hurt, new EffectOwnership(null, null)));
		rig.ServerAssets.FailsCapture = true;

		Action send = () => rig.Server.Replication!.Send(failing);

		send.Should().Throw<InvalidOperationException>();
		rig.ServerAssets.FailsCapture = false;
		rig.Idle(8);

		rig.Mirror.LastServerTick.Should().Be(failing, "the send went out, without the check");
		rig.Mirror.Corrections.Should().Be(corrections, "a packet without the check checks nothing");

		rig.Idle(30);

		player.Attributes[Health].BaseValue
			.Should().Be(80, "the entity's state went with that send, and isn't sent again");
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void A_run_the_server_starts_for_a_tag_the_owner_hears_of_later_is_taken_in_whole()
	{
		var rig = new Rig(NetworkConditions.Good);
		rig.JoinWithPlayer();
		long corrections = rig.Mirror.Corrections;

		rig.ServerPlayer.EffectsManager.ApplyEffect(
			new Effect(rig.ServerAssets.Alarm, new EffectOwnership(null, null)));
		rig.Idle(50);

		rig.ServerAssets.Log.Should().Equal("glow on Link", "glow off");
		rig.Assets.Log.Should().Equal("glow on Link", "glow shown", "glow off", "glow hidden");
		rig.Mirror.Corrections.Should().Be(corrections + 1, "taking the run in is the one correction");
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void An_ability_the_server_ran_for_a_tag_from_elsewhere_is_not_started_by_the_owner_later()
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();

		rig.ServerPlayer.EffectsManager.ApplyEffect(new Effect(rig.ServerAssets.Call, new EffectOwnership(null, null)));
		rig.Idle(15);

		player.Tags.AllTags.HasTag(rig.Assets.Tag("state.called")).Should().BeTrue();
		rig.ServerAssets.Log.Should().Equal("spark");
		string[] heard = [.. rig.Assets.Log];
		long corrections = rig.Mirror.Corrections;

		// The dash changes the owner's tags in its own tick.
		rig.Press("dash");
		rig.Idle(10);

		rig.ServerAssets.Log.Should().Equal("spark");
		rig.Assets.Log.Should().Equal(heard);
		rig.Mirror.Corrections.Should().Be(corrections);
	}

	[Theory]
	[Trait("Networking", "Prediction")]
	[InlineData(true)]
	[InlineData(false)]
	public void A_tag_the_server_could_not_answer_yet_is_answered_by_both_in_the_same_tick(bool hearsOfTheEffect)
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		Func<int> served = CountAnswers(rig.ServerPlayer, rig.ServerAssets);
		Func<int> predicted = CountAnswers(player, rig.Assets);

		// The block and the tag land between the same two ticks.
		Apply(rig, rig.ServerAssets.Hush);
		Apply(rig, hearsOfTheEffect ? rig.ServerAssets.Shout : rig.ServerAssets.Call);
		rig.Idle(40);

		served().Should().Be(0);
		predicted().Should().Be(0);
		long corrections = rig.Mirror.Corrections;

		// The block is over, and the dash changes the tags in the entity's own tick.
		rig.Press("dash");
		rig.Idle(10);

		served().Should().Be(1);
		predicted().Should().Be(1);
		rig.Mirror.Corrections.Should().Be(corrections, "the owner started it in the tick the server did");
	}

	[Theory]
	[Trait("Networking", "Prediction")]
	[InlineData(true)]
	[InlineData(false)]
	public void A_tag_the_server_answered_is_not_answered_by_an_owner_that_was_blocked_as_it_heard(
		bool hearsOfTheEffect)
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		Func<int> served = CountAnswers(rig.ServerPlayer, rig.ServerAssets);

		Apply(rig, hearsOfTheEffect ? rig.ServerAssets.Shout : rig.ServerAssets.Call);
		Apply(rig, rig.ServerAssets.Hush);
		rig.Idle(40);

		served().Should().Be(1);
		Func<int> predicted = CountAnswers(player, rig.Assets);
		long corrections = rig.Mirror.Corrections;

		rig.Press("dash");
		rig.Idle(10);

		served().Should().Be(1);
		predicted().Should().Be(0);
		rig.Mirror.Corrections.Should().Be(corrections);
	}

	[Theory]
	[Trait("Networking", "Prediction")]
	[InlineData(0)]
	[InlineData(17)]
	public void An_owner_that_lost_many_changes_answers_the_tag_the_server_did(int changesSince)
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		Func<int> served = CountAnswers(rig.ServerPlayer, rig.ServerAssets);
		Func<int> predicted = CountAnswers(player, rig.Assets);

		// None of this reaches the owner until it's over: the ability waits for the block to end, and the dash has it
		// answer. Then more abilities wait, one more each tick.
		rig.LosesServerPackets = true;
		Apply(rig, rig.ServerAssets.Hush);
		Apply(rig, rig.ServerAssets.Shout);
		rig.Idle(31);
		rig.Press("dash");
		rig.Idle(8);
		served().Should().Be(1);
		Apply(rig, rig.ServerAssets.Hush);

		for (int i = 0; i < changesSince; i++)
		{
			GrantWaiting(rig, i);
			rig.Idle(1);
		}

		rig.LosesServerPackets = false;
		rig.Idle(10);

		predicted().Should().Be(1);
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void An_ability_that_waits_for_its_tag_on_the_server_alone_is_put_right()
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();

		Apply(rig, rig.ServerAssets.Call);
		rig.Idle(10);
		Apply(rig, rig.ServerAssets.Hush);
		rig.Idle(8);

		Func<int> served = CountAnswers(rig.ServerPlayer, rig.ServerAssets);
		Func<int> predicted = CountAnswers(player, rig.Assets);
		long corrections = rig.Mirror.Corrections;

		// Granted anew, it has the tag to answer again, and the block keeps it from doing so.
		GrantAnswerAnew(rig);
		rig.Idle(10);

		rig.Mirror.Corrections.Should().Be(corrections + 1, "nothing else about the entity differs");

		// The block is over there and here, and the tag goes on.
		rig.Idle(20);
		corrections = rig.Mirror.Corrections;
		rig.Press("dash");
		rig.Idle(10);

		served().Should().Be(1);
		predicted().Should().Be(1);
		rig.Mirror.Corrections.Should().Be(corrections);
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void A_tag_the_server_answered_ticks_after_it_came_is_answered_in_that_tick_by_the_owner()
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		Func<int> served = CountAnswers(rig.ServerPlayer, rig.ServerAssets);
		Func<int> predicted = CountAnswers(player, rig.Assets);

		// One packet tells the owner of the tag, the block, the end of the block and the tick after its dash.
		rig.Server.Replication!.SendInterval = 1000;
		Apply(rig, rig.ServerAssets.Hush);
		Apply(rig, rig.ServerAssets.Shout);
		rig.Idle(32);
		rig.Press("dash");

		for (int i = 0; i < 30 && served() == 0; i++)
		{
			rig.Idle(1);
		}

		served().Should().Be(1);
		predicted().Should().Be(0, "the owner never heard of the tag");
		rig.Server.Replication.SendInterval = ReplicationServer.DefaultSendInterval;
		rig.Idle(20);

		served().Should().Be(1);
		predicted().Should().Be(1);
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void The_owner_hears_nothing_of_an_ability_the_registry_does_not_list()
	{
		(long Bytes, long Corrections) waiting = GrantHidden(assets => new AbilityData(
			"Hidden",
			abilityTags: new TagContainer(assets.Tags, [assets.Tag("ability.answer")]),
			abilityTriggerData: AbilityTriggerData.ForTagPresent(assets.Tag("state.called"))));
		(long Bytes, long Corrections) idle = GrantHidden(_ => new AbilityData("Hidden"));

		idle.Corrections.Should().BeLessThanOrEqualTo(1, "only taking the effects in may need one");
		waiting.Should().Be(idle);
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void An_ability_granted_by_an_entity_the_owner_does_not_have_waits_for_its_tag_too()
	{
		var rig = new Rig(NetworkConditions.Good);
		rig.JoinWithPlayer();
		Player gone = rig.AddDummy();
		rig.Server.Replication!.Unregister(gone);
		rig.Idle(10);
		Lend(rig, rig.ServerAssets.Loan, gone);
		Apply(rig, rig.ServerAssets.Hush);
		Apply(rig, rig.ServerAssets.Shout);
		rig.Idle(12);

		long corrections = rig.Mirror.Corrections;
		rig.Idle(12);

		rig.Mirror.Corrections.Should().Be(corrections, "the owner knows both of its answers wait");
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void An_ability_granted_anew_and_answered_between_sends_is_answered_by_the_owner_too()
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		Apply(rig, rig.ServerAssets.Shout);
		rig.Idle(10);
		Func<int> served = CountAnswers(rig.ServerPlayer, rig.ServerAssets);
		Func<int> predicted = CountAnswers(player, rig.Assets);

		// One packet tells the owner that the ability waited, and of the tick after its dash that answered it.
		rig.Server.Replication!.SendInterval = 1000;
		GrantAnswerAnew(rig);
		rig.Press("dash");

		for (int i = 0; i < 30 && served() == 0; i++)
		{
			rig.Idle(1);
		}

		served().Should().Be(1);
		predicted().Should().Be(0, "the owner never heard that it waits again");
		long corrections = rig.Mirror.Corrections;
		rig.Server.Replication.SendInterval = ReplicationServer.DefaultSendInterval;
		rig.Idle(20);

		served().Should().Be(1);
		predicted().Should().Be(1);
		rig.Mirror.Corrections.Should().Be(corrections + 1);
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void An_ability_without_a_source_does_not_wait_for_one_the_owner_has_from_another_source()
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();

		// Both grant it at the same tick, which the owner gets to first.
		player.Abilities.GrantAbilityPermanently(rig.Assets.Answer, 1, LevelComparison.None, null);
		long granted = rig.Client.Clock.Tick;

		while (rig.Server.Clock.Tick <= granted)
		{
			rig.Idle(1);
		}

		rig.ServerPlayer.Abilities.GrantAbilityPermanently(rig.ServerAssets.Answer, 1, LevelComparison.None, null);
		Apply(rig, rig.ServerAssets.Shout);
		rig.Idle(10);
		long corrections = rig.Mirror.Corrections;

		GrantAnswerAnew(rig);
		rig.Idle(12);

		rig.Mirror.Corrections.Should().Be(corrections + 1, "only the one granted anew waits");
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void An_ability_taken_away_since_does_not_make_another_one_seem_to_wait()
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();

		OnBoth((abilities, assets, _) =>
			abilities.GrantAbilityPermanently(assets.Answer, 1, LevelComparison.None, null));
		Apply(rig, rig.ServerAssets.Shout);
		rig.Idle(10);
		long corrections = rig.Mirror.Corrections;

		// One packet tells the owner of both changes, with the one that waited gone on both machines.
		rig.Server.Replication!.SendInterval = 1000;
		OnBoth(GrantAnswerAnew);
		OnBoth(RevokeAnswer);
		rig.Server.Replication.SendInterval = ReplicationServer.DefaultSendInterval;
		rig.Idle(12);

		rig.Mirror.Corrections.Should().Be(corrections, "both machines had the same one wait");

		// Has both do it at the same tick, which the owner gets to first.
		void OnBoth(Action<EntityAbilities, Assets, Player> change)
		{
			change(player.Abilities, rig.Assets, player);
			long changed = rig.Client.Clock.Tick;

			while (rig.Server.Clock.Tick <= changed)
			{
				rig.Idle(1);
			}

			change(rig.ServerPlayer.Abilities, rig.ServerAssets, rig.ServerPlayer);
		}
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void Granting_an_ability_that_waits_for_its_tag_does_not_make_its_behavior()
	{
		var rig = new Rig(NetworkConditions.Good);
		rig.JoinWithPlayer();
		Apply(rig, rig.ServerAssets.Shout);
		EntityAbilities abilities = rig.ServerPlayer.Abilities;
		var broken = new AbilityData(
			"Broken",
			abilityTriggerData: AbilityTriggerData.ForTagPresent(rig.ServerAssets.Tag("state.called")),
			behaviorFactory: () => throw new InvalidOperationException("factory"));

		AbilityHandle handle = abilities.GrantAbilityPermanently(broken, 1, LevelComparison.None, null);

		EntitySimulation.RestoreSnapshot(rig.ServerPlayer, EntitySimulation.CaptureSnapshot(rig.ServerPlayer));
		abilities.ClearAbility(handle).Should().BeTrue();
		handle.IsValid.Should().BeFalse();
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void An_ability_without_a_source_does_not_answer_again_for_one_only_the_server_has()
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		Player gone = rig.AddDummy();
		rig.Server.Replication!.Unregister(gone);
		rig.Idle(10);

		// Both grant it at the same tick, which the owner gets to first, and it answers the tag.
		AbilityHandle answered = GrantOnBoth(rig, player, x => x.Answer);
		Apply(rig, rig.ServerAssets.Shout);
		rig.Idle(10);
		rig.ServerPlayer.Abilities.GrantAbilityPermanently(rig.ServerAssets.Answer, 1, LevelComparison.None, gone);
		rig.Idle(12);
		var started = new List<AbilityHandle>();
		player.Abilities.OnAbilityActivated += started.Add;

		rig.Press("dash");
		rig.Idle(12);

		player.Abilities.TryGetAbility(rig.Assets.Dash, out AbilityHandle? dash, player).Should().BeTrue();
		started.Should().HaveCount(2, "the other one has yet to answer").And.Contain(dash!).And.NotContain(answered);
	}

	[Theory]
	[Trait("Networking", "Prediction")]
	[InlineData(false)]
	[InlineData(true)]
	public void An_ability_from_a_spawn_the_server_has_yet_to_confirm_waits_for_its_tag_too(bool afterAnotherSpawn)
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		Player spawn = rig.AddDummy();
		Player another = rig.AddDummy();
		rig.Server.Replication!.Unregister(spawn);
		rig.Server.Replication.Unregister(another);
		rig.Idle(10);

		// The one without a source, or from another such spawn, answers the tag before the spawn grants its own.
		GrantOnBoth(
			afterAnotherSpawn ? new Player(rig.Assets, player.CuesManager) : null,
			afterAnotherSpawn ? another : null);
		Apply(rig, rig.ServerAssets.Shout);
		rig.Idle(10);
		AbilityHandle waits = GrantOnBoth(new Player(rig.Assets, player.CuesManager), spawn);
		rig.Idle(12);
		long corrections = rig.Mirror.Corrections;
		var started = new List<AbilityHandle>();
		player.Abilities.OnAbilityActivated += started.Add;

		rig.Press("dash");
		rig.Idle(12);

		player.Abilities.TryGetAbility(rig.Assets.Dash, out AbilityHandle? dash).Should().BeTrue();
		started.Should().Equal(dash!, waits);
		rig.Mirror.Corrections.Should().Be(corrections);

		// Has both grant it at the same tick, which the owner gets to first.
		AbilityHandle GrantOnBoth(Player? source, Player? serverSource)
		{
			AbilityHandle handle = player.Abilities.GrantAbilityPermanently(
				rig.Assets.Answer,
				1,
				LevelComparison.None,
				source);
			long granted = rig.Client.Clock.Tick;

			while (rig.Server.Clock.Tick <= granted)
			{
				rig.Idle(1);
			}

			rig.ServerPlayer.Abilities.GrantAbilityPermanently(
				rig.ServerAssets.Answer,
				1,
				LevelComparison.None,
				serverSource);
			return handle;
		}
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void An_ability_from_an_entity_the_owner_does_not_have_stays_apart_from_one_without_a_source()
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		Player gone = rig.AddDummy();
		rig.Server.Replication!.Unregister(gone);
		rig.Idle(10);

		// It answers the tag.
		GrantOnBoth(rig, player, x => x.Answer);
		Apply(rig, rig.ServerAssets.Shout);
		rig.Idle(10);

		Lend(rig, rig.ServerAssets.Loan, gone);
		rig.Idle(12);
		long corrections = rig.Mirror.Corrections;
		var started = new List<AbilityHandle>();
		player.Abilities.OnAbilityActivated += started.Add;

		rig.Press("dash");
		rig.Idle(12);

		player.Abilities.TryGetAbility(rig.Assets.Dash, out AbilityHandle? dash).Should().BeTrue();
		started.Should().Equal(dash!, Lent(player)[0]);
		rig.Mirror.Corrections.Should().Be(corrections, "both machines have the same abilities");
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void The_source_of_an_ability_an_effect_grants_is_whatever_the_client_has_of_it()
	{
		var rig = new Rig(NetworkConditions.Good);
		var relevancy = new SwitchedRelevancy();
		rig.Server.Replication!.Relevancy = relevancy;
		Player player = rig.JoinWithPlayer();
		Player source = rig.AddDummy();
		relevancy.Hidden = source;
		rig.Idle(10);
		Lend(rig, rig.ServerAssets.Loan, source);
		rig.Idle(8);
		int abilities = player.Abilities.GrantedAbilities.Count;

		relevancy.Hidden = null;
		rig.Idle(8);

		IForgeEntity mirrored = rig.Mirror.Entities.Single(x => x != player);
		player.Abilities.TryGetAbility(rig.Assets.Answer, out AbilityHandle? answer, mirrored).Should().BeTrue();
		answer.Should().Be(Lent(player)[0]);

		Lend(rig, rig.ServerAssets.Loan, source);
		rig.Idle(8);
		player.Abilities.GrantedAbilities.Should().HaveCount(abilities, "the source's first loan granted them");
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void A_run_the_server_starts_goes_to_the_ability_of_its_source()
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		Player gone = rig.AddDummy();
		rig.Server.Replication!.Unregister(gone);
		rig.Idle(10);
		Lend(rig, rig.ServerAssets.Loan, gone);
		rig.Idle(10);
		var started = new List<AbilityHandle>();
		player.Abilities.OnAbilityActivated += started.Add;

		Lent(rig.ServerPlayer)[1].TryActivate(out _).Should().BeTrue();
		rig.Idle(10);

		started.Should().Equal(Lent(player)[1]);
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void The_cooldown_of_an_ability_from_an_entity_the_owner_does_not_have_needs_no_correction()
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		Player gone = rig.AddDummy();
		rig.Server.Replication!.Unregister(gone);
		rig.Idle(10);
		Lend(rig, rig.ServerAssets.TiringLoan, gone);
		rig.Idle(12);
		long corrections = rig.Mirror.Corrections;

		rig.Press("right");
		rig.Idle(24);

		player.Tags.AllTags.HasTag(rig.Assets.Tag("state.slowed")).Should().BeTrue("its run committed the cooldown");
		rig.Mirror.Corrections.Should().Be(corrections, "both machines know the cooldown's source by the same id");
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void What_a_run_applies_for_an_entity_the_owner_does_not_have_needs_no_correction()
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		Player gone = rig.AddDummy();
		rig.Server.Replication!.Unregister(gone);
		rig.Idle(10);
		Lend(rig, rig.ServerAssets.KeepsakeLoan, gone);
		rig.Idle(12);
		long corrections = rig.Mirror.Corrections;

		rig.Press("right");
		rig.Idle(24);

		player.EffectsManager.GetActiveEffects().Count(x => rig.Assets.Ripples.Contains(x.Effect!.EffectData))
			.Should().Be(rig.Assets.Ripples.Length);
		rig.Mirror.Corrections.Should().Be(corrections, "both machines know the ability's source by the same id");
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void An_ability_a_run_grants_has_the_run_s_source_once_the_client_does()
	{
		var rig = new Rig(NetworkConditions.Good);
		var relevancy = new SwitchedRelevancy();
		rig.Server.Replication!.Relevancy = relevancy;
		Player player = rig.JoinWithPlayer();
		Player source = rig.AddDummy();
		relevancy.Hidden = source;
		rig.Idle(10);
		Lend(rig, rig.ServerAssets.KeepsakeLoan, source);
		rig.Idle(8);
		rig.Press("right");
		rig.Idle(12);

		relevancy.Hidden = null;
		rig.Idle(8);

		IForgeEntity mirrored = rig.Mirror.Entities.Single(x => x != player);
		player.Abilities.TryGetAbility(rig.Assets.Poise, out _, mirrored).Should().BeTrue();
		player.Abilities.TryGetAbility(rig.Assets.Trinket, out _, mirrored).Should().BeTrue();
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void A_run_finds_the_ability_of_a_source_the_owner_does_not_have()
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		Player gone = rig.AddDummy();
		rig.Server.Replication!.Unregister(gone);
		rig.Idle(10);
		AbilityHandle other = GrantOnBoth(rig, player, x => x.Trinket);
		Lend(rig, rig.ServerAssets.KeepsakeLoan, gone);
		rig.Idle(12);
		var started = new List<AbilityHandle>();
		player.Abilities.OnAbilityActivated += started.Add;

		rig.Press("right");
		rig.Idle(12);

		started.Should().HaveCount(3, "the loan's two abilities start, and the trinket one of them grants");
		started.Should().NotContain(other, "nobody asked for the one without a source");
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void An_effect_predicted_from_another_source_gives_way_to_the_server_s()
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		rig.AddDummy();
		Player gone = rig.AddDummy();
		rig.Server.Replication!.Unregister(gone);
		rig.Idle(10);
		IForgeEntity mirrored = rig.Mirror.Entities.Single(x => x != player);
		EchoOnBoth(
			rig,
			player,
			x => x.EffectsManager.ApplyEffect(new Effect(rig.Assets.Bequest, new EffectOwnership(mirrored, mirrored))),
			x => x.EffectsManager.ApplyEffect(new Effect(rig.ServerAssets.Bequest, new EffectOwnership(gone, gone))));
		var started = new List<AbilityHandle>();
		player.Abilities.OnAbilityActivated += started.Add;
		long corrections = rig.Mirror.Corrections;

		rig.ServerPlayer.Abilities.TryGetAbility(rig.ServerAssets.Trinket, out AbilityHandle? trinket, gone);
		trinket!.TryActivate(out _).Should().BeTrue();
		rig.Idle(10);

		player.EffectsManager.GetActiveEffects().Count(x => x.Effect!.EffectData == rig.Assets.Bequest).Should().Be(1);
		player.Abilities.TryGetAbility(rig.Assets.Trinket, out _, mirrored).Should().BeFalse();
		started.Should().ContainSingle("the server starts the ability of the source it named");
		rig.Mirror.Corrections.Should().Be(corrections + 1, "one takes the run in, and nothing is left to settle");
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void A_run_started_in_the_tick_that_granted_its_ability_starts_here_too()
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		rig.AddDummy();
		Player gone = rig.AddDummy();
		rig.Server.Replication!.Unregister(gone);
		rig.Idle(10);
		IForgeEntity mirrored = rig.Mirror.Entities.Single(x => x != player);
		var activated = new List<AbilityHandle>();
		player.Abilities.OnAbilityActivated += activated.Add;

		EchoOnBoth(
			rig,
			player,
			x => x.EffectsManager.ApplyEffect(
				new Effect(rig.Assets.Bequest, new EffectOwnership(mirrored, mirrored))),
			x =>
			{
				x.EffectsManager.ApplyEffect(new Effect(rig.ServerAssets.Bequest, new EffectOwnership(gone, gone)));
				Run(rig, rig.ServerAssets.Trinket, gone);
			});

		activated.Distinct().Should().HaveCount(2, "the echo ran, and the trinket after it");
		rig.Mirror.Corrections.Should().Be(1, "one brings both the ability and its run");
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void An_effect_handed_to_the_server_s_source_grants_the_ability_of_that_source()
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		rig.AddDummy();
		Player gone = rig.AddDummy();
		rig.Server.Replication!.Unregister(gone);
		rig.Idle(10);
		IForgeEntity mirrored = rig.Mirror.Entities.Single(x => x != player);
		EchoOnBoth(
			rig,
			player,
			x => x.EffectsManager.ApplyEffect(
				new Effect(rig.Assets.Heirloom, new EffectOwnership(mirrored, mirrored))),
			x => x.EffectsManager.ApplyEffect(
				new Effect(rig.ServerAssets.Heirloom, new EffectOwnership(gone, gone))));
		var started = new List<AbilityHandle>();
		player.Abilities.OnAbilityActivated += started.Add;
		long corrections = rig.Mirror.Corrections;

		Run(rig, rig.ServerAssets.Trinket, gone);
		rig.Idle(10);

		started.Should().ContainSingle("the server starts the ability of the source it named");
		player.Abilities.TryGetAbility(rig.Assets.Trinket, out _, mirrored).Should().BeFalse();
		rig.Mirror.Corrections.Should().Be(corrections + 1, "one takes the run in, and nothing is left to settle");
	}

	[Theory]
	[Trait("Networking", "Prediction")]
	[InlineData(false)]
	[InlineData(true)]
	public void A_run_the_server_s_effect_starts_as_it_lands_is_here_though_a_wrong_one_blocked_it(bool isFromOutside)
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		rig.AddDummy();
		Player gone = rig.AddDummy();
		rig.Server.Replication!.Unregister(gone);
		rig.Idle(10);
		IForgeEntity mirrored = rig.Mirror.Entities.Single(x => x != player);
		ActiveEffectHandle? outside = isFromOutside
			? rig.ServerPlayer.EffectsManager.ApplyEffect(
				new Effect(rig.ServerAssets.Shrine, new EffectOwnership(null, null)))
			: null;
		rig.Idle(20);

		EchoOnBoth(
			rig,
			player,
			x =>
			{
				if (!isFromOutside)
				{
					x.EffectsManager.ApplyEffect(
						new Effect(rig.Assets.Shrine, new EffectOwnership(mirrored, mirrored)));
				}
			},
			x =>
			{
				if (outside is not null)
				{
					x.EffectsManager.RemoveEffect(outside, forceRemoval: true);
				}

				x.EffectsManager.ApplyEffect(new Effect(rig.ServerAssets.Shrine, new EffectOwnership(gone, gone)));
			});

		rig.ServerPlayer.Abilities.GrantedAbilities.Should().ContainSingle(x => x.IsActive);
		player.Abilities.GrantedAbilities.Should().ContainSingle(x => x.IsActive);
	}

	[Theory]
	[Trait("Networking", "Prediction")]
	[InlineData(false)]
	[InlineData(true)]
	public void An_effect_stays_when_its_source_can_still_be_the_server_s(bool isHandedOver)
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		rig.AddDummy();
		Player gone = rig.AddDummy();
		rig.Server.Replication!.Unregister(gone);
		rig.Idle(10);

		// Either a stack handed it over on the server, or its source here has no id yet.
		IForgeEntity source = isHandedOver
			? rig.Mirror.Entities.Single(x => x != player)
			: new Player(rig.Assets, player.CuesManager);
		ActiveEffectHandle? predicted = null;
		EchoOnBoth(
			rig,
			player,
			x => predicted ??= x.EffectsManager.ApplyEffect(new Effect(
				isHandedOver ? rig.Assets.Mantle : rig.Assets.Bequest,
				new EffectOwnership(source, source))),
			x => x.EffectsManager.ApplyEffect(new Effect(
				isHandedOver ? rig.ServerAssets.Mantle : rig.ServerAssets.Bequest,
				new EffectOwnership(gone, gone))));

		rig.Mirror.Corrections.Should().Be(1);
		predicted!.IsValid.Should().BeTrue();
		player.EffectsManager.GetActiveEffects().Count(x => x.Effect!.EffectData == predicted.Effect!.EffectData)
			.Should().Be(1);
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void An_effect_keeps_its_source_that_is_not_networked_through_a_correction()
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		Player gone = rig.AddDummy();
		rig.Server.Replication!.Unregister(gone);
		rig.Idle(10);
		var trap = new Player(rig.Assets, player.CuesManager);
		var serverTrap = new Player(rig.ServerAssets, rig.ServerCues);

		// The server applies one more before it, from an entity this client doesn't have.
		EchoOnBoth(
			rig,
			player,
			x => x.EffectsManager.ApplyEffect(new Effect(rig.Assets.Bequest, new EffectOwnership(trap, trap))),
			x =>
			{
				x.EffectsManager.ApplyEffect(new Effect(rig.ServerAssets.Bequest, new EffectOwnership(gone, gone)));
				x.EffectsManager.ApplyEffect(
					new Effect(rig.ServerAssets.Bequest, new EffectOwnership(serverTrap, serverTrap)));
			});

		rig.Mirror.Corrections.Should().Be(1);
		player.EffectsManager.GetActiveEffects().Where(x => x.Effect!.EffectData == rig.Assets.Bequest)
			.Select(x => x.Effect!.Ownership.Source)
			.Should().BeEquivalentTo(new IForgeEntity?[] { trap, null });
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void An_effect_only_its_owner_stacks_gives_way_in_one_correction()
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		rig.AddDummy();
		Player gone = rig.AddDummy();
		rig.Server.Replication!.Unregister(gone);
		rig.Idle(10);
		IForgeEntity mirrored = rig.Mirror.Entities.Single(x => x != player);

		EchoOnBoth(
			rig,
			player,
			x => x.EffectsManager.ApplyEffect(new Effect(rig.Assets.Feud, new EffectOwnership(mirrored, mirrored))),
			x => x.EffectsManager.ApplyEffect(new Effect(rig.ServerAssets.Feud, new EffectOwnership(gone, gone))));

		rig.Mirror.Corrections.Should().Be(1);
		player.EffectsManager.GetActiveEffects().Single(x => x.Effect!.EffectData == rig.Assets.Feud)
			.Effect!.Ownership.Source.Should().BeNull("the client doesn't have the one the server says");
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void An_effect_that_ends_as_another_is_taken_in_leaves_nothing_behind()
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		int speed = player.Attributes[Speed].CurrentValue;

		// The client misses the one that takes slows away, which the server applies first.
		EchoOnBoth(
			rig,
			player,
			x => x.EffectsManager.ApplyEffect(new Effect(rig.Assets.Slow, new EffectOwnership(x, x))),
			x =>
			{
				x.EffectsManager.ApplyEffect(new Effect(rig.ServerAssets.Cleanse, new EffectOwnership(x, x)));
				x.EffectsManager.ApplyEffect(new Effect(rig.ServerAssets.Slow, new EffectOwnership(x, x), 2));
			});

		rig.Mirror.Corrections.Should().Be(1);
		player.Attributes[Speed].CurrentValue.Should().Be(speed - 50);
		rig.Idle(60);
		player.Attributes[Speed].CurrentValue.Should().Be(speed);
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void An_effect_taken_in_does_not_stack_on_one_that_goes()
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		Player first = rig.AddDummy();
		rig.AddDummy();
		IForgeEntity mirrored = rig.Mirror.Entities.Single(x => x.NetworkId == first.NetworkId);
		IForgeEntity other = rig.Mirror.Entities.Single(x => x != player && x != mirrored);
		ActiveEffectHandle going = rig.ServerPlayer.EffectsManager
			.ApplyEffect(new Effect(rig.ServerAssets.Grudge, new EffectOwnership(first, first)))!;
		rig.Idle(8);
		long corrections = rig.Mirror.Corrections;

		EchoOnBoth(
			rig,
			player,
			x => x.EffectsManager.ApplyEffect(new Effect(rig.Assets.Grudge, new EffectOwnership(other, other))),
			x =>
			{
				x.EffectsManager.RemoveEffect(going);
				x.EffectsManager.ApplyEffect(new Effect(rig.ServerAssets.Grudge, new EffectOwnership(first, first)));
			});

		player.EffectsManager.GetActiveEffects().Single(x => x.Effect!.EffectData == rig.Assets.Grudge)
			.Effect!.Ownership.Source.Should().Be(mirrored);
		rig.Mirror.Corrections.Should().Be(corrections + 1);
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void An_effect_taken_in_does_not_stack_on_one_that_is_another_of_the_server_s()
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		Player dummy = rig.AddDummy();
		rig.Idle(10);

		// The client misses the first one, which would stack with the one it has at the wrong level.
		EchoOnBoth(
			rig,
			player,
			x => x.EffectsManager.ApplyEffect(new Effect(rig.Assets.Feud, new EffectOwnership(x, x))),
			x =>
			{
				x.EffectsManager.ApplyEffect(new Effect(rig.ServerAssets.Feud, new EffectOwnership(dummy, dummy)));
				x.EffectsManager.ApplyEffect(new Effect(rig.ServerAssets.Feud, new EffectOwnership(x, x), 2));
			});

		player.EffectsManager.GetActiveEffects().Where(x => x.Effect!.EffectData == rig.Assets.Feud)
			.Select(x => x.Effect!.Level).Should().BeEquivalentTo([1, 2]);
		rig.Mirror.Corrections.Should().Be(1);
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void An_effect_taken_in_is_not_kept_out_by_one_the_server_does_not_have()
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();

		EchoOnBoth(
			rig,
			player,
			x => x.EffectsManager.ApplyEffect(new Effect(rig.Assets.Slow, new EffectOwnership(x, x))),
			x => x.EffectsManager.ApplyEffect(new Effect(rig.ServerAssets.Hurry, new EffectOwnership(x, x))));

		player.EffectsManager.GetActiveEffects().Select(x => x.Effect!.EffectData).Should().Equal(rig.Assets.Hurry);
		rig.Mirror.Corrections.Should().Be(1);
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void An_effect_follows_the_attributes_of_its_source_as_they_change()
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		Player source = rig.AddDummy();
		Lend(rig, rig.ServerAssets.Rally, source);
		rig.Idle(8);
		long corrections = rig.Mirror.Corrections;

		source.EffectsManager.ApplyEffect(new Effect(rig.ServerAssets.Hurt, new EffectOwnership(null, null)));
		rig.Idle(30);

		player.Attributes[Morale].CurrentValue.Should().Be(80);
		rig.Mirror.Corrections.Should().Be(corrections + 1, "the client can't foresee the change");
	}

	[Theory]
	[Trait("Networking", "Prediction")]
	[InlineData(false, false)]
	[InlineData(false, true)]
	[InlineData(true, false)]
	public void An_effect_follows_the_attributes_of_a_source_that_leaves_and_returns(bool isOwn, bool changesAway)
	{
		int returnsWith = changesAway ? 80 : 90;
		var rig = new Rig(NetworkConditions.Good);
		var relevancy = new SwitchedRelevancy();
		rig.Server.Replication!.Relevancy = relevancy;
		Player player = rig.JoinWithPlayer();
		Player source = rig.AddDummy();
		var followed = new List<(IForgeEntity? Source, int Morale)>();
		rig.Assets.Followed = x => followed.Add((x, player.Attributes[Morale].CurrentValue));

		if (isOwn)
		{
			IForgeEntity mirrored = rig.Mirror.Entities.Single(x => x != player);
			EchoOnBoth(
				rig,
				player,
				x => Rally(x, rig.Assets, mirrored),
				x => Rally(x, rig.ServerAssets, source));
		}
		else
		{
			Lend(rig, rig.ServerAssets.Rally, source);
			rig.Idle(8);
		}

		player.Attributes[Morale].CurrentValue.Should().Be(90);
		long corrections = rig.Mirror.Corrections;

		relevancy.Hidden = source;
		rig.Idle(12);
		player.Attributes[Morale].CurrentValue.Should().Be(90, "it keeps what it last read");
		rig.Mirror.Corrections.Should().Be(corrections);

		if (changesAway)
		{
			source.EffectsManager.ApplyEffect(new Effect(rig.ServerAssets.Hurt, new EffectOwnership(null, null)));
		}

		relevancy.Hidden = null;

		while (rig.Mirror.Entities.Count == 1)
		{
			rig.Idle(1);
		}

		IForgeEntity returned = rig.Mirror.Entities.Single(x => x != player);
		followed[0].Should().Be((null, 90));
		followed[1].Should().Be((returned, returnsWith), "it reads the source as it returns");

		// Taking the slow in rolls back to a tick that didn't have the source yet.
		Apply(rig, rig.ServerAssets.Slow);

		rig.Idle(12);
		player.Attributes[Morale].CurrentValue.Should().Be(returnsWith);
		var heard = new List<int>();
		returned.Attributes[Health].OnValueChanged += (_, _) => heard.Add(player.Attributes[Morale].CurrentValue);

		source.EffectsManager.ApplyEffect(new Effect(rig.ServerAssets.Hurt, new EffectOwnership(null, null)));
		rig.Idle(12);
		player.Attributes[Morale].CurrentValue.Should().Be(returnsWith - 10);
		heard.Should().Equal([returnsWith - 10], "it hears of the change before a correction");
		corrections = rig.Mirror.Corrections;
		rig.Idle(30);
		rig.Mirror.Corrections.Should().Be(corrections);

		static void Rally(Player target, Assets assets, IForgeEntity from)
		{
			target.EffectsManager.ApplyEffect(new Effect(assets.Rally, new EffectOwnership(from, from)));
		}
	}

	[Theory]
	[Trait("Networking", "Prediction")]
	[InlineData("attribute")]
	[InlineData("snapshot")]
	[InlineData("calculator")]
	[InlineData("execution")]
	[InlineData("base")]
	[InlineData("channel")]
	public void An_effect_evaluated_again_keeps_what_it_read_of_a_source_that_left(string reads)
	{
		var rig = new Rig(NetworkConditions.Good);
		var relevancy = new SwitchedRelevancy();
		rig.Server.Replication!.Relevancy = relevancy;
		Player player = rig.JoinWithPlayer();
		Player source = rig.AddDummy();
		rig.Idle(8);
		IForgeEntity mirrored = rig.Mirror.Entities.Single(x => x != player);
		EffectData cheer = Cheer(reads);
		var here = new Effect(cheer, new EffectOwnership(mirrored, mirrored));
		var there = new Effect(cheer, new EffectOwnership(source, source));
		EchoOnBoth(rig, player, x => x.EffectsManager.ApplyEffect(here), x => x.EffectsManager.ApplyEffect(there));
		player.Attributes[Morale].CurrentValue.Should().Be(90);
		relevancy.Hidden = source;
		rig.Idle(12);
		long corrections = rig.Mirror.Corrections;

		rig.Assets.OnEcho = _ => here.LevelUp();
		rig.ServerAssets.OnEcho = _ => there.LevelUp();
		rig.Press("right");
		rig.Idle(24);

		rig.ServerPlayer.Attributes[Morale].CurrentValue.Should().Be(90);
		player.Attributes[Morale].CurrentValue.Should().Be(90);
		rig.Mirror.Corrections.Should().Be(corrections);
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void A_cooldown_that_follows_its_source_can_take_another_ability_away()
	{
		var rig = new Rig(NetworkConditions.Good);
		var relevancy = new SwitchedRelevancy();
		rig.Server.Replication!.Relevancy = relevancy;
		Player player = rig.JoinWithPlayer();
		Player source = rig.AddDummy();
		relevancy.Hidden = source;
		rig.Idle(10);
		AbilityHandle trinket = GrantOnBoth(rig, player, x => x.Trinket);
		Lend(rig, rig.ServerAssets.TiringLoan, source);
		rig.Idle(12);
		rig.Press("right");
		rig.Idle(24);
		trinket.IsValid.Should().BeTrue();
		player.EffectsManager.OnActiveEffectChanged += _ =>
		{
			if (trinket.IsValid)
			{
				player.Abilities.RevokeAbility(trinket, AbilityDeactivationPolicy.CancelImmediately);
			}
		};

		relevancy.Hidden = null;
		rig.Idle(8);

		trinket.IsValid.Should().BeFalse("the cooldown followed the source and took it away");
		IForgeEntity mirrored = rig.Mirror.Entities.Single(x => x != player);
		player.EffectsManager.GetActiveEffects().Single(x => x.Effect!.EffectData == rig.Assets.TiringLoan)
			.Effect!.Ownership.Source.Should().Be(mirrored, "the rest follows it too");
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void Every_component_hears_of_a_source_that_leaves_when_one_throws()
	{
		var rig = new Rig(NetworkConditions.Good);
		var relevancy = new SwitchedRelevancy();
		rig.Server.Replication!.Relevancy = relevancy;
		Player player = rig.JoinWithPlayer();
		Player source = rig.AddDummy();
		rig.Idle(8);
		IForgeEntity mirrored = rig.Mirror.Entities.Single(x => x != player);
		var following = new EffectData(
			"Following",
			new DurationData(DurationType.Infinite),
			effectComponents: [new FollowingComponent(rig.Assets), new FollowingComponent(rig.Assets)]);
		var here = new Effect(following, new EffectOwnership(mirrored, mirrored));
		var there = new Effect(following, new EffectOwnership(source, source));
		EchoOnBoth(
			rig,
			player,
			x =>
			{
				x.EffectsManager.ApplyEffect(here);
				x.EffectsManager.ApplyEffect(here);
			},
			x =>
			{
				x.EffectsManager.ApplyEffect(there);
				x.EffectsManager.ApplyEffect(there);
			});
		var followed = new List<IForgeEntity?>();
		rig.Assets.Followed = x =>
		{
			followed.Add(x);

			if (followed.Count == 1)
			{
				throw new InvalidOperationException("the first one fails");
			}
		};

		relevancy.Hidden = source;
		rig.Invoking(x => x.Idle(12)).Should().Throw<InvalidOperationException>().WithMessage("the first one fails");
		rig.Idle(12);

		followed.Should().Equal(null, null, null, null);
		rig.Mirror.Corrections.Should().Be(0);
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void An_effect_goes_on_with_a_source_that_returns_though_a_handler_throws()
	{
		var rig = new Rig(NetworkConditions.Good);
		var relevancy = new SwitchedRelevancy();
		rig.Server.Replication!.Relevancy = relevancy;
		Player player = rig.JoinWithPlayer();
		Player source = rig.AddDummy();
		Lend(rig, rig.ServerAssets.Rally, source);
		rig.Idle(8);
		relevancy.Hidden = source;
		rig.Idle(12);
		var followed = new List<IForgeEntity?>();
		rig.Assets.Followed = followed.Add;
		bool throws = true;
		player.EffectsManager.OnActiveEffectChanged += _ =>
		{
			if (throws)
			{
				throws = false;
				throw new InvalidOperationException("the handler fails");
			}
		};

		relevancy.Hidden = null;
		rig.Invoking(x => x.Idle(12)).Should().Throw<InvalidOperationException>().WithMessage("the handler fails");
		source.EffectsManager.ApplyEffect(new Effect(rig.ServerAssets.Hurt, new EffectOwnership(null, null)));
		rig.Idle(30);

		followed.Should().NotBeEmpty().And.NotContainNulls();
		player.Attributes[Morale].CurrentValue.Should().Be(80);
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void A_correction_goes_on_when_a_handler_throws_as_an_effect_reads_its_source_again()
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		Player source = rig.AddDummy();
		Lend(rig, rig.ServerAssets.Rally, source);
		rig.Idle(8);
		int changes = 0;
		player.EffectsManager.OnActiveEffectChanged += _ =>
		{
			// The first is the source's change itself, and the second the rollback to before it.
			if (++changes == 2)
			{
				throw new InvalidOperationException("the handler fails");
			}
		};

		source.EffectsManager.ApplyEffect(new Effect(rig.ServerAssets.Hurt, new EffectOwnership(null, null)));
		Apply(rig, rig.ServerAssets.Slow);
		rig.Invoking(x => x.Idle(12)).Should().Throw<InvalidOperationException>().WithMessage("the handler fails");

		player.EffectsManager.GetActiveEffects().Select(x => x.Effect!.EffectData)
			.Should().Equal(rig.Assets.Rally, rig.Assets.Slow);
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void A_correction_puts_everything_right_when_a_handler_throws_as_an_effect_changes()
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		Player source = rig.AddDummy();
		Lend(rig, rig.ServerAssets.Mantle, source);
		Lend(rig, rig.ServerAssets.Feud, source);
		rig.Idle(12);
		long corrections = rig.Mirror.Corrections;
		int announced = 0;
		bool fails = true;
		rig.Mirror.Corrected += _ => announced++;
		player.EffectsManager.OnActiveEffectChanged += _ =>
		{
			if (fails)
			{
				fails = false;
				throw new InvalidOperationException("the handler fails");
			}
		};

		Lend(rig, rig.ServerAssets.Mantle, source);
		Lend(rig, rig.ServerAssets.Feud, source);
		Apply(rig, rig.ServerAssets.Slow);
		long newest = 0;
		Action correct = () =>
		{
			for (int i = 0; i < 12; i++)
			{
				newest = EntitySimulation.TickOf(player);
				rig.Idle(1);
			}
		};

		correct.Should().Throw<InvalidOperationException>().WithMessage("the handler fails");
		player.EffectsManager.GetActiveEffects().Select(x => (x.Effect!.EffectData, x.StackCount))
			.Should().Equal((rig.Assets.Mantle, 2), (rig.Assets.Feud, 2), (rig.Assets.Slow, 1));
		EntitySimulation.TickOf(player).Should().Be(newest, "the ticks since ran again");
		announced.Should().Be(1);
		rig.Idle(24);
		rig.Mirror.Corrections.Should().Be(corrections + 1, "nothing was left to put right");
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void A_correction_grants_everything_when_a_handler_throws_at_each_grant()
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		Player server = rig.ServerPlayer;
		rig.Idle(12);
		long corrections = rig.Mirror.Corrections;
		int throws = 0;
		player.Abilities.OnAbilityGranted += _ =>
		{
			throws++;
			throw new InvalidOperationException("the handler fails");
		};

		server.Abilities.GrantAbilityPermanently(rig.ServerAssets.Echo, 1, LevelComparison.None, server);
		server.Abilities.GrantAbilityPermanently(rig.ServerAssets.Vigil, 2, LevelComparison.None, server);
		rig.Invoking(x => x.Idle(12)).Should().Throw<InvalidOperationException>().WithMessage("the handler fails");

		player.Abilities.TryGetAbility(rig.Assets.Echo, out AbilityHandle? echo, player).Should().BeTrue();
		player.Abilities.TryGetAbility(rig.Assets.Vigil, out AbilityHandle? vigil, player).Should().BeTrue();
		echo!.Level.Should().Be(1);
		vigil!.Level.Should().Be(2);
		throws.Should().Be(2);
		rig.Idle(24);
		rig.Mirror.Corrections.Should().Be(corrections + 1, "nothing was left to put right");
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void An_effect_a_handler_ends_as_the_server_s_state_changes_it_leaves_nothing_behind()
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		rig.Idle(10);
		bool ends = false;
		player.EffectsManager.OnActiveEffectChanged += x =>
		{
			if (ends && x.Effect!.EffectData == rig.Assets.Cloak && x.StackCount == 2)
			{
				ends = false;
				player.EffectsManager.RemoveEffect(x);
			}
		};

		EchoOnBoth(
			rig,
			player,
			x =>
			{
				x.EffectsManager.ApplyEffect(new Effect(rig.Assets.Cloak, new EffectOwnership(null, null)));
				ends = true;
			},
			x =>
			{
				x.EffectsManager.ApplyEffect(new Effect(rig.ServerAssets.Cloak, new EffectOwnership(null, null)));
				x.EffectsManager.ApplyEffect(new Effect(rig.ServerAssets.Cloak, new EffectOwnership(null, null)));
				x.EffectsManager.ApplyEffect(new Effect(rig.ServerAssets.Slow, new EffectOwnership(null, null)));
			});
		ends.Should().BeFalse("the server's two stacks ended the one here");
		rig.Idle(60);

		player.Attributes[Morale].CurrentValue.Should().Be(rig.ServerPlayer.Attributes[Morale].CurrentValue);
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void A_correction_goes_on_when_a_calculator_throws_as_an_effect_reads_its_source_again()
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		Player source = rig.AddDummy();
		Lend(rig, rig.ServerAssets.Awe, source);
		rig.Idle(12);
		long corrections = rig.Mirror.Corrections;
		bool throws = true;
		rig.Assets.Calculating = () =>
		{
			if (throws)
			{
				throws = false;
				throw new InvalidOperationException("the calculator fails");
			}
		};

		Apply(rig, rig.ServerAssets.Slow);
		rig.Invoking(x => x.Idle(12)).Should().Throw<InvalidOperationException>().WithMessage("the calculator fails");

		rig.Mirror.Corrections.Should().Be(corrections + 1, "the correction was made whole");
		player.EffectsManager.GetActiveEffects().Select(x => x.Effect!.EffectData)
			.Should().Equal(rig.Assets.Awe, rig.Assets.Slow);
	}

	[Theory]
	[Trait("Networking", "Prediction")]
	[InlineData(false)]
	[InlineData(true)]
	public void The_next_correction_is_made_when_a_calculator_throws_in_one(bool handlerThrows)
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		GrantOnBoth(rig, player, x => x.Echo);
		rig.Assets.OnEcho = x => Boost(x, rig.Assets, 1);
		rig.ServerAssets.OnEcho = x => Boost(x, rig.ServerAssets, 5);
		rig.Idle(20);
		rig.LosesServerPackets = true;
		rig.Press("right");
		rig.LosesServerPackets = false;
		bool throws = true;
		rig.Assets.Calculating = () =>
		{
			if (throws)
			{
				throws = false;
				throw new InvalidOperationException("the calculator fails");
			}
		};

		player.Attributes[Morale].OnValueChanged += (_, _) =>
		{
			if (handlerThrows && !throws)
			{
				handlerThrows = false;
				throw new InvalidOperationException("the handler fails");
			}
		};

		rig.Invoking(x => x.Idle(24)).Should().Throw<InvalidOperationException>().WithMessage("the calculator fails");
		handlerThrows.Should().BeFalse("the handler heard of the change after that");
		long corrections = rig.Mirror.Corrections;
		Apply(rig, rig.ServerAssets.Slow);
		rig.Idle(12);

		rig.Mirror.Corrections.Should().BeGreaterThan(corrections);
		player.EffectsManager.GetActiveEffects().Select(x => x.Effect!.EffectData)
			.Should().Equal(rig.Assets.Boost, rig.Assets.Slow);
		player.Attributes[Morale].CurrentValue.Should().Be(rig.ServerPlayer.Attributes[Morale].CurrentValue);

		static void Boost(Player player, Assets assets, float amount)
		{
			player.EffectsManager.ApplyEffect(new Effect(assets.Boost, new EffectOwnership(player, player)), amount);
		}
	}

	// Both entities have the same client, which runs the graph of the second in the first's tick, or in a run of the
	// first the server started. A third isn't networked, and is the same on both machines, ServerOnly abilities too.
	[Theory]
	[Trait("Networking", "Prediction")]
	[InlineData(true, false, false)]
	[InlineData(true, true, false)]
	[InlineData(false, false, false)]
	[InlineData(false, true, false)]
	[InlineData(false, false, true)]
	[InlineData(false, true, true)]
	public void What_another_entity_s_graph_grants_on_both_machines_is_a_grant_both_have(
		bool isOwned,
		bool isStarted,
		bool isServerOnly)
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		(Player otherHere, Player otherThere) = isOwned
			? rig.AddPet()
			: (new Player(rig.Assets, rig.ClientCues), new Player(rig.ServerAssets, rig.ServerCues));
		GrantOnBoth(rig, player, x => x.Echo);
		AbilityHandle here = Shelter(otherHere, player, rig.Assets, isServerOnly);
		AbilityHandle there = Shelter(otherThere, rig.ServerPlayer, rig.ServerAssets, isServerOnly);
		rig.Assets.OnEcho = _ => Summon(otherHere, rig.Assets);
		rig.ServerAssets.OnEcho = _ => Summon(otherThere, rig.ServerAssets);
		rig.Assets.OnSiren = rig.Assets.OnEcho;
		rig.ServerAssets.OnSiren = rig.ServerAssets.OnEcho;
		GrantOnBoth(rig, player, x => x.Siren);

		if (isOwned)
		{
			rig.Press("spark");
		}
		else
		{
			here.TryActivate(out _).Should().BeTrue();
			there.TryActivate(out _).Should().BeTrue();
		}

		rig.Idle(30);
		here.IsActive.Should().BeTrue();
		there.IsActive.Should().BeTrue();
		long corrections = rig.Mirror.Corrections;

		if (isStarted)
		{
			Find(rig.ServerPlayer, rig.ServerAssets.Siren)!.TryActivate(out _).Should().BeTrue();
		}
		else
		{
			rig.Press("right");
		}

		rig.Idle(24);
		Find(player, rig.Assets.Strike).Should().NotBeNull();
		Find(rig.ServerPlayer, rig.ServerAssets.Strike).Should().NotBeNull();
		rig.Mirror.Corrections.Should().Be(corrections + (isStarted ? 1 : 0), "one takes in what the server started");
		corrections = rig.Mirror.Corrections;

		rig.Assets.OnEcho = _ => here.Cancel();
		rig.ServerAssets.OnEcho = _ => there.Cancel();
		rig.Press("right");

		Find(player, rig.Assets.Strike).Should().BeNull("nothing but the graph's grant held it");
		rig.Idle(24);
		Find(rig.ServerPlayer, rig.ServerAssets.Strike).Should().BeNull();
		rig.Mirror.Corrections.Should().Be(corrections);
	}

	// The second entity's graph runs on the server alone, or its client doesn't predict the first.
	[Theory]
	[Trait("Networking", "Prediction")]
	[InlineData(true)]
	[InlineData(false)]
	public void What_another_entity_s_graph_grants_on_the_server_alone_is_not_a_grant_both_have(bool isOwned)
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		Player other = isOwned ? rig.AddPet().There : rig.AddDummy();
		GrantOnBoth(rig, player, x => x.Echo);
		AbilityHandle there = Shelter(other, rig.ServerPlayer, rig.ServerAssets, isServerOnly: true);
		rig.ServerAssets.OnEcho = _ => Summon(other, rig.ServerAssets);
		there.TryActivate(out _).Should().BeTrue();
		ActiveEffectHandle gift = GiveBoth(player, rig.Assets);
		ActiveEffectHandle giftThere = GiveBoth(rig.ServerPlayer, rig.ServerAssets);
		rig.Idle(30);

		Find(rig.ServerPlayer, rig.ServerAssets.Echo)!.TryActivate(out _).Should().BeTrue();
		rig.Idle(24);
		AbilityHandle strike = Find(player, rig.Assets.Strike)!;
		long corrections = rig.Mirror.Corrections;
		rig.Assets.OnEcho = _ => player.EffectsManager.RemoveEffect(gift);
		rig.ServerAssets.OnEcho = _ => rig.ServerPlayer.EffectsManager.RemoveEffect(giftThere);
		rig.Press("right");
		rig.Idle(24);

		strike.IsValid.Should().BeTrue("the server's graph still grants it");
		rig.Mirror.Corrections.Should().Be(corrections);

		static ActiveEffectHandle GiveBoth(Player player, Assets assets)
		{
			return player.EffectsManager.ApplyEffect(new Effect(
				GiftOf(assets.Strike, 1, EffectVisibility.Public, DurationType.Infinite),
				new EffectOwnership(player, player)))!;
		}
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void A_correction_keeps_a_duration_read_from_a_source_that_changed_since()
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		Player source = rig.AddDummy();
		Lend(rig, rig.ServerAssets.Homage, source);
		rig.Idle(12);
		ActiveEffectHandle homage = player.EffectsManager.GetActiveEffects().Single();
		homage.TotalDuration.Should().Be(9);
		long corrections = rig.Mirror.Corrections;

		source.EffectsManager.ApplyEffect(new Effect(rig.ServerAssets.Hurt, new EffectOwnership(null, null)));
		Apply(rig, rig.ServerAssets.Slow);
		rig.Idle(12);

		rig.Mirror.Corrections.Should().BeGreaterThan(corrections, "the slow came as a surprise");
		player.EffectsManager.GetActiveEffects().Single(x => x.Effect!.EffectData == rig.Assets.Homage)
			.TotalDuration.Should().Be(8);
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void An_effect_from_outside_that_ends_as_it_goes_to_another_source_is_taken_in_again()
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		Player one = rig.AddDummy();
		Player other = rig.AddDummy();
		Lend(rig, rig.ServerAssets.Mantle, one);
		rig.Idle(12);
		long corrections = rig.Mirror.Corrections;
		rig.Assets.Followed = _ =>
		{
			rig.Assets.Followed = null;
			player.EffectsManager.RemoveEffect(player.EffectsManager.GetActiveEffects().Single());
		};

		Lend(rig, rig.ServerAssets.Mantle, other);
		rig.Idle(24);

		player.EffectsManager.GetActiveEffects().Should().ContainSingle().Which.StackCount.Should().Be(2);
		rig.Mirror.Corrections.Should().Be(corrections + 1);
	}

	[Theory]
	[Trait("Networking", "Prediction")]
	[InlineData(true, true, 50, 130)]
	[InlineData(true, false, 50, 130)]
	[InlineData(false, true, 50, 50)]
	[InlineData(false, false, 50, 50)]
	[InlineData(true, true, null, 80)]
	[InlineData(true, false, null, 80)]
	public void A_stack_from_a_new_owner_keeps_the_values_the_server_took_from_it(
		bool hasSource,
		bool isPredicted,
		int? value,
		int morale)
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		Player one = rig.AddDummy();
		Player other = rig.AddDummy();
		other.EffectsManager.ApplyEffect(new Effect(rig.ServerAssets.Hurt, new EffectOwnership(null, null)));
		Pass(rig.ServerAssets, rig.ServerPlayer, one, one, 10);
		rig.Idle(8);
		player.Attributes[Morale].CurrentValue.Should().Be(rig.ServerPlayer.Attributes[Morale].CurrentValue);
		var told = new List<int>();
		rig.Assets.Followed = _ => told.Add(player.Attributes[Morale].CurrentValue);
		Player? source = hasSource ? other : null;

		if (isPredicted)
		{
			EchoOnBoth(rig, player, _ => { }, x => Pass(rig.ServerAssets, x, other, source, value));
		}
		else
		{
			Pass(rig.ServerAssets, rig.ServerPlayer, other, source, value);
		}

		rig.Idle(20);
		long corrections = rig.Mirror.Corrections;
		rig.Idle(20);

		rig.ServerPlayer.Attributes[Morale].CurrentValue.Should().Be(morale);
		player.Attributes[Morale].CurrentValue.Should().Be(morale);
		told.Distinct().Should().Equal([morale], "a component hears of the owner with its values in place");
		rig.Mirror.Corrections.Should().Be(corrections);

		static void Pass(Assets assets, Player target, Player owner, Player? source, int? magnitude)
		{
			var effect = new Effect(assets.Legacy, new EffectOwnership(owner, source));

			if (magnitude is int set)
			{
				effect.SetSetByCallerMagnitude(assets.Tag("state.marked"), set);
			}

			target.EffectsManager.ApplyEffect(effect);
		}
	}

	// Neither owner is networked, so the server has no id to tell them apart by.
	[Theory]
	[Trait("Networking", "Prediction")]
	[InlineData(true, false, 10)]
	[InlineData(true, true, 90)]
	[InlineData(false, false, 10)]
	public void An_effect_that_only_the_server_hands_over_leaves_its_former_owner(
		bool snapshot,
		bool hasSource,
		int morale)
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		var one = new Player(rig.Assets, player.CuesManager);
		var serverOne = new Player(rig.ServerAssets, rig.ServerCues);
		var other = new Player(rig.ServerAssets, rig.ServerCues);
		other.EffectsManager.ApplyEffect(new Effect(rig.ServerAssets.Hurt, new EffectOwnership(null, null)));
		EchoOnBoth(
			rig,
			player,
			x => Pass(rig.Assets, x, one, one),
			x => Pass(rig.ServerAssets, x, serverOne, serverOne));
		player.Attributes[Morale].CurrentValue.Should().Be(rig.ServerPlayer.Attributes[Morale].CurrentValue);

		rig.InServerTick(() => Pass(rig.ServerAssets, rig.ServerPlayer, other, hasSource ? other : null));
		rig.Idle(20);
		one.EffectsManager.ApplyEffect(new Effect(rig.Assets.Hurt, new EffectOwnership(null, null)));
		player.Attributes[Morale].CurrentValue.Should().Be(morale);
		long corrections = rig.Mirror.Corrections;
		rig.Idle(20);

		rig.ServerPlayer.Attributes[Morale].CurrentValue.Should().Be(morale);
		player.Attributes[Morale].CurrentValue.Should().Be(morale);
		rig.Mirror.Corrections.Should().Be(corrections);

		void Pass(Assets assets, Player target, Player owner, Player? source)
		{
			var effect = new Effect(snapshot ? assets.Legacy : assets.Tribute, new EffectOwnership(owner, source));
			effect.SetSetByCallerMagnitude(assets.Tag("state.marked"), 10);
			target.EffectsManager.ApplyEffect(effect);
		}
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void An_effect_from_outside_that_ends_as_its_source_returns_is_there_in_the_ticks_since()
	{
		var rig = new Rig(NetworkConditions.Good);
		var relevancy = new SwitchedRelevancy();
		rig.Server.Replication!.Relevancy = relevancy;
		Player player = rig.JoinWithPlayer();
		GrantOnBoth(rig, player, x => x.Echo);
		Player source = rig.AddDummy();
		Lend(rig, rig.ServerAssets.Rally, source);
		rig.Idle(8);
		relevancy.Hidden = source;
		rig.Idle(12);
		bool ended = false;
		rig.Assets.Followed = _ =>
		{
			rig.Assets.Followed = null;
			ended = true;
			player.EffectsManager.RemoveEffect(player.EffectsManager.GetActiveEffects().Single());
		};
		relevancy.Hidden = null;

		while (!ended)
		{
			rig.Idle(1);
		}

		int echoed = 0;
		rig.Assets.OnEcho = x => echoed = x.Attributes[Morale].CurrentValue;
		rig.Press("right");
		rig.Idle(30);

		player.EffectsManager.GetActiveEffects().Should().ContainSingle();
		echoed.Should().Be(90, "the server's had the effect in that tick");
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void A_correction_keeps_what_an_effect_last_read_of_a_source_that_left()
	{
		var rig = new Rig(NetworkConditions.Good);
		var relevancy = new SwitchedRelevancy();
		rig.Server.Replication!.Relevancy = relevancy;
		Player player = rig.JoinWithPlayer();
		Player source = rig.AddDummy();
		Lend(rig, rig.ServerAssets.Rally, source);
		rig.Idle(12);
		IForgeEntity mirrored = rig.Mirror.Entities.Single(x => x != player);

		// A packet holds one entry, so the source's change comes in one, and what the player has since is lost.
		rig.Server.Replication.BudgetBytes = 1;
		source.EffectsManager.ApplyEffect(new Effect(rig.ServerAssets.Hurt, new EffectOwnership(null, null)));
		rig.Idle(4);
		rig.LosesServerPackets = true;
		relevancy.Hidden = source;
		rig.Idle(8);
		mirrored.Attributes[Health].CurrentValue.Should().Be(80);
		rig.Server.Replication.BudgetBytes = ReplicationServer.DefaultBudgetBytes;
		rig.LosesServerPackets = false;
		rig.Idle(30);

		player.Attributes[Morale].CurrentValue.Should().Be(80);
		long corrections = rig.Mirror.Corrections;
		rig.Idle(30);
		rig.Mirror.Corrections.Should().Be(corrections);
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void A_component_is_asked_what_it_watches_only_as_its_effect_is_applied()
	{
		var rig = new Rig(NetworkConditions.Good);
		var relevancy = new SwitchedRelevancy();
		rig.Server.Replication!.Relevancy = relevancy;
		Player player = rig.JoinWithPlayer();
		Player source = rig.AddDummy();
		Lend(rig, rig.ServerAssets.Rally, source);
		rig.Idle(8);
		rig.Assets.Watched = () => throw new InvalidOperationException("it was asked again");

		relevancy.Hidden = source;
		rig.Idle(12);
		relevancy.Hidden = null;
		rig.Idle(12);
		source.EffectsManager.ApplyEffect(new Effect(rig.ServerAssets.Hurt, new EffectOwnership(null, null)));
		rig.Idle(30);

		player.Attributes[Morale].CurrentValue.Should().Be(80, "the effect still follows its source");
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void An_effect_tells_of_a_new_owner_when_the_client_has_neither()
	{
		var rig = new Rig(NetworkConditions.Good);
		rig.JoinWithPlayer();
		Player one = rig.AddDummy();
		Player other = rig.AddDummy();
		rig.Server.Replication!.Unregister(one);
		rig.Server.Replication.Unregister(other);
		Lend(rig, rig.ServerAssets.Mantle, one);
		rig.Idle(8);
		var followed = new List<IForgeEntity?>();
		rig.Assets.Followed = followed.Add;

		Lend(rig, rig.ServerAssets.Mantle, other);
		rig.Idle(8);

		followed.Should().ContainSingle("the stack is another's now, though the client has neither of them")
			.Which.Should().BeNull();
	}

	// Neither owner is networked, so nothing but the count of handovers tells them apart.
	[Fact]
	[Trait("Networking", "Prediction")]
	public void An_effect_tells_of_a_new_owner_when_neither_is_networked()
	{
		var rig = new Rig(NetworkConditions.Good);
		rig.JoinWithPlayer();
		Lend(rig, rig.ServerAssets.Mantle, new Player(rig.ServerAssets, rig.ServerCues));
		rig.Idle(8);
		int followed = 0;
		rig.Assets.Followed = _ => followed++;

		Lend(rig, rig.ServerAssets.Mantle, new Player(rig.ServerAssets, rig.ServerCues));
		rig.Idle(20);

		followed.Should().Be(1);
	}

	// Each stack holds another level of the one effect.
	[Theory]
	[Trait("Networking", "Prediction")]
	[InlineData(true)]
	[InlineData(false)]
	public void Two_stacks_of_an_effect_go_to_a_new_owner_with_the_values_of_each(bool isNetworked)
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		Player other = isNetworked ? rig.AddDummy() : new Player(rig.ServerAssets, rig.ServerCues);
		other.EffectsManager.ApplyEffect(new Effect(rig.ServerAssets.Hurt, new EffectOwnership(null, null)));
		EchoOnBoth(
			rig,
			player,
			x => ApplyTwice(x, rig.Assets, rig.Assets.Legacy, x),
			x => ApplyTwice(x, rig.ServerAssets, rig.ServerAssets.Legacy, x));
		rig.InServerTick(() => Lend(rig, rig.ServerAssets.Mantle, rig.ServerPlayer));
		rig.Idle(20);
		var told = new List<float>();
		rig.Assets.FollowedWith = x => told.Add(x.ModifiersEvaluatedData.Sum(y => y.Magnitude));

		rig.InServerTick(() => ApplyTwice(rig.ServerPlayer, rig.ServerAssets, rig.ServerAssets.Legacy, other, 30));
		rig.Idle(20);
		long corrections = rig.Mirror.Corrections;
		rig.Idle(20);

		told.Should().Equal(90, 110);
		player.Attributes[Morale].CurrentValue.Should().Be(rig.ServerPlayer.Attributes[Morale].CurrentValue);
		rig.Mirror.Corrections.Should().Be(corrections);
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void Two_stacks_of_an_effect_take_a_value_its_caller_changed()
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		Effect? effect = null;
		EchoOnBoth(
			rig,
			player,
			x => ApplyTwice(x, rig.Assets, rig.Assets.Tribute, x),
			x => effect = ApplyTwice(x, rig.ServerAssets, rig.ServerAssets.Tribute, x));

		int before = rig.ServerPlayer.Attributes[Morale].CurrentValue;
		rig.InServerTick(() => effect!.SetSetByCallerMagnitude(rig.ServerAssets.Tag("state.marked"), 30));
		rig.Idle(20);
		long corrections = rig.Mirror.Corrections;
		rig.Idle(20);

		rig.ServerPlayer.Attributes[Morale].CurrentValue.Should().Be(before + 40);
		player.EffectsManager.RemoveEffect(player.EffectsManager.GetActiveEffects().Last());
		rig.ServerPlayer.EffectsManager.RemoveEffect(rig.ServerPlayer.EffectsManager.GetActiveEffects().Last());
		player.Attributes[Morale].CurrentValue.Should().Be(rig.ServerPlayer.Attributes[Morale].CurrentValue);
		rig.Mirror.Corrections.Should().Be(corrections);
	}

	[Theory]
	[Trait("Networking", "Prediction")]
	[InlineData(false)]
	[InlineData(true)]
	public void A_correction_goes_on_when_a_component_throws_as_its_effect_goes_to_another_owner(bool failsAgain)
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		Player dummy = rig.AddDummy();
		rig.Idle(10);
		bool failing = false;
		player.EffectsManager.OnActiveEffectChanged += _ =>
		{
			if (failing)
			{
				failing = false;
				throw new InvalidOperationException("the rest fails too");
			}
		};
		rig.Assets.Followed = _ =>
		{
			rig.Assets.Followed = null;
			failing = failsAgain;
			throw new InvalidOperationException("it fails");
		};

		Action echo = () => EchoOnBoth(
			rig,
			player,
			x => x.EffectsManager.ApplyEffect(new Effect(rig.Assets.Mantle, new EffectOwnership(x, x))),
			x =>
			{
				x.EffectsManager.ApplyEffect(new Effect(rig.ServerAssets.Mantle, new EffectOwnership(dummy, dummy)));
				x.EffectsManager.ApplyEffect(new Effect(rig.ServerAssets.Mantle, new EffectOwnership(dummy, dummy)));
			});

		echo.Should().Throw<InvalidOperationException>().WithMessage("it fails");
		player.EffectsManager.GetActiveEffects().Single(x => x.Effect!.EffectData == rig.Assets.Mantle)
			.StackCount.Should().Be(2, "the effect took the rest of the server's state");
	}

	[Theory]
	[Trait("Networking", "Prediction")]
	[InlineData(false)]
	[InlineData(true)]
	public void An_effect_predicted_at_another_level_and_value_goes_to_the_servers(bool goesOn)
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		rig.Idle(10);
		Effect? made = null;

		EchoOnBoth(rig, player, x => made = Swear(rig.Assets, x, 1, 1), x => Swear(rig.ServerAssets, x, 2, 5));

		long corrections = rig.Mirror.Corrections;
		rig.Idle(24);

		ActiveEffectHandle oath = player.EffectsManager.GetActiveEffects().Single(x => x.Effect == made);
		oath.Level.Should().Be(2);
		player.Attributes[Morale].CurrentValue.Should().Be(rig.ServerPlayer.Attributes[Morale].CurrentValue);
		player.Attributes[Morale].CurrentValue.Should().Be(25);
		made!.Level.Should().Be(goesOn ? 4 : 2, "the next one is applied at the effect's own level");
		made.DataTag.Values.Should().Equal(goesOn ? 9 : 5);
		rig.Mirror.Corrections.Should().Be(corrections, "nothing is left to put right");

		// The effect can go on once applied, which what it was applied with doesn't follow.
		Effect Swear(Assets assets, Player on, int level, float bonus)
		{
			var effect = new Effect(assets.Oath, new EffectOwnership(on, on), level);
			effect.SetSetByCallerMagnitude(assets.Tag("state.marked"), bonus);
			on.EffectsManager.ApplyEffect(effect);

			if (goesOn)
			{
				effect.SetLevel(4);
				effect.SetSetByCallerMagnitude(assets.Tag("state.marked"), 9);
			}

			return effect;
		}
	}

	[Theory]
	[Trait("Networking", "Prediction")]
	[InlineData(0)]
	[InlineData(1)]
	[InlineData(2)]
	[InlineData(3)]
	public void A_periodic_effect_the_owner_lacked_goes_on_at_the_ticks_the_server_executes_it(int wait)
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		rig.Idle(10 + wait);
		rig.Server.Replication!.SendInterval = 4;

		EchoOnBoth(rig, player, _ => { }, x => x.EffectsManager.ApplyEffect(
			new Effect(rig.ServerAssets.Bleed, new EffectOwnership(x, x))));

		player.EffectsManager.GetActiveEffects().Should().Contain(x => x.Effect!.EffectData == rig.Assets.Bleed);
		long corrections = rig.Mirror.Corrections;
		rig.Idle(60);

		player.Attributes[Health].CurrentValue.Should().Be(rig.ServerPlayer.Attributes[Health].CurrentValue);
		rig.Mirror.Corrections.Should().Be(corrections, "it executes in the same ticks as the server's");
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void Stacks_that_end_within_a_tick_go_on_ending_as_the_servers_do()
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		rig.Idle(10);

		EchoOnBoth(rig, player, _ => { }, x => x.EffectsManager.ApplyEffect(
			new Effect(rig.ServerAssets.Embers, new EffectOwnership(x, x))));

		player.EffectsManager.GetActiveEffects().Should().Contain(x => x.Effect!.EffectData == rig.Assets.Embers);
		long corrections = rig.Mirror.Corrections;
		rig.Idle(90);

		rig.Mirror.Corrections.Should().Be(corrections, "each stack ends in the same tick as the server's");
	}

	[Theory]
	[Trait("Networking", "Prediction")]
	[InlineData(true)]
	[InlineData(false)]
	public void An_effect_goes_on_with_the_attributes_the_server_took_a_snapshot_of(bool isPredicted)
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		Player other = rig.AddDummy();
		rig.Idle(10);
		var hidden = new EffectData(
			"Hidden strength",
			new DurationData(DurationType.Infinite),
			[
				new Modifier(
					Speed,
					ModifierOperation.FlatBonus,
					new ModifierMagnitude(MagnitudeCalculationType.ScalableFloat, new ScalableFloat(50))),
			],
			visibility: EffectVisibility.ServerOnly);

		if (isPredicted)
		{
			EchoOnBoth(rig, player, x => Bleed(rig.Assets, x, x), x => BleedStronger(x, x));
		}
		else
		{
			BleedStronger(rig.ServerPlayer, other);
			rig.Idle(24);
		}

		long corrections = rig.Mirror.Corrections;
		rig.Idle(60);

		player.EffectsManager.GetActiveEffects().Single(x => x.Effect!.EffectData == rig.Assets.Bleed)
			.TotalDuration.Should().Be(15, "the source was that strong as it was applied");
		player.Attributes[Health].CurrentValue.Should().Be(rig.ServerPlayer.Attributes[Health].CurrentValue);

		if (isPredicted)
		{
			rig.Mirror.Corrections.Should().Be(corrections, "each period takes what the server's does");
		}

		// The source is stronger only as the effect is applied.
		void BleedStronger(Player on, Player by)
		{
			ActiveEffectHandle buff = by.EffectsManager.ApplyEffect(new Effect(hidden, new EffectOwnership(by, by)))!;
			Bleed(rig.ServerAssets, on, by);
			by.EffectsManager.RemoveEffect(buff);
		}

		static void Bleed(Assets assets, Player on, Player by)
		{
			on.EffectsManager.ApplyEffect(new Effect(assets.Bleed, new EffectOwnership(by, by)));
		}
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void An_effect_applied_twice_takes_the_level_and_value_of_each_the_server_applied()
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		rig.Idle(10);

		EchoOnBoth(
			rig,
			player,
			x =>
			{
				Effect oath = Oath(rig.Assets, x, 1, 1);
				x.EffectsManager.ApplyEffect(oath);
				x.EffectsManager.ApplyEffect(oath);
			},
			x =>
			{
				x.EffectsManager.ApplyEffect(Oath(rig.ServerAssets, x, 1, 1));
				x.EffectsManager.ApplyEffect(Oath(rig.ServerAssets, x, 2, 5));
			});

		long corrections = rig.Mirror.Corrections;
		rig.Idle(24);

		player.EffectsManager.GetActiveEffects().Select(x => (x.Effect!.Level, x.Effect.DataTag.Values.Single()))
			.Should().BeEquivalentTo([(1, 1f), (2, 5f)]);
		player.Attributes[Morale].CurrentValue.Should().Be(rig.ServerPlayer.Attributes[Morale].CurrentValue);
		rig.Mirror.Corrections.Should().Be(corrections, "nothing is left to put right");

		static Effect Oath(Assets assets, Player on, int level, float bonus)
		{
			var effect = new Effect(assets.Oath, new EffectOwnership(on, on), level);
			effect.SetSetByCallerMagnitude(assets.Tag("state.marked"), bonus);
			return effect;
		}
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void A_mirror_tells_an_effects_level_from_the_one_it_was_applied_at()
	{
		var rig = new Rig(NetworkConditions.Good);
		rig.JoinWithPlayer();
		Player dummy = rig.AddDummy();
		var effect = new Effect(rig.ServerAssets.Oath, new EffectOwnership(dummy, dummy), 2);
		effect.SetSetByCallerMagnitude(rig.ServerAssets.Tag("state.marked"), 5);
		dummy.EffectsManager.ApplyEffect(effect);
		rig.Idle(8);

		effect.SetLevel(4);
		rig.Idle(8);

		ActiveEffectHandle mirrored = rig.Mirror.Find(dummy.NetworkId)!.EffectsManager.GetActiveEffects().Single();
		mirrored.Level.Should().Be(2);
		mirrored.Effect!.Level.Should().Be(4);
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void An_effect_that_follows_its_source_can_bind_another_entity()
	{
		var rig = new Rig(NetworkConditions.Good);
		var relevancy = new SwitchedRelevancy();
		rig.Server.Replication!.Relevancy = relevancy;
		Player player = rig.JoinWithPlayer();
		Player source = rig.AddDummy();
		Lend(rig, rig.ServerAssets.Rally, source);
		rig.Idle(8);
		relevancy.Hidden = source;
		rig.Idle(12);
		var placed = new Player(rig.Assets, player.CuesManager) { NetworkId = new NetworkEntityId(9000) };
		rig.Assets.Followed = _ =>
		{
			if (rig.Mirror.Find(placed.NetworkId) is null)
			{
				rig.Mirror.BindPlaced(placed);
			}
		};

		relevancy.Hidden = null;
		rig.Idle(8);

		rig.Mirror.Entities.Should().Contain(placed);
		player.Attributes[Morale].CurrentValue.Should().Be(90);
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void An_effect_that_follows_its_source_in_a_correction_can_let_go_of_its_entity()
	{
		var rig = new Rig(NetworkConditions.Good);
		var relevancy = new SwitchedRelevancy();
		rig.Server.Replication!.Relevancy = relevancy;
		Player player = rig.JoinWithPlayer();
		Player source = rig.AddDummy();
		Lend(rig, rig.ServerAssets.Rally, source);
		rig.Idle(8);
		rig.Assets.Followed = _ => rig.Mirror.ForgetPredicted(player);

		// The rollback brings the source back, which the client no longer has.
		relevancy.Hidden = source;
		Apply(rig, rig.ServerAssets.Slow);
		rig.Idle(12);

		rig.Mirror.Entities.Should().NotContain(player);
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void An_effect_that_ends_as_it_goes_to_the_server_s_source_is_taken_in_again()
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		Player dummy = rig.AddDummy();
		rig.Idle(10);
		rig.Assets.Followed = _ => player.EffectsManager.RemoveEffect(
			player.EffectsManager.GetActiveEffects().Single(x => x.Effect!.EffectData == rig.Assets.Mantle));

		EchoOnBoth(
			rig,
			player,
			x => x.EffectsManager.ApplyEffect(new Effect(rig.Assets.Mantle, new EffectOwnership(x, x))),
			x => x.EffectsManager.ApplyEffect(
				new Effect(rig.ServerAssets.Mantle, new EffectOwnership(dummy, dummy), 2)));

		player.Attributes[Morale].CurrentValue.Should().Be(2);
		rig.Mirror.Corrections.Should().Be(1);
		rig.Idle(100);
		player.Attributes[Morale].CurrentValue.Should().Be(0, "it left nothing behind as it ended");
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void Owners_the_client_does_not_have_stack_apart()
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		Player one = rig.AddDummy();
		Player other = rig.AddDummy();
		rig.Server.Replication!.Unregister(one);
		rig.Server.Replication.Unregister(other);
		rig.Idle(10);
		Lend(rig, rig.ServerAssets.Bequest, one);
		Lend(rig, rig.ServerAssets.Bequest, other);
		rig.Idle(12);
		long corrections = rig.Mirror.Corrections;

		EchoOnBoth(rig, player, rig.Assets.HoldGrudges, rig.ServerAssets.HoldGrudges);

		player.EffectsManager.GetActiveEffects().Count(x => x.Effect!.EffectData == rig.Assets.Grudge).Should().Be(2);
		player.EffectsManager.GetActiveEffects().Single(x => x.Effect!.EffectData == rig.Assets.Feud)
			.StackCount.Should().Be(1, "only the first owner can stack it");
		rig.Mirror.Corrections.Should().Be(corrections, "both machines tell the two owners apart");
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void The_source_a_run_reads_is_whatever_the_client_has_of_it()
	{
		var rig = new Rig(NetworkConditions.Good);
		var relevancy = new SwitchedRelevancy();
		rig.Server.Replication!.Relevancy = relevancy;
		Player player = rig.JoinWithPlayer();
		Player source = rig.AddDummy();
		rig.Idle(10);
		Lend(rig, rig.ServerAssets.KeepsakeLoan, source);
		rig.Idle(8);
		rig.Press("right");
		rig.Idle(12);
		AbilityBehaviorContext run = rig.Assets.Held!;
		run.Source.Should().Be(rig.Mirror.Entities.Single(x => x != player));

		relevancy.Hidden = source;
		rig.Idle(8);
		run.Source.Should().BeNull("the source left");
		run.Ownership.Source.Should().BeNull();

		relevancy.Hidden = null;
		rig.Idle(8);
		run.Source.Should().Be(rig.Mirror.Entities.Single(x => x != player));
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void A_run_the_server_starts_does_not_go_to_an_ability_of_another_source()
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		Player gone = rig.AddDummy();
		rig.Server.Replication!.Unregister(gone);
		rig.Idle(10);
		var started = new List<AbilityHandle>();
		player.Abilities.OnAbilityActivated += started.Add;

		// The owner has the one it granted itself, and hears of the one the game grants on the server alone.
		AbilityHandle brace = rig.ServerPlayer.Abilities.GrantAbilityPermanently(
			rig.ServerAssets.Brace,
			1,
			LevelComparison.None,
			gone);
		brace.TryActivate(out _).Should().BeTrue();
		rig.Idle(10);

		player.Abilities.TryGetAbility(rig.Assets.Brace, out AbilityHandle? own, player).Should().BeTrue();
		started.Should().ContainSingle().Which.Should().NotBe(own);
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void A_run_the_server_starts_is_taken_in_by_an_ability_the_owner_waits_to_remove()
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		player.Abilities.TryGetAbility(rig.Assets.Brace, out AbilityHandle? brace, player).Should().BeTrue();

		Shove();
		rig.Idle(10);
		brace!.IsActive.Should().BeTrue();
		player.Abilities.RevokeAbility(brace, AbilityDeactivationPolicy.RemoveOnEnd);

		rig.Idle(10);
		Shove();
		rig.Idle(20);
		brace.IsActive.Should().BeTrue("the second run goes on after the first");

		void Shove()
		{
			rig.ServerPlayer.Events.Raise(new EventData
			{
				EventTags = new TagContainer(rig.ServerAssets.Tags, [rig.ServerAssets.Tag("event.shove")]),
				Target = rig.ServerPlayer,
			});
		}
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void A_run_the_server_starts_lets_nothing_else_start_without_a_grant()
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		player.Abilities.TryGetAbility(rig.Assets.Brace, out AbilityHandle? brace, player).Should().BeTrue();

		Raise("event.shove");
		rig.Idle(10);
		brace!.IsActive.Should().BeTrue();
		player.Abilities.RevokeAbility(brace, AbilityDeactivationPolicy.RemoveOnEnd);
		rig.ServerPlayer.Abilities.RevokeAbility(
			Find(rig.ServerPlayer, rig.ServerAssets.Brace)!, AbilityDeactivationPolicy.RemoveOnEnd);
		rig.Idle(10);

		var failures = new List<AbilityActivationFailures>();
		bool nested = false;

		player.Abilities.OnAbilityActivated += _ =>
		{
			if (!nested)
			{
				nested = true;
				brace.TryActivate(out AbilityActivationFailures failure);
				failures.Add(failure);
				nested = false;
			}
		};

		Raise("event.hit");
		rig.Idle(10);
		failures.Should().NotBeEmpty().And.OnlyContain(x => x == AbilityActivationFailures.InvalidHandler);

		void Raise(string eventTag)
		{
			rig.ServerPlayer.Events.Raise(new EventData
			{
				EventTags = new TagContainer(rig.ServerAssets.Tags, [rig.ServerAssets.Tag(eventTag)]),
				Target = rig.ServerPlayer,
			});
		}
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void A_run_from_elsewhere_of_a_graph_clients_run_nothing_of_is_taken_in_too()
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		long corrections = rig.Mirror.Corrections;

		rig.ServerPlayer.Events.Raise(new EventData
		{
			EventTags = new TagContainer(rig.ServerAssets.Tags, [rig.ServerAssets.Tag("event.shove")]),
			Target = rig.ServerPlayer,
		});
		rig.Idle(20);

		player.Abilities.TryGetAbility(rig.Assets.Brace, out AbilityHandle? brace, player).Should().BeTrue();
		brace!.IsActive.Should().BeTrue();

		rig.Idle(40);

		brace.IsActive.Should().BeFalse("it ends here as it does there");
		rig.Mirror.Corrections.Should().Be(corrections + 1, "taking the run in is the one correction");
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void A_tag_from_what_the_owner_does_not_hear_of_reaches_it_and_goes_as_it_does_on_the_server()
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		long corrections = rig.Mirror.Corrections;

		rig.ServerPlayer.EffectsManager.ApplyEffect(new Effect(rig.ServerAssets.Mark, new EffectOwnership(null, null)));
		rig.Idle(20);

		player.Tags.AllTags.HasTag(rig.Assets.Tag("state.marked")).Should().BeTrue();
		rig.Mirror.Corrections.Should().Be(corrections + 1, "with the tag, every packet agrees again");

		rig.Idle(40);

		player.Tags.AllTags.HasTag(rig.Assets.Tag("state.marked")).Should().BeFalse();
		rig.Mirror.Corrections.Should().Be(corrections + 2);
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void A_block_from_what_the_owner_does_not_hear_of_reaches_it_and_goes_as_it_does_on_the_server()
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		long corrections = rig.Mirror.Corrections;

		rig.ServerPlayer.EffectsManager.ApplyEffect(new Effect(rig.ServerAssets.Stun, new EffectOwnership(null, null)));
		rig.Idle(10);

		player.Abilities.BlockedAbilityTags.AllTags.HasTag(rig.Assets.Tag("ability.dash")).Should().BeTrue();
		rig.Mirror.Corrections.Should().Be(corrections + 1, "with the block, every packet agrees again");

		rig.Press("dash");
		rig.Idle(5);

		player.Tags.AllTags.HasTag(rig.Assets.Tag("state.dashing")).Should().BeFalse("the owner knows it's blocked");

		rig.Idle(40);

		player.Abilities.BlockedAbilityTags.AllTags.HasTag(rig.Assets.Tag("ability.dash")).Should().BeFalse();
		rig.Mirror.Corrections.Should().Be(corrections + 2, "a block that ended leaves nothing to tell apart");
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void A_press_after_a_block_ends_on_the_server_runs_once_the_owner_hears_of_it_later()
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();

		rig.ServerPlayer.EffectsManager.ApplyEffect(new Effect(rig.ServerAssets.Stun, new EffectOwnership(null, null)));
		rig.Idle(10);

		rig.Server.Replication!.SendInterval = 1000;
		Tag serverDash = rig.ServerAssets.Tag("ability.dash");

		for (int i = 0; i < 60 && rig.ServerPlayer.Abilities.BlockedAbilityTags.AllTags.HasTag(serverDash); i++)
		{
			rig.Idle(1);
		}

		rig.ServerPlayer.Abilities.BlockedAbilityTags.AllTags.HasTag(serverDash).Should().BeFalse();
		long pressed = rig.Client.Clock.Tick;
		int dashes = 0;
		player.Abilities.OnAbilityEnded += _ => dashes++;
		rig.Press("dash");

		player.Tags.AllTags.HasTag(rig.Assets.Tag("state.dashing")).Should().BeFalse("the owner still has the block");

		for (int i = 0; i < 30 && rig.Server.Clock.Tick <= pressed; i++)
		{
			rig.Idle(1);
		}

		rig.Server.Clock.Tick.Should().BeGreaterThan(pressed, "the packet comes after the server ran the press");
		long corrections = rig.Mirror.Corrections;
		rig.Server.Replication.SendInterval = ReplicationServer.DefaultSendInterval;

		for (int i = 0; i < 30 && rig.Mirror.Corrections == corrections; i++)
		{
			rig.Idle(1);
		}

		rig.Mirror.Corrections.Should().Be(corrections + 1);

		rig.Idle(60);

		dashes.Should().Be(1, "the replay meets the press without the block, as the server did");

		rig.Mirror.Corrections.Should().Be(corrections + 1, "the owner's dash went as the server's did");
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void A_block_from_an_effect_the_owner_hears_of_ends_with_the_effect()
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		Tag dash = rig.Assets.Tag("ability.dash");
		long corrections = rig.Mirror.Corrections;

		rig.ServerPlayer.EffectsManager.ApplyEffect(new Effect(rig.ServerAssets.Daze, new EffectOwnership(null, null)));
		rig.Idle(10);

		player.Abilities.BlockedAbilityTags.AllTags.HasTag(dash).Should().BeTrue();

		rig.Idle(40);

		player.Abilities.BlockedAbilityTags.AllTags.HasTag(dash).Should().BeFalse("the block went with the effect");
		rig.Mirror.Corrections.Should().Be(corrections + 1, "taking the effect in is the only correction");
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void A_block_a_restore_brings_back_on_the_server_reaches_the_owner()
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		Tag dash = rig.Assets.Tag("ability.dash");

		rig.ServerPlayer.EffectsManager.ApplyEffect(new Effect(rig.ServerAssets.Stun, new EffectOwnership(null, null)));
		EntitySnapshot stunned = EntitySimulation.CaptureSnapshot(rig.ServerPlayer);
		rig.Idle(40);

		player.Abilities.BlockedAbilityTags.AllTags.HasTag(dash).Should().BeFalse();

		EntitySimulation.RestoreSnapshot(rig.ServerPlayer, stunned);
		rig.Idle(10);

		player.Abilities.BlockedAbilityTags.AllTags.HasTag(dash).Should().BeTrue("the restore put the block back");
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void A_block_a_restore_takes_away_on_the_server_leaves_the_owner()
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		Tag dash = rig.Assets.Tag("ability.dash");

		EntitySnapshot free = EntitySimulation.CaptureSnapshot(rig.ServerPlayer);
		rig.Idle(10);
		rig.ServerPlayer.EffectsManager.ApplyEffect(new Effect(rig.ServerAssets.Stun, new EffectOwnership(null, null)));
		rig.Idle(10);

		player.Abilities.BlockedAbilityTags.AllTags.HasTag(dash).Should().BeTrue();

		// The restore puts the entity's ticks back before the block's, though it takes the block away now, and a block
		// that comes and goes before the next tick has the server look at the tags then.
		EntitySimulation.RestoreSnapshot(rig.ServerPlayer, free);
		ActiveEffectHandle? daze = rig.ServerPlayer.EffectsManager.ApplyEffect(
			new Effect(rig.ServerAssets.Daze, new EffectOwnership(null, null)));
		rig.ServerPlayer.EffectsManager.RemoveEffect(daze!);
		rig.Idle(10);

		player.Abilities.BlockedAbilityTags.AllTags.HasTag(dash).Should().BeFalse("the restore took the block away");
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void A_block_a_restore_takes_away_stays_on_the_ticks_the_server_had_it()
	{
		var rig = new Rig(NetworkConditions.Perfect);
		Player player = rig.JoinWithPlayer();
		player.Abilities.TryGetAbility(rig.Assets.Dash, out AbilityHandle? dash).Should().BeTrue();

		EntitySnapshot free = EntitySimulation.CaptureSnapshot(rig.ServerPlayer);
		rig.ServerPlayer.EffectsManager.ApplyEffect(new Effect(rig.ServerAssets.Stun, new EffectOwnership(null, null)));
		rig.Idle(4);
		long pressed = rig.Client.Clock.Tick;
		rig.Press("dash");

		dash!.IsActive.Should().BeFalse("the owner heard of the block");

		for (int i = 0; i < 60 && rig.Server.Clock.Tick <= pressed; i++)
		{
			rig.Idle(1);
		}

		rig.ServerPlayer.Abilities.BlockedAbilityTags.AllTags.HasTag(rig.ServerAssets.Tag("ability.dash")).Should()
			.BeTrue("the server refused the press");
		long corrections = rig.Mirror.Corrections;

		// The restore puts the entity's ticks back before the block's, and the block comes and goes again before the
		// next tick, so the server hears of the tags it ends with while the entity's ticks are still back.
		EntitySimulation.RestoreSnapshot(rig.ServerPlayer, free);
		ActiveEffectHandle? stun = rig.ServerPlayer.EffectsManager.ApplyEffect(
			new Effect(rig.ServerAssets.Stun, new EffectOwnership(null, null)));
		rig.ServerPlayer.EffectsManager.RemoveEffect(stun!);

		for (int i = 0; i < 30 && rig.Mirror.Corrections == corrections; i++)
		{
			rig.Idle(1);
		}

		rig.Mirror.Corrections.Should().BeGreaterThan(corrections);
		dash.IsActive.Should().BeFalse("the replay meets the press with the block, as the server did");
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void A_block_that_comes_and_goes_after_a_restore_refuses_a_press_the_server_refused()
	{
		var rig = new Rig(NetworkConditions.Perfect);
		Player player = rig.JoinWithPlayer();
		player.Abilities.TryGetAbility(rig.Assets.Dash, out AbilityHandle? dash).Should().BeTrue();

		EntitySnapshot free = EntitySimulation.CaptureSnapshot(rig.ServerPlayer);
		rig.Idle(10);

		// The restore puts the entity's ticks back before the last send's, and the block goes before the next send.
		rig.Server.Replication!.SendInterval = 1000;
		EntitySimulation.RestoreSnapshot(rig.ServerPlayer, free);
		ActiveEffectHandle? stun = rig.ServerPlayer.EffectsManager.ApplyEffect(
			new Effect(rig.ServerAssets.Stun, new EffectOwnership(null, null)));
		long pressed = rig.Client.Clock.Tick;
		rig.Press("dash");

		dash!.IsActive.Should().BeTrue("the owner never heard of the block");

		for (int i = 0; i < 60 && rig.Server.Clock.Tick <= pressed; i++)
		{
			rig.Idle(1);
		}

		rig.ServerPlayer.Tags.AllTags.HasTag(rig.ServerAssets.Tag("state.dashing")).Should().BeFalse(
			"the server refused the press");
		rig.ServerPlayer.EffectsManager.RemoveEffect(stun!);
		rig.Server.Replication.SendInterval = ReplicationServer.DefaultSendInterval;
		long corrections = rig.Mirror.Corrections;

		for (int i = 0; i < 30 && rig.Mirror.Corrections == corrections; i++)
		{
			rig.Idle(1);
		}

		rig.Mirror.Corrections.Should().BeGreaterThan(corrections);
		dash.IsActive.Should().BeFalse("the replay meets the press with the block, as the server did");
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void A_block_on_an_entity_run_ahead_of_the_server_goes_with_a_restore()
	{
		var rig = new Rig(NetworkConditions.Perfect);
		Player player = rig.JoinWithPlayer();
		Tag dash = rig.Assets.Tag("ability.dash");

		// The entity runs ticks past the server's, takes a block, and is put back.
		EntitySnapshot free = EntitySimulation.CaptureSnapshot(rig.ServerPlayer);
		EntitySimulation.Tick(rig.ServerPlayer, rig.Server.Clock.Tick + 30, TickLength);
		rig.ServerPlayer.EffectsManager.ApplyEffect(new Effect(rig.ServerAssets.Stun, new EffectOwnership(null, null)));
		rig.Idle(4);

		player.Abilities.BlockedAbilityTags.AllTags.HasTag(dash).Should().BeTrue();

		EntitySimulation.RestoreSnapshot(rig.ServerPlayer, free);
		rig.Idle(10);

		player.Abilities.BlockedAbilityTags.AllTags.HasTag(dash).Should().BeFalse("the restore took the block away");
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void A_block_change_before_a_reused_entity_s_first_tick_stays_in_the_session_s_ticks()
	{
		var rig = new Rig(NetworkConditions.Perfect);
		Player player = rig.JoinWithPlayer();
		player.Abilities.TryGetAbility(rig.Assets.Dash, out AbilityHandle? dash).Should().BeTrue();
		rig.Press("dash");
		long corrections = rig.Mirror.Corrections;

		// As an entity an earlier session ran, with a clock further on, before this session advances it.
		EntitySimulation.Tick(rig.ServerPlayer, rig.Server.Clock.Tick + 1000, TickLength);
		ActiveEffectHandle? stun = rig.ServerPlayer.EffectsManager.ApplyEffect(
			new Effect(rig.ServerAssets.Stun, new EffectOwnership(null, null)));
		rig.ServerPlayer.EffectsManager.RemoveEffect(stun!);

		for (int i = 0; i < 10 && rig.Mirror.Corrections == corrections; i++)
		{
			rig.Idle(1);
		}

		rig.Mirror.Corrections.Should().BeGreaterThan(corrections);
		dash!.IsActive.Should().BeTrue("the correction ran no ticks past the server's");
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void More_block_changes_than_are_kept_between_sends_all_reach_the_owner()
	{
		var rig = new Rig(NetworkConditions.Perfect);
		rig.JoinWithPlayer();
		rig.Idle(10);

		rig.Server.Replication!.SendInterval = 1000;
		rig.Idle(5);
		long first = rig.Server.Clock.Tick - 1;
		ActiveEffectHandle? stun = null;

		for (int i = 0; i < 20; i++)
		{
			if (stun is null)
			{
				stun = rig.ServerPlayer.EffectsManager.ApplyEffect(
					new Effect(rig.ServerAssets.Stun, new EffectOwnership(null, null)));
			}
			else
			{
				rig.ServerPlayer.EffectsManager.RemoveEffect(stun);
				stun = null;
			}

			rig.Idle(1);
		}

		rig.Server.Replication.SendInterval = ReplicationServer.DefaultSendInterval;
		long corrections = rig.Mirror.Corrections;
		long simulated = rig.Client.Clock.Tick - 1;

		for (int i = 0; i < 30 && rig.Mirror.Corrections == corrections; i++)
		{
			simulated = rig.Client.Clock.Tick - 1;
			rig.Idle(1);
		}

		rig.Mirror.Corrections.Should().BeGreaterThan(corrections);
		(simulated - rig.Mirror.LastCorrectionTicks).Should().Be(
			first,
			"the correction goes back to the first change the owner hadn't heard of");
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void More_block_changes_between_sends_than_a_packet_carries_still_reach_the_owner()
	{
		var rig = new Rig(NetworkConditions.Perfect);
		Player player = rig.JoinWithPlayer();
		rig.Idle(10);

		rig.Server.Replication!.SendInterval = 10000;
		ActiveEffectHandle? stun = null;

		// One more change than the 4096 of anything a packet may carry, and the last leaves a block.
		for (int i = 0; i <= 4096; i++)
		{
			if (stun is null)
			{
				stun = rig.ServerPlayer.EffectsManager.ApplyEffect(
					new Effect(rig.ServerAssets.Stun, new EffectOwnership(null, null)));
			}
			else
			{
				rig.ServerPlayer.EffectsManager.RemoveEffect(stun);
				stun = null;
			}

			rig.Idle(1);
		}

		rig.Server.Replication.SendInterval = ReplicationServer.DefaultSendInterval;
		rig.Idle(10);

		player.Abilities.BlockedAbilityTags.AllTags.HasTag(rig.Assets.Tag("ability.dash")).Should().BeTrue(
			"the owner read the send that left the entity blocked");
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void A_run_the_server_starts_as_it_lifts_a_block_goes_in_with_the_block_gone()
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();

		ActiveEffectHandle? stun = rig.ServerPlayer.EffectsManager.ApplyEffect(
			new Effect(rig.ServerAssets.Stun, new EffectOwnership(null, null)));
		rig.Idle(10);

		player.Abilities.BlockedAbilityTags.AllTags.HasTag(rig.Assets.Tag("ability.dash")).Should().BeTrue();
		long corrections = rig.Mirror.Corrections;

		rig.ServerPlayer.EffectsManager.RemoveEffect(stun!);
		rig.ServerPlayer.Events.Raise(new EventData
		{
			EventTags = new TagContainer(rig.ServerAssets.Tags, [rig.ServerAssets.Tag("event.hit")]),
			Target = rig.ServerPlayer,
		});

		for (int i = 0; i < 30 && rig.Mirror.Corrections == corrections; i++)
		{
			rig.Idle(1);
		}

		player.Abilities.TryGetAbility(rig.Assets.Flinch, out AbilityHandle? flinch).Should().BeTrue();
		flinch!.IsActive.Should().BeTrue("the run went in once the block was gone, as on the server");

		rig.Idle(10);

		rig.Mirror.Corrections.Should().Be(corrections + 1);
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void A_block_that_came_and_went_between_sends_refuses_a_press_the_server_refused()
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();
		Tag serverDash = rig.ServerAssets.Tag("ability.dash");

		rig.Server.Replication!.SendInterval = 1000;
		rig.ServerPlayer.EffectsManager.ApplyEffect(new Effect(rig.ServerAssets.Stun, new EffectOwnership(null, null)));
		long ends = rig.Server.Clock.Tick + 30;

		for (int i = 0; i < 60 && rig.Client.Clock.Tick < ends - 2; i++)
		{
			rig.Idle(1);
		}

		rig.Press("dash");

		player.Tags.AllTags.HasTag(rig.Assets.Tag("state.dashing"))
			.Should().BeTrue("the owner never heard of the block");

		for (int i = 0; i < 60 && rig.ServerPlayer.Abilities.BlockedAbilityTags.AllTags.HasTag(serverDash); i++)
		{
			rig.Idle(1);
		}

		rig.ServerPlayer.Abilities.BlockedAbilityTags.AllTags.HasTag(serverDash).Should().BeFalse();
		rig.ServerPlayer.Tags.AllTags.HasTag(rig.ServerAssets.Tag("state.dashing")).Should().BeFalse();
		long corrections = rig.Mirror.Corrections;
		rig.Server.Replication.SendInterval = ReplicationServer.DefaultSendInterval;

		for (int i = 0; i < 30 && rig.Mirror.Corrections == corrections; i++)
		{
			rig.Idle(1);
		}

		rig.Mirror.Corrections.Should().Be(corrections + 1);
		player.Tags.AllTags.HasTag(rig.Assets.Tag("state.dashing")).Should().BeFalse(
			"the replay meets the press with the block, as the server did");

		rig.Idle(60);

		rig.Mirror.Corrections.Should().Be(corrections + 1, "the owner's refusal went as the server's did");
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void A_block_change_a_correction_cannot_match_is_not_corrected_again_every_packet()
	{
		var rig = new Rig(NetworkConditions.Good);
		rig.JoinWithPlayer();

		// The mark refuses the dash on the server, and the owner hears of it only at a packet's tick: its dash, and the
		// block the dash gives, stay in the ticks before.
		rig.Server.Replication!.SendInterval = 1000;
		rig.ServerPlayer.EffectsManager.ApplyEffect(new Effect(rig.ServerAssets.Mark, new EffectOwnership(null, null)));
		long pressed = rig.Client.Clock.Tick;
		rig.Press("dash");

		for (int i = 0; i < 30 && rig.Server.Clock.Tick <= pressed; i++)
		{
			rig.Idle(1);
		}

		rig.Server.Clock.Tick.Should().BeGreaterThan(pressed);
		rig.ServerPlayer.Tags.AllTags.HasTag(rig.ServerAssets.Tag("state.dashing")).Should().BeFalse();
		rig.ServerPlayer.EffectsManager.ApplyEffect(new Effect(rig.ServerAssets.Stun, new EffectOwnership(null, null)));

		for (int i = 0; i < 30 && rig.Server.Clock.Tick <= pressed + 20; i++)
		{
			rig.Idle(1);
		}

		rig.Server.Replication.SendInterval = ReplicationServer.DefaultSendInterval;
		rig.Idle(20);

		long corrections = rig.Mirror.Corrections;
		rig.Idle(30);

		rig.Mirror.Corrections.Should().Be(corrections, "a change once put in has nothing more to put right");
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void A_press_submitted_in_a_step_the_clock_waited_through_survives_a_correction()
	{
		var rig = new Rig(NetworkConditions.Good);
		Player player = rig.JoinWithPlayer();

		rig.ServerPlayer.EffectsManager.ApplyEffect(new Effect(rig.ServerAssets.Hurt, new EffectOwnership(null, null)));
		long corrections = rig.Mirror.Corrections;

		for (int i = 0; i < 30 && rig.Mirror.Corrections == corrections; i++)
		{
			rig.Wait("dash", pressed: i == 0);
		}

		rig.Mirror.Corrections.Should().Be(corrections + 1);

		rig.Idle(1);

		player.Tags.AllTags.HasTag(rig.Assets.Tag("state.dashing")).Should().BeTrue();
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void Prediction_holds_through_a_poor_link()
	{
		var rig = new Rig(new NetworkConditions(0.1, 0.01, 0.05f), seed: 7);
		Player player = rig.JoinWithPlayer();

		for (int i = 0; i < 6; i++)
		{
			rig.Hold("right", 40);
			rig.Press("dash");
			rig.ServerPlayer.EffectsManager.ApplyEffect(
				new Effect(rig.ServerAssets.Slow, new EffectOwnership(null, null)));
			rig.Hold("right", 20);
			rig.ServerPlayer.EffectsManager.ApplyEffect(
				new Effect(rig.ServerAssets.Hurt, new EffectOwnership(null, null)));
			rig.ServerPlayer.Events.Raise(new EventData
			{
				EventTags = new TagContainer(rig.ServerAssets.Tags, [rig.ServerAssets.Tag("event.hit")]),
				Target = rig.ServerPlayer,
			});
		}

		rig.Idle(120);

		player.Attributes[Health].BaseValue.Should().Be(rig.ServerPlayer.Attributes[Health].BaseValue);
		player.Position.X.Should().BeApproximately(rig.ServerPlayer.Position.X, 1e-3f);
		rig.Mirror.Confirmations.Should().BeGreaterThan(rig.Mirror.Corrections);
		rig.Mirror.Corrections.Should().BeLessThan(40);
	}

	[Theory]
	[Trait("Networking", "Prediction")]
	[InlineData(CuePrediction.Default, true, true)]
	[InlineData(CuePrediction.Default, false, false)]
	[InlineData(CuePrediction.Always, false, true)]
	[InlineData(CuePrediction.Never, true, false)]
	public void A_hit_a_predicted_run_lands_on_a_mirror_shows_its_executed_cues_once(
		CuePrediction prediction,
		bool predictsByDefault,
		bool early)
	{
		var rig = new Rig(NetworkConditions.Good);
		rig.JoinWithPlayer();
		rig.Mirror.PredictCuesOnOthers = predictsByDefault;
		var flashes = new CueRecorder();
		rig.ClientCues.RegisterCue(rig.Assets.Tag("cue.dash"), flashes);
		Player dummy = rig.AddDummy();
		IForgeEntity mirror = rig.Mirror.Entities.Single(x => x != rig.ClientPlayer);
		int health = mirror.Attributes[Health].BaseValue;

		mirror.EffectsManager.ApplyEffect(
			new Effect(FlashData(rig.Assets, prediction), new EffectOwnership(rig.ClientPlayer, rig.ClientPlayer)));
		rig.ClientCues.PresentCues();

		flashes.Log.Should().HaveCount(early ? 1 : 0);
		mirror.Attributes[Health].BaseValue.Should().Be(health, "only the cue shows early: the effect is the server's");

		dummy.EffectsManager.ApplyEffect(
			new Effect(
				FlashData(rig.ServerAssets, prediction),
				new EffectOwnership(rig.ServerPlayer, rig.ServerPlayer)));
		rig.Idle(60);

		flashes.Log.Should().Equal(["execute"], "the server's cue for a hit shown early isn't shown again");
		mirror.Attributes[Health].BaseValue.Should().Be(health - 10);
	}

	[Theory]
	[Trait("Networking", "Prediction")]
	[InlineData(true)]
	[InlineData(false)]
	public void A_persistent_cue_shown_early_on_a_mirror_is_taken_over_or_withdrawn(bool serverApplies)
	{
		var rig = new Rig(NetworkConditions.Good);
		rig.JoinWithPlayer();
		var glows = new CueRecorder();
		rig.ClientCues.RegisterCue(rig.Assets.Tag("cue.fire"), glows);
		Player dummy = rig.AddDummy();
		IForgeEntity mirror = rig.Mirror.Entities.Single(x => x != rig.ClientPlayer);

		mirror.EffectsManager.ApplyEffect(
			new Effect(GlowData(rig.Assets), new EffectOwnership(rig.ClientPlayer, rig.ClientPlayer)));
		rig.ClientCues.PresentCues();
		glows.Log.Should().Equal("apply");

		if (serverApplies)
		{
			ActiveEffectHandle glow = dummy.EffectsManager.ApplyEffect(
				new Effect(GlowData(rig.ServerAssets), new EffectOwnership(rig.ServerPlayer, rig.ServerPlayer)))!;
			rig.Idle(30);
			dummy.EffectsManager.RemoveEffect(glow);
		}

		rig.Idle(60);
		rig.ClientCues.PresentCues();

		glows.Log.Should().Equal(
			serverApplies ? ["apply", "update", "interrupt"] : ["apply", "interrupt"],
			serverApplies ? "the server's cue takes over the one shown early" : "the server never applied it");
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void A_persistent_cue_shown_early_on_a_mirror_goes_with_the_mirror()
	{
		var rig = new Rig(NetworkConditions.Good);
		rig.JoinWithPlayer();
		var glows = new CueRecorder();
		rig.ClientCues.RegisterCue(rig.Assets.Tag("cue.fire"), glows);
		Player dummy = rig.AddDummy();
		IForgeEntity mirror = rig.Mirror.Entities.Single(x => x != rig.ClientPlayer);

		mirror.EffectsManager.ApplyEffect(
			new Effect(GlowData(rig.Assets), new EffectOwnership(rig.ClientPlayer, rig.ClientPlayer)));
		rig.Server.Replication!.Unregister(dummy);
		rig.Idle(6);

		glows.Log.Should().Equal(["apply", "interrupt"], "its despawn withdrew it before the server's word came");
	}

	// Takes the player's own answer away on the server and grants it again, with its tag to answer again.
	private static void GrantAnswerAnew(Rig rig)
	{
		GrantAnswerAnew(rig.ServerPlayer.Abilities, rig.ServerAssets, rig.ServerPlayer);
	}

	private static void GrantAnswerAnew(EntityAbilities abilities, Assets assets, Player player)
	{
		RevokeAnswer(abilities, assets, player);
		abilities.GrantAbilityPermanently(assets.Answer, 1, LevelComparison.None, player);
	}

	private static void RevokeAnswer(EntityAbilities abilities, Assets assets, Player player)
	{
		abilities.TryGetAbility(assets.Answer, out AbilityHandle? answer, player).Should().BeTrue();
		abilities.RevokeAbility(answer!, AbilityDeactivationPolicy.CancelImmediately);
	}

	private static void Lend(Rig rig, EffectData loan, Player source)
	{
		rig.ServerPlayer.EffectsManager.ApplyEffect(new Effect(loan, new EffectOwnership(source, source)));
	}

	// The abilities the player's first loan granted.
	private static IReadOnlyList<AbilityHandle> Lent(Player player)
	{
		return player.EffectsManager.GetActiveEffects()
			.Select(x => x.GetComponent<GrantAbilityEffectComponent>())
			.First(x => x is not null)!.GrantedAbilities;
	}

	// Has both machines grant an ability without a source at the same tick, which the owner gets to first.
	// Grants an ability bound to spark, whose graph grants Strike to another entity once the first is summoned.
	private static AbilityHandle Shelter(
		Player on,
		Player warded,
		Assets assets,
		bool isServerOnly = false)
	{
		var graph = new Graph();
		var listener = new EventListenerNode();
		var lend = new GrantAbilityNode();
		graph.AddNode(listener);
		graph.AddNode(lend);
		graph.VariableDefinitions.DefineObjectVariable("blow", assets.Tag("event.blow"));
		graph.VariableDefinitions.DefineObjectVariable("strike", assets.Strike);
		graph.VariableDefinitions.DefineObjectVariable<IForgeEntity>("warded", warded);
		graph.VariableDefinitions.DefineObjectProperty("owner", new AbilityOwnerResolver());
		listener.BindInput(EventListenerNode.EventTagInput, "blow");
		listener.BindInput(EventListenerNode.ListenOnInput, "owner");
		lend.BindInput(GrantAbilityNode.AbilityDataInput, "strike");
		lend.BindInput(GrantAbilityNode.EntityInput, "warded");
		lend.BindInput(GrantAbilityNode.SourceInput, "warded");
		graph.AddConnection(new Connection(
			graph.EntryNode.OutputPorts[EntryNode.OutputPort],
			listener.InputPorts[StateNode<EventListenerNodeContext>.InputPort]));
		graph.AddConnection(new Connection(
			listener.OutputPorts[EventListenerNode.OnEventPort],
			lend.InputPorts[StateNode<GrantAbilityNodeContext>.InputPort]));
		return on.Abilities.GrantAbilityPermanently(
			new AbilityData(
				"Shelter",
				behaviorFactory: () => new GraphAbilityBehavior(graph),
				inputBinding: AbilityInputBinding.ForAction("spark"),
				serverOnly: isServerOnly),
			1,
			LevelComparison.None,
			on);
	}

	private static void Summon(Player on, Assets assets)
	{
		on.Events.Raise(new EventData
		{
			EventTags = new TagContainer(assets.Tags, [assets.Tag("event.blow")]),
			Target = on,
		});
	}

	private static AbilityHandle GrantOnBoth(Rig rig, Player player, Func<Assets, AbilityData> ability)
	{
		AbilityHandle handle = player.Abilities.GrantAbilityPermanently(
			ability(rig.Assets),
			1,
			LevelComparison.None,
			null);
		long granted = rig.Client.Clock.Tick;

		while (rig.Server.Clock.Tick <= granted)
		{
			rig.Idle(1);
		}

		rig.ServerPlayer.Abilities.GrantAbilityPermanently(
			ability(rig.ServerAssets),
			1,
			LevelComparison.None,
			null);
		return handle;
	}

	// Has the server give its player an ability, and waits for the owner to have it.
	private static AbilityHandle GrantOnServer(Rig rig, AbilityData ability)
	{
		AbilityHandle handle =
			rig.ServerPlayer.Abilities.GrantAbilityPermanently(ability, 1, LevelComparison.None, null);
		rig.Idle(20);
		return handle;
	}

	// A session of another server's, whose registry lists other data than the rig's. Without a step it has no codec for
	// a purse, and with one it writes the steps the coins fill.
	private static NetworkSession AnotherSession(Assets assets, int? purseStep)
	{
		var registry = new NetworkAssetRegistry();
		registry.Register(AssetKind.Ability, "uid://recoil", assets.Recoil);
		registry.Register(AssetKind.Scene, "player", "player");
		registry.Register(
			AssetKind.ActivationData,
			"another",
			ActivationDataCodec.For(static (_, _) => { }, static _ => new UnsentData(0)));

		if (purseStep is int step)
		{
			registry.Register(
				AssetKind.ActivationData,
				"purse",
				ActivationDataCodec.For(
					(writer, purse) => writer.WriteVarInt(purse.Coins / step),
					reader => new Purse { Coins = (int)reader.ReadVarInt() * step }));
		}

		registry.Seal();
		return new NetworkSession(
			new LoopbackNetwork().Server,
			new SimulationClock(TickRate),
			registry,
			assets.Tags,
			_actions);
	}

	// Starts a run with a purse of 7, which its behavior makes 8.
	private static void StartChangingPurse(Player player, Assets assets)
	{
		AbilityHandle recoil = player.Abilities.GrantAbilityPermanently(assets.Recoil, 1, LevelComparison.None, null);
		var purse = new Purse { Coins = 7 };
		recoil.TryActivate(purse, out _).Should().BeTrue();
		purse.Coins.Should().Be(8);
	}

	private static Effect ApplyTwice(Player target, Assets assets, EffectData data, Player owner, float second = 10)
	{
		var effect = new Effect(data, new EffectOwnership(owner, owner));
		effect.SetSetByCallerMagnitude(assets.Tag("state.marked"), 10);
		target.EffectsManager.ApplyEffect(effect);
		effect.SetSetByCallerMagnitude(assets.Tag("state.marked"), second);
		effect.LevelUp();
		target.EffectsManager.ApplyEffect(effect);
		return effect;
	}

	// Has the player start a run that does one thing here and another on the server.
	private static void EchoOnBoth(Rig rig, Player player, Action<Player> here, Action<Player> there)
	{
		GrantOnBoth(rig, player, x => x.Echo);
		rig.Assets.OnEcho = here;
		rig.ServerAssets.OnEcho = there;
		rig.Press("right");
		rig.Idle(24);
	}

	// Adds its source's health to the target's morale, read one way or another: "base" and "channel" read the current
	// value at the first level, and another calculation of it from then on.
	private static EffectData Cheer(string reads)
	{
		var health = new AttributeCaptureDefinition(Health, AttributeCaptureSource.Source, reads == "snapshot");
		var one = new ScalableFloat(1);
		var zero = new ScalableFloat(0);

		if (reads == "execution")
		{
			return new EffectData(
				"Cheer",
				new DurationData(DurationType.Infinite),
				snapshotLevel: false,
				customExecutions: [new CheerExecution(health)]);
		}

		AttributeCalculationType later = reads switch
		{
			"base" => AttributeCalculationType.BaseValue,
			"channel" => AttributeCalculationType.MagnitudeEvaluatedUpToChannel,
			_ => AttributeCalculationType.CurrentValue,
		};

		ModifierMagnitude magnitude = reads is "calculator" or "base" or "channel"
			? new ModifierMagnitude(
				MagnitudeCalculationType.CustomCalculatorClass,
				customCalculationBasedFloat: new CustomCalculationBasedFloat(
					new CheerCalculator(health, later),
					one,
					zero,
					zero))
			: new ModifierMagnitude(
				MagnitudeCalculationType.AttributeBased,
				attributeBasedFloat: new AttributeBasedFloat(
					health,
					AttributeCalculationType.CurrentValue,
					one,
					zero,
					zero));

		return new EffectData(
			"Cheer",
			new DurationData(DurationType.Infinite),
			[new Modifier(Morale, ModifierOperation.FlatBonus, magnitude)],
			snapshotLevel: false);
	}

	private static void Apply(Rig rig, EffectData effect)
	{
		rig.ServerPlayer.EffectsManager.ApplyEffect(new Effect(effect, new EffectOwnership(null, null)));
	}

	private static ActiveEffectHandle Teach(Rig rig, EffectData lesson, Player source)
	{
		return rig.ServerPlayer.EffectsManager
			.ApplyEffect(new Effect(lesson, new EffectOwnership(source, source)))!;
	}

	// Starts, from outside the player's tick, the ability the source gave it.
	private static void Run(Rig rig, AbilityData ability, Player source)
	{
		rig.ServerPlayer.Abilities.TryGetAbility(ability, out AbilityHandle? handle, source).Should().BeTrue();
		handle!.TryActivate(out _).Should().BeTrue();
	}

	private static void StartHold(Rig rig, AbilityHandle ability, bool isFromOutside)
	{
		if (isFromOutside)
		{
			ability.TryActivate(out _).Should().BeTrue();
		}
		else
		{
			rig.Press("right");
		}

		rig.Idle(15);
		ability.IsActive.Should().BeTrue();
	}

	// Bound to right, it runs for half a second, and on the server alone does something as a node of its runs.
	private static void GrantScheme(Player player, Assets assets, string when, Action<Player> act)
	{
		Graph graph = assets.Scheming(when, act);
		var scheme = new AbilityData(
			"Scheme",
			behaviorFactory: () => new GraphAbilityBehavior(graph),
			inputBinding: AbilityInputBinding.ForAction("right"));
		player.Abilities.GrantAbilityPermanently(scheme, 1, LevelComparison.None, player);
	}

	private static AbilityHandle? Find(Player player, AbilityData ability)
	{
		player.Abilities.TryGetAbility(ability, out AbilityHandle? handle);
		return handle;
	}

	// Lasts until removed, and the client hears nothing of it.
	private static EffectData HiddenModifier(string attribute, ModifierOperation operation, float magnitude)
	{
		return new EffectData(
			"Hidden",
			new DurationData(DurationType.Infinite),
			[
				new Modifier(
					attribute,
					operation,
					new ModifierMagnitude(MagnitudeCalculationType.ScalableFloat, new ScalableFloat(magnitude))),
			],
			visibility: EffectVisibility.ServerOnly);
	}

	private static EffectData Gain(string attribute, int amount)
	{
		return new EffectData(
			"Gain",
			new DurationData(DurationType.Instant),
			[
				new Modifier(
					attribute,
					ModifierOperation.FlatBonus,
					new ModifierMagnitude(MagnitudeCalculationType.ScalableFloat, new ScalableFloat(amount))),
			]);
	}

	private static EffectData GiftOf(
		AbilityData ability,
		int level,
		EffectVisibility visibility,
		DurationType duration,
		TagRequirements? ongoingTagRequirements = null)
	{
		return new EffectData(
			"Gift",
			new DurationData(duration),
			effectComponents:
			[
				new GrantAbilityEffectComponent(
				[
					new GrantAbilityConfig(
						ability,
						new ScalableInt(level),
						AbilityDeactivationPolicy.CancelImmediately,
						AbilityDeactivationPolicy.CancelImmediately,
						false,
						false,
						LevelComparison.Higher),
				]),
				new TargetTagRequirementsEffectComponent(ongoingTagRequirements: ongoingTagRequirements),
			],
			visibility: visibility);
	}

	private static void ActivateOnce(Player player, AbilityData ability)
	{
		player.Abilities.TryGrantAbilityAndActivateOnce(ability, 1, LevelComparison.None, out _, out _)
			.Should().BeTrue();
	}

	private static void AssertRunsEnd(Rig rig)
	{
		long corrections = rig.Mirror.Corrections;
		rig.Idle(50);

		rig.ServerPlayer.Abilities.GrantedAbilities.Should().NotContain(x => x.IsActive);
		rig.ClientPlayer!.Abilities.GrantedAbilities.Should().NotContain(x => x.IsActive);
		rig.Mirror.Corrections.Should().Be(corrections);
	}

	// An effect that grants abilities, which finish what they run after it ends.
	private static EffectData LessonIn(EffectVisibility visibility, params AbilityData[] abilities)
	{
		return new EffectData(
			"Lesson",
			new DurationData(DurationType.Infinite),
			effectComponents:
			[
				new GrantAbilityEffectComponent(
				[
					.. abilities.Select(x => new GrantAbilityConfig(
						x,
						new ScalableInt(1),
						AbilityDeactivationPolicy.RemoveOnEnd,
						AbilityDeactivationPolicy.CancelImmediately,
						false,
						false,
						LevelComparison.None)),
				]),
			],
			visibility: visibility);
	}

	private static void GrantWaiting(Rig rig, int index)
	{
		var ability = new AbilityData(
			$"Waiting {index}",
			abilityTags: new TagContainer(rig.ServerAssets.Tags, [rig.ServerAssets.Tag("ability.answer")]),
			abilityTriggerData: AbilityTriggerData.ForTagPresent(rig.ServerAssets.Tag("state.called")));
		rig.ServerPlayer.Abilities.GrantAbilityPermanently(ability, 1, LevelComparison.None, null);
	}

	// The bytes sent and the corrections of a while in which a server-only effect has granted an ability, which runs in
	// it or not, and which the effect's end leaves to its run or not.
	private static (long Bytes, long Corrections) GrantHidden(Func<Assets, AbilityData> ability)
	{
		var rig = new Rig(NetworkConditions.Good);
		rig.JoinWithPlayer();
		Player other = rig.AddDummy();
		rig.Idle(10);
		Teach(
			rig,
			LessonIn(EffectVisibility.ServerOnly, ability(rig.ServerAssets)),
			other);
		long bytes = rig.Server.Replication!.BytesSent;
		long corrections = rig.Mirror.Corrections;

		Apply(rig, rig.ServerAssets.Hush);
		Apply(rig, rig.ServerAssets.Shout);

		rig.Idle(20);

		return (rig.Server.Replication.BytesSent - bytes, rig.Mirror.Corrections - corrections);
	}

	// Counts the runs of the answer from here on.
	private static Func<int> CountAnswers(Player player, Assets assets)
	{
		int runs = 0;
		player.Abilities.OnAbilityActivated += activated =>
		{
			player.Abilities.TryGetAbility(assets.Answer, out AbilityHandle? answer);
			runs += activated == answer ? 1 : 0;
		};

		return () => runs;
	}

	// Flash: an instant -10 to Health, with cue.dash.
	private static EffectData FlashData(Assets assets, CuePrediction prediction)
	{
		return new EffectData(
			"Flash",
			new DurationData(DurationType.Instant),
			assets.Hurt.Modifiers,
			cues:
			[
				new CueData(
					new TagContainer(assets.Tags, [assets.Tag("cue.dash")]),
					0,
					10,
					CueMagnitudeType.EffectLevel,
					PredictOnOthers: prediction),
			]);
	}

	// Glow: half a second of cue.fire, shown early on others.
	private static EffectData GlowData(Assets assets)
	{
		return new EffectData(
			"Glow",
			new DurationData(
				DurationType.HasDuration,
				new ModifierMagnitude(MagnitudeCalculationType.ScalableFloat, new ScalableFloat(0.5f))),
			cues:
			[
				new CueData(
					new TagContainer(assets.Tags, [assets.Tag("cue.fire")]),
					0,
					1,
					CueMagnitudeType.EffectLevel,
					PredictOnOthers: CuePrediction.Always),
			]);
	}

	private sealed class Assets
	{
		public TagsManager Tags { get; } = new(_tagNames);

		public NetworkAssetRegistry Registry { get; } = new();

		// Half a second: -0.5 to the speed, and the state.slowed tag.
		public EffectData Slow { get; }

		// Instant: -10 to the health.
		public EffectData Hurt { get; }

		// Half a second: -1 to the health every tenth of a second, and a fire.
		public EffectData Burning { get; }

		// A quarter of a second: +4 to the speed, the state.dashing tag and a trail.
		public EffectData Dashing { get; }

		// For good: -1 to the health every three ticks, so its periods fall on the ticks of both kinds of send.
		public EffectData Pulse { get; }

		// Bound to dash: dashes, with the cue.dash executed as it starts, blocking state.slowed while it runs; the
		// state.marked tag refuses it.
		public AbilityData Dash { get; }

		// Bound to chant, for the server alone: glows for half a second.
		public AbilityData Chant { get; }

		// Triggered by event.hit: glows for half a second. A block on ability.dash refuses it too.
		public AbilityData Flinch { get; }

		// Waits half a second. The state.called tag refuses it.
		public AbilityData Shy { get; }

		// Bound to spark: sparks once, summons something only the server may, then waits half a second, with a glow
		// and a variable set in a Server Only region meanwhile.
		public AbilityData Sparks { get; }

		// Half a second, for the server alone to know of: the state.marked tag.
		public EffectData Mark { get; }

		// A second, for the server alone to know of: the state.alarmed tag.
		public EffectData Alarm { get; }

		// A second, for the server alone to know of: the state.called tag.
		public EffectData Call { get; }

		// A second, listed for the owner to hear of: the state.called tag.
		public EffectData Shout { get; }

		// Grants an answer and a brace for as long as it lasts.
		public EffectData Loan { get; }

		// Grants an ability bound to right: commits a two seconds long cooldown, and is over at once.
		public EffectData TiringLoan { get; }

		// Grants two abilities bound to right: one applies the ripples, grants poise and trinket and starts the
		// trinket, all from its own source, and the other runs on.
		public EffectData KeepsakeLoan { get; }

		// Grants strike while it runs.
		public AbilityData Mentor { get; }

		// Two seconds long.
		public EffectData[] Ripples { get; }

		// Waits half a second.
		public AbilityData Trinket { get; }

		// Bound to right: runs for half a second, each run on its own.
		public AbilityData Lunge { get; }

		// Bound to right, and does what each machine says.
		public AbilityData Echo { get; }

		public Action<Player>? OnEcho { get; set; }

		// Bound to right with data of its own, started by a shove with the blow's, and logs what it started with.
		public AbilityData Recoil { get; }

		// Started by any shove, whatever its event carries, and logs what it started with.
		public AbilityData Startle { get; }

		// Lasts a tick, and does what each machine says as it starts.
		public AbilityData Siren { get; }

		public Action<Player>? OnSiren { get; set; }

		// Grants the trinket.
		public EffectData Bequest { get; }

		// Grants the trinket: a new owner's stack takes it over.
		public EffectData Heirloom { get; }

		// Runs on, one at a time whatever granted it.
		public AbilityData Idol { get; }

		// Grants the idol, and starts it.
		public EffectData Shrine { get; }

		// Two seconds long: each owner has a stack of its own.
		public EffectData Grudge { get; }

		// Loses a stack every six and a half ticks or so.
		public EffectData Embers { get; }

		// Two seconds long: only the first owner can stack it.
		public EffectData Feud { get; }

		// Two seconds long, and adds its level to the target's morale: a new owner's stack takes it over.
		public EffectData Mantle { get; }

		// Adds to morale the health its source had and a value its caller sets, both as they were as it was applied. A
		// new owner's stack takes it over.
		public EffectData Legacy { get; }

		// The same, but it follows the health.
		public EffectData Tribute { get; }

		// For good: +10 to the morale for each level, and what the caller sets for state.marked.
		public EffectData Oath { get; }

		// A second for every 10 of its source's speed as it was applied: -1 to the health for every 50, each quarter of
		// a second.
		public EffectData Bleed { get; }

		// Two seconds long: takes the slows away as it's applied.
		public EffectData Cleanse { get; }

		// Two seconds long: doesn't land on a slowed target.
		public EffectData Hurry { get; }

		// Adds its source's health to the target's morale.
		public EffectData Rally { get; }

		// Raises morale while its target isn't slowed.
		public EffectData Focus { get; }

		// Hears of the sources a rally or a stacking effect goes on with.
		public Action<IForgeEntity?>? Followed { get; set; }

		public Action<EffectEvaluatedData>? FollowedWith { get; set; }

		public Action<Player>? SetUp { get; set; }

		public Action? Watched { get; set; }

		public Action? Calculating { get; set; }

		// Two seconds, up to three stacks: +10 to the morale each, held back by the state.slowed tag.
		public EffectData Cloak { get; }

		// Adds what a calculator reads of its source's health to the target's morale.
		public EffectData Awe { get; }

		// Lasts a tenth of its source's health, in seconds.
		public EffectData Homage { get; }

		// The last run of the keepsake that runs on.
		public AbilityBehaviorContext? Held { get; set; }

		// Held until something ends it: a coded behavior's.
		public AbilityData Hold { get; }

		// Ends by itself.
		public AbilityData Toll { get; }

		// Shows a cue in one of its ticks, and ends in one.
		public AbilityData Peal { get; }

		public (int At, int EndsAt) Peals { get; set; }

		// Sparks as it starts and again after a wait.
		public AbilityData Flare { get; }

		public double SparkWait { get; set; } = 0.1;

		public NodeRegion SparkRegion { get; set; }

		// Adds the data it's applied with to morale.
		public EffectData Boost { get; }

		// Counts the ticks a run of Hold, Toll or Charge lasts.
		public AbilityData Lookout { get; }

		public LookoutBehavior? Watcher { get; set; }

		// The runs of the charge, ended ones too.
		public List<AbilityBehaviorContext> Charges { get; } = [];

		// Sparks its level at every event.blow.
		public AbilityData Sally { get; }

		// Several at once, each held until something ends it.
		public AbilityData Charge { get; }

		// Has no behavior, so only what cancels it ends it.
		public AbilityData Burden { get; } = new("Burden");

		// Held the same way by its graph, for a minute.
		public AbilityData Vow { get; }

		// Held by its graph until a press of another action.
		public AbilityData Lantern { get; }

		// Held the same way, with no behavior at all.
		public AbilityData Stance { get; }

		// Half a second, for the server alone to know of: blocks the answer.
		public EffectData Hush { get; }

		// Half a second, for the server alone to know of: blocks the dash.
		public EffectData Stun { get; }

		// Half a second, listed for the owner to hear of: blocks the dash.
		public EffectData Daze { get; }

		// Bound to guard: sparks at every event.blow from then on.
		public AbilityData Guard { get; }

		// Runs while state.alarmed is there: glows for half a second, with the state.alert tag.
		public AbilityData Alert { get; }

		// Runs while state.called is there: sparks, and is over at once.
		public AbilityData Answer { get; }

		// Triggered by event.shove, several at once: waits half a second, with nothing for a client to run.
		public AbilityData Brace { get; }

		// Waits half a second, several at once, as brace does.
		public AbilityData Poise { get; }

		// Started by holding right.
		public AbilityData Gift { get; }

		// The same, for the server alone to run.
		public AbilityData Vigil { get; }

		// Triggered by event.hit, whichever is first refusing the other: waits half a second.
		public AbilityData Strike { get; }

		public AbilityData Riposte { get; }

		// Grants poise and vigil, which nothing else does.
		public EffectData Lesson { get; }

		// Bound to shoot: a coded behavior that launches a ball along +X and ends a tick later.
		public AbilityData Shoot { get; }

		// Bound to volley: a shot on the server alone, then one the client predicts, in the same tick.
		public AbilityData ServerVolley { get; }

		public AbilityData Volley { get; }

		// Four units a second, a few seconds long.
		public ProjectileData Ball { get; } = new("Ball", Vector3.Zero, 0.1f, 3);

		public List<string> Log { get; } = [];

		// Makes a running dash throw as it's captured.
		public bool FailsCapture { get; set; }

		public Assets()
		{
			Slow = new EffectData(
				"Slow",
				new DurationData(
					DurationType.HasDuration,
					new ModifierMagnitude(MagnitudeCalculationType.ScalableFloat, new ScalableFloat(0.5f))),
				[Flat(Speed, -50)],
				effectComponents: [new ModifierTagsEffectComponent(Container("state.slowed"))]);

			Hurt = new EffectData(
				"Hurt",
				new DurationData(DurationType.Instant),
				[Flat(Health, -10)]);

			Burning = new EffectData(
				"Burning",
				new DurationData(
					DurationType.HasDuration,
					new ModifierMagnitude(MagnitudeCalculationType.ScalableFloat, new ScalableFloat(0.5f))),
				[Flat(Health, -1)],
				periodicData: new PeriodicData(new ScalableFloat(0.1f), true, PeriodInhibitionRemovedPolicy.NeverReset),
				cues: [new CueData(Container("cue.fire"), 0, 1, CueMagnitudeType.EffectLevel)]);

			Dashing = new EffectData(
				"Dashing",
				new DurationData(
					DurationType.HasDuration,
					new ModifierMagnitude(MagnitudeCalculationType.ScalableFloat, new ScalableFloat(0.25f))),
				[Flat(Speed, 400)],
				effectComponents: [new ModifierTagsEffectComponent(Container("state.dashing"))],
				cues: [new CueData(Container("cue.trail"), 0, 1, CueMagnitudeType.EffectLevel)]);

			Pulse = new EffectData(
				"Pulse",
				new DurationData(DurationType.Infinite),
				[Flat(Health, -1)],
				periodicData: new PeriodicData(
					new ScalableFloat(0.05f),
					false,
					PeriodInhibitionRemovedPolicy.NeverReset));

			Mark = new EffectData(
				"Mark",
				new DurationData(
					DurationType.HasDuration,
					new ModifierMagnitude(MagnitudeCalculationType.ScalableFloat, new ScalableFloat(0.5f))),
				effectComponents: [new ModifierTagsEffectComponent(Container("state.marked"))],
				visibility: EffectVisibility.ServerOnly);

			Alarm = new EffectData(
				"Alarm",
				new DurationData(
					DurationType.HasDuration,
					new ModifierMagnitude(MagnitudeCalculationType.ScalableFloat, new ScalableFloat(1))),
				effectComponents: [new ModifierTagsEffectComponent(Container("state.alarmed"))],
				visibility: EffectVisibility.ServerOnly);

			Call = new EffectData(
				"Call",
				new DurationData(
					DurationType.HasDuration,
					new ModifierMagnitude(MagnitudeCalculationType.ScalableFloat, new ScalableFloat(1))),
				effectComponents: [new ModifierTagsEffectComponent(Container("state.called"))],
				visibility: EffectVisibility.ServerOnly);

			Shout = new EffectData(
				"Shout",
				new DurationData(
					DurationType.HasDuration,
					new ModifierMagnitude(MagnitudeCalculationType.ScalableFloat, new ScalableFloat(1))),
				effectComponents: [new ModifierTagsEffectComponent(Container("state.called"))]);

			Hush = new EffectData(
				"Hush",
				new DurationData(
					DurationType.HasDuration,
					new ModifierMagnitude(MagnitudeCalculationType.ScalableFloat, new ScalableFloat(0.5f))),
				effectComponents: [new BlockAbilityTagsEffectComponent(Container("ability.answer"))],
				visibility: EffectVisibility.ServerOnly);

			Stun = new EffectData(
				"Stun",
				new DurationData(
					DurationType.HasDuration,
					new ModifierMagnitude(MagnitudeCalculationType.ScalableFloat, new ScalableFloat(0.5f))),
				effectComponents: [new BlockAbilityTagsEffectComponent(Container("ability.dash"))],
				visibility: EffectVisibility.ServerOnly);

			Daze = new EffectData(
				"Daze",
				new DurationData(
					DurationType.HasDuration,
					new ModifierMagnitude(MagnitudeCalculationType.ScalableFloat, new ScalableFloat(0.5f))),
				effectComponents: [new BlockAbilityTagsEffectComponent(Container("ability.dash"))]);

			Dash = new AbilityData(
				"Dash",
				abilityTags: Container("ability.dash"),
				blockAbilitiesWithTag: Container("state.slowed"),
				activationBlockedTags: Container("state.marked"),
				behaviorFactory: () => new DashBehavior(this),
				inputBinding: AbilityInputBinding.ForAction("dash"));

			Graph glow = Glow();
			Chant = new AbilityData(
				"Chant",
				behaviorFactory: () => new GraphAbilityBehavior(glow),
				inputBinding: AbilityInputBinding.ForAction("chant"),
				serverOnly: true);
			Flinch = new AbilityData(
				"Flinch",
				abilityTags: Container("ability.dash"),
				abilityTriggerData: AbilityTriggerData.ForEvent(Tag("event.hit")),
				behaviorFactory: () => new GraphAbilityBehavior(glow));

			Alert = new AbilityData(
				"Alert",
				abilityTriggerData: AbilityTriggerData.ForTagPresent(Tag("state.alarmed")),
				activationOwnedTags: Container("state.alert"),
				behaviorFactory: () => new GraphAbilityBehavior(glow));

			Graph spark = Spark();
			Sparks = new AbilityData(
				"Sparks",
				behaviorFactory: () => new GraphAbilityBehavior(spark),
				inputBinding: AbilityInputBinding.ForAction("spark"));

			Answer = new AbilityData(
				"Answer",
				abilityTags: Container("ability.answer"),
				abilityTriggerData: AbilityTriggerData.ForTagPresent(Tag("state.called")),
				behaviorFactory: () => new GraphAbilityBehavior(SparkOnce()));

			Graph wait = Wait();
			Brace = new AbilityData(
				"Brace",
				instancingPolicy: AbilityInstancingPolicy.PerExecution,
				abilityTriggerData: AbilityTriggerData.ForEvent(Tag("event.shove")),
				behaviorFactory: () => new GraphAbilityBehavior(wait));

			Shy = new AbilityData(
				"Shy",
				activationBlockedTags: Container("state.called"),
				behaviorFactory: () => new GraphAbilityBehavior(wait));

			Poise = new AbilityData(
				"Poise",
				instancingPolicy: AbilityInstancingPolicy.PerExecution,
				behaviorFactory: () => new GraphAbilityBehavior(wait));

			Gift = new AbilityData(
				"Gift",
				behaviorFactory: () => new GraphAbilityBehavior(wait),
				inputBinding: AbilityInputBinding.ForAction("right"));

			Vigil = new AbilityData(
				"Vigil",
				behaviorFactory: () => new GraphAbilityBehavior(wait),
				serverOnly: true);

			Strike = Answering("Strike");
			Riposte = Answering("Riposte");

			AbilityData Answering(string name)
			{
				return new AbilityData(
					name,
					abilityTriggerData: AbilityTriggerData.ForEvent(Tag("event.hit")),
					activationOwnedTags: Container("state.answering"),
					activationBlockedTags: Container("state.answering"),
					behaviorFactory: () => new GraphAbilityBehavior(wait));
			}

			Lesson = LessonIn(EffectVisibility.Default, Poise, Vigil);

			Loan = LoanOf("Loan", Answer, Brace);

			var rest = new EffectData(
				"Rest",
				new DurationData(
					DurationType.HasDuration,
					new ModifierMagnitude(MagnitudeCalculationType.ScalableFloat, new ScalableFloat(2))),
				effectComponents: [new ModifierTagsEffectComponent(Container("state.slowed"))]);
			var tiring = new AbilityData(
				"Tiring",
				cooldownEffects: [rest],
				behaviorFactory: () => new GraphAbilityBehavior(CommitOnce()),
				inputBinding: AbilityInputBinding.ForAction("right"));
			TiringLoan = LoanOf("Tiring loan", tiring);

			Ripples =
			[
				.. Enumerable.Range(1, 3).Select(x => new EffectData(
					$"Ripple {x}",
					new DurationData(
						DurationType.HasDuration,
						new ModifierMagnitude(MagnitudeCalculationType.ScalableFloat, new ScalableFloat(2))))),
			];
			Trinket = new AbilityData("Trinket", behaviorFactory: () => new GraphAbilityBehavior(wait));
			Graph vow = Wait(60);
			Vow = new AbilityData(
				"Vow",
				behaviorFactory: () => new GraphAbilityBehavior(vow),
				inputBinding: AbilityInputBinding.ForAction("right"));

			Lunge = new AbilityData(
				"Lunge",
				instancingPolicy: AbilityInstancingPolicy.PerExecution,
				behaviorFactory: () => new GraphAbilityBehavior(wait),
				inputBinding: AbilityInputBinding.ForAction("right"));
			Graph keepsake = PassOn();
			var ripple = new AbilityData(
				"Ripple",
				behaviorFactory: () => new GraphAbilityBehavior(keepsake),
				inputBinding: AbilityInputBinding.ForAction("right"));
			Graph lantern = WaitForPress("chant");
			Lantern = new AbilityData(
				"Lantern",
				behaviorFactory: () => new GraphAbilityBehavior(lantern),
				inputBinding: AbilityInputBinding.ForAction("right"));
			Stance = new AbilityData("Stance");
			Hold = new AbilityData(
				"Hold",
				behaviorFactory: () => new HoldBehavior(this),
				inputBinding: AbilityInputBinding.ForAction("right"));
			var siren = new Graph();
			siren.AddNode(new SchemeNode("start", x => OnSiren?.Invoke(x)));
			siren.AddConnection(new Connection(
				siren.EntryNode.OutputPorts[EntryNode.OutputPort],
				siren.Nodes[0].InputPorts[StateNode<StateNodeContext>.InputPort]));
			Siren = new AbilityData("Siren", behaviorFactory: () => new GraphAbilityBehavior(siren));
			Toll = new AbilityData("Toll", behaviorFactory: () => new TollBehavior());
			Peal = new AbilityData("Peal", behaviorFactory: () => new PealBehavior(this));
			Flare = new AbilityData("Flare", behaviorFactory: () => new GraphAbilityBehavior(SparkTwice()));
			Lookout = new AbilityData(
				"Lookout",
				behaviorFactory: () => new LookoutBehavior(this),
				inputBinding: AbilityInputBinding.ForAction("chant"));
			KeepsakeLoan = LoanOf("Keepsake loan", ripple, Hold);
			Graph watch = Watch();
			Sally = new AbilityData(
				"Sally",
				behaviorFactory: () => new GraphAbilityBehavior(watch),
				inputBinding: AbilityInputBinding.ForAction("right"));
			Charge = new AbilityData(
				"Charge",
				instancingPolicy: AbilityInstancingPolicy.PerExecution,
				behaviorFactory: () => new HoldBehavior(this));

			Echo = new AbilityData(
				"Echo",
				behaviorFactory: () => new EchoBehavior(this),
				inputBinding: AbilityInputBinding.ForAction("right"));
			Recoil = new AbilityData(
				"Recoil",
				abilityTriggerData: AbilityTriggerData.ForEvent<BlowData>(Tag("event.shove")),
				behaviorFactory: () => new RecoilBehavior(this),
				inputBinding: AbilityInputBinding.ForAction("right", static (_, _) => new BlowData(3, "own")));
			Startle = new AbilityData(
				"Startle",
				abilityTriggerData: AbilityTriggerData.ForEvent(Tag("event.shove")),
				behaviorFactory: () => new RecoilBehavior(this));
			Bequest = LoanOf("Bequest", Trinket);
			Idol = new AbilityData(
				"Idol",
				abilityTags: Container("ability.idol"),
				blockAbilitiesWithTag: Container("ability.idol"),
				behaviorFactory: () => new HoldBehavior(this));
			Shrine = new EffectData(
				"Shrine",
				new DurationData(DurationType.Infinite),
				effectComponents:
				[
					new GrantAbilityEffectComponent(
					[
						new GrantAbilityConfig(
							Idol,
							new ScalableInt(1),
							AbilityDeactivationPolicy.CancelImmediately,
							AbilityDeactivationPolicy.CancelImmediately,
							TryActivateOnGrant: true),
					]),
				]);
			Cleanse = new EffectData(
				"Cleanse",
				new DurationData(
					DurationType.HasDuration,
					new ModifierMagnitude(MagnitudeCalculationType.ScalableFloat, new ScalableFloat(2))),
				effectComponents: [new RemoveOtherEffectComponent([new EffectQuery(EffectDefinition: Slow)])]);
			Hurry = new EffectData(
				"Hurry",
				new DurationData(
					DurationType.HasDuration,
					new ModifierMagnitude(MagnitudeCalculationType.ScalableFloat, new ScalableFloat(2))),
				effectComponents:
				[
					new TargetTagRequirementsEffectComponent(
						new TagRequirements(IgnoreTags: Container("state.slowed"))),
				]);
			Rally = new EffectData(
				"Rally",
				new DurationData(DurationType.Infinite),
				[
					new Modifier(
						Morale,
						ModifierOperation.FlatBonus,
						new ModifierMagnitude(
							MagnitudeCalculationType.AttributeBased,
							attributeBasedFloat: new AttributeBasedFloat(
								new AttributeCaptureDefinition(Health, AttributeCaptureSource.Source, false),
								AttributeCalculationType.CurrentValue,
								new ScalableFloat(1),
								new ScalableFloat(0),
								new ScalableFloat(0)))),
				],
				effectComponents: [new FollowingComponent(this)]);
			Focus = new EffectData(
				"Focus",
				new DurationData(DurationType.Infinite),
				[
					new Modifier(
						Morale,
						ModifierOperation.FlatBonus,
						new ModifierMagnitude(MagnitudeCalculationType.ScalableFloat, new ScalableFloat(10))),
				],
				snapshotLevel: false,
				effectComponents:
				[
					new TargetTagRequirementsEffectComponent(
						ongoingTagRequirements: new TagRequirements(IgnoreTags: Container("state.slowed"))),
				]);
			var health = new AttributeCaptureDefinition(Health, AttributeCaptureSource.Source, false);
			Cloak = new EffectData(
				"Cloak",
				new DurationData(
					DurationType.HasDuration,
					new ModifierMagnitude(MagnitudeCalculationType.ScalableFloat, new ScalableFloat(2))),
				[Flat(Morale, 10)],
				stackingData: new StackingData(
					new ScalableInt(3),
					new ScalableInt(1),
					StackPolicy.AggregateByTarget,
					StackLevelPolicy.SegregateLevels,
					StackMagnitudePolicy.Sum,
					StackOverflowPolicy.DenyApplication,
					StackExpirationPolicy.ClearEntireStack,
					ApplicationRefreshPolicy: StackApplicationRefreshPolicy.NeverRefresh),
				effectComponents:
				[
					new TargetTagRequirementsEffectComponent(
						ongoingTagRequirements: new TagRequirements(IgnoreTags: Container("state.slowed"))),
				]);
			Boost = new EffectData(
				"Boost",
				new DurationData(DurationType.Infinite),
				[
					new Modifier(
						Morale,
						ModifierOperation.FlatBonus,
						new ModifierMagnitude(
							MagnitudeCalculationType.CustomCalculatorClass,
							customCalculationBasedFloat: new CustomCalculationBasedFloat(
								new BoostCalculator(() => Calculating?.Invoke()),
								new ScalableFloat(1),
								new ScalableFloat(0),
								new ScalableFloat(0)))),
				]);
			Awe = new EffectData(
				"Awe",
				new DurationData(DurationType.Infinite),
				[
					new Modifier(
						Morale,
						ModifierOperation.FlatBonus,
						new ModifierMagnitude(
							MagnitudeCalculationType.CustomCalculatorClass,
							customCalculationBasedFloat: new CustomCalculationBasedFloat(
								new CheerCalculator(
									health,
									AttributeCalculationType.CurrentValue,
									() => Calculating?.Invoke()),
								new ScalableFloat(1),
								new ScalableFloat(0),
								new ScalableFloat(0)))),
				]);
			Homage = new EffectData(
				"Homage",
				new DurationData(
					DurationType.HasDuration,
					new ModifierMagnitude(
						MagnitudeCalculationType.AttributeBased,
						attributeBasedFloat: new AttributeBasedFloat(
							health,
							AttributeCalculationType.CurrentValue,
							new ScalableFloat(0.1f),
							new ScalableFloat(0),
							new ScalableFloat(0)))));
			Grudge = Stacking("Grudge", StackPolicy.AggregateBySource, null);
			Embers = new EffectData(
				"Embers",
				new DurationData(
					DurationType.HasDuration,
					new ModifierMagnitude(MagnitudeCalculationType.ScalableFloat, new ScalableFloat(0.11f))),
				stackingData: Grudge.StackingData!.Value with
				{
					StackLimit = new ScalableInt(20),
					InitialStack = new ScalableInt(20),
					ExpirationPolicy = StackExpirationPolicy.RemoveSingleStackAndRefreshDuration,
				});
			Feud = Stacking("Feud", StackPolicy.AggregateByTarget, StackOwnerDenialPolicy.DenyIfDifferent);
			Oath = new EffectData(
				"Oath",
				new DurationData(DurationType.Infinite),
				[
					new Modifier(
						Morale,
						ModifierOperation.FlatBonus,
						new ModifierMagnitude(
							MagnitudeCalculationType.ScalableFloat,
							new ScalableFloat(10, new Curve([new CurveKey(1, 1), new CurveKey(4, 4)])))),
					new Modifier(
						Morale,
						ModifierOperation.FlatBonus,
						new ModifierMagnitude(
							MagnitudeCalculationType.SetByCaller,
							setByCallerFloat: new SetByCallerFloat(Tag("state.marked")))),
				]);
			Bleed = new EffectData(
				"Bleed",
				new DurationData(DurationType.HasDuration, OfSpeed(0.1f)),
				[new Modifier(Health, ModifierOperation.FlatBonus, OfSpeed(-0.02f))],
				periodicData: new PeriodicData(
					new ScalableFloat(0.25f),
					false,
					PeriodInhibitionRemovedPolicy.NeverReset));
			Mantle = Stacking(
				"Mantle",
				StackPolicy.AggregateByTarget,
				StackOwnerDenialPolicy.AlwaysAllow,
				new Modifier(
					Morale,
					ModifierOperation.FlatBonus,
					new ModifierMagnitude(
						MagnitudeCalculationType.ScalableFloat,
						new ScalableFloat(1, new Curve([new CurveKey(1, 1), new CurveKey(2, 2)])))));

			Legacy = Inheriting("Legacy", snapshot: true);
			Tribute = Inheriting("Tribute", snapshot: false);

			EffectData Inheriting(string name, bool snapshot)
			{
				return Stacking(
					name,
					StackPolicy.AggregateByTarget,
					StackOwnerDenialPolicy.AlwaysAllow,
					new Modifier(
						Morale,
						ModifierOperation.FlatBonus,
						new ModifierMagnitude(
							MagnitudeCalculationType.AttributeBased,
							attributeBasedFloat: new AttributeBasedFloat(
								new AttributeCaptureDefinition(Health, AttributeCaptureSource.Source, snapshot),
								AttributeCalculationType.CurrentValue,
								new ScalableFloat(1),
								new ScalableFloat(0),
								new ScalableFloat(0)))),
					new Modifier(
						Morale,
						ModifierOperation.FlatBonus,
						new ModifierMagnitude(
							MagnitudeCalculationType.SetByCaller,
							setByCallerFloat: new SetByCallerFloat(Tag("state.marked"), snapshot))));
			}

			Heirloom = new EffectData(
				"Heirloom",
				new DurationData(DurationType.Infinite),
				stackingData: Mantle.StackingData,
				effectComponents: [.. Bequest.EffectComponents]);

			Shoot = new AbilityData(
				"Shoot",
				behaviorFactory: () => new ShootBehavior(this),
				inputBinding: AbilityInputBinding.ForAction("shoot"));
			ServerVolley = new AbilityData(
				"Server volley",
				behaviorFactory: () => new ShootBehavior(this),
				inputBinding: AbilityInputBinding.ForAction("volley"),
				serverOnly: true);
			Volley = new AbilityData(
				"Volley",
				behaviorFactory: () => new ShootBehavior(this),
				inputBinding: AbilityInputBinding.ForAction("volley"));

			Graph guard = Parry();
			Guard = new AbilityData(
				"Guard",
				behaviorFactory: () => new GraphAbilityBehavior(guard),
				inputBinding: AbilityInputBinding.ForAction("guard"));

			Graph mentor = Lending(Strike);
			Mentor = new AbilityData("Mentor", behaviorFactory: () => new GraphAbilityBehavior(mentor));

			Registry.Register(AssetKind.Scene, "uid://player", "Player");
			Registry.Register(AssetKind.Effect, "uid://lesson", Lesson);
			Registry.Register(AssetKind.Effect, "uid://slow", Slow);
			Registry.Register(AssetKind.Effect, "uid://boost", Boost);
			Registry.Register(
				AssetKind.EffectContext,
				"float",
				EffectContextCodec.For(
					static (writer, data) => writer.WriteFloat(data),
					static reader => reader.ReadFloat()));
			Registry.Register(AssetKind.Effect, "uid://cloak", Cloak);
			Registry.Register(AssetKind.Effect, "uid://awe", Awe);
			Registry.Register(AssetKind.Effect, "uid://homage", Homage);
			Registry.Register(AssetKind.Effect, "uid://hurt", Hurt);
			Registry.Register(AssetKind.Effect, "uid://dashing", Dashing);
			Registry.Register(AssetKind.Effect, "uid://burning", Burning);
			Registry.Register(AssetKind.Effect, "uid://pulse", Pulse);
			Registry.Register(AssetKind.Effect, "uid://daze", Daze);
			Registry.Register(AssetKind.Effect, "uid://shout", Shout);
			Registry.Register(AssetKind.Effect, "uid://loan", Loan);
			Registry.Register(AssetKind.Effect, "uid://tiring-loan", TiringLoan);
			Registry.Register(AssetKind.Effect, "uid://rest", rest);
			Registry.Register(AssetKind.Effect, "uid://keepsake-loan", KeepsakeLoan);
			Registry.Register(AssetKind.Effect, "uid://bequest", Bequest);
			Registry.Register(AssetKind.Effect, "uid://heirloom", Heirloom);
			Registry.Register(AssetKind.Effect, "uid://shrine", Shrine);
			Registry.Register(AssetKind.Effect, "uid://cleanse", Cleanse);
			Registry.Register(AssetKind.Effect, "uid://hurry", Hurry);
			Registry.Register(AssetKind.Effect, "uid://rally", Rally);
			Registry.Register(AssetKind.Effect, "uid://focus", Focus);
			Registry.Register(AssetKind.Effect, "uid://grudge", Grudge);
			Registry.Register(AssetKind.Effect, "uid://embers", Embers);
			Registry.Register(AssetKind.Effect, "uid://feud", Feud);
			Registry.Register(AssetKind.Effect, "uid://mantle", Mantle);
			Registry.Register(AssetKind.Effect, "uid://legacy", Legacy);
			Registry.Register(AssetKind.Effect, "uid://tribute", Tribute);
			Registry.Register(AssetKind.Effect, "uid://oath", Oath);
			Registry.Register(AssetKind.Effect, "uid://bleed", Bleed);

			for (int i = 0; i < Ripples.Length; i++)
			{
				Registry.Register(AssetKind.Effect, $"uid://ripple-{i}", Ripples[i]);
			}

			Registry.Register(AssetKind.Ability, "uid://ripple", ripple);
			Registry.Register(AssetKind.Ability, "uid://hold", Hold);
			Registry.Register(AssetKind.Ability, "uid://lookout", Lookout);
			Registry.Register(AssetKind.Ability, "uid://toll", Toll);
			Registry.Register(AssetKind.Ability, "uid://peal", Peal);
			Registry.Register(AssetKind.Ability, "uid://flare", Flare);
			Registry.Register(AssetKind.Ability, "uid://siren", Siren);
			Registry.Register(AssetKind.Ability, "uid://stance", Stance);
			Registry.Register(AssetKind.Ability, "uid://vow", Vow);
			Registry.Register(AssetKind.Ability, "uid://lantern", Lantern);
			Registry.Register(AssetKind.Ability, "uid://echo", Echo);
			Registry.Register(AssetKind.Ability, "uid://mentor", Mentor);
			Registry.Register(AssetKind.Ability, "uid://trinket", Trinket);
			Registry.Register(AssetKind.Ability, "uid://idol", Idol);
			Registry.Register(AssetKind.Ability, "uid://lunge", Lunge);
			Registry.Register(AssetKind.Ability, "uid://tiring", tiring);
			Registry.Register(AssetKind.Ability, "uid://dash", Dash);
			Registry.Register(AssetKind.Ability, "uid://chant", Chant);
			Registry.Register(AssetKind.Ability, "uid://flinch", Flinch);
			Registry.Register(AssetKind.Ability, "uid://sparks", Sparks);
			Registry.Register(AssetKind.Ability, "uid://poise", Poise);
			Registry.Register(AssetKind.Ability, "uid://shy", Shy);
			Registry.Register(AssetKind.Ability, "uid://gift", Gift);
			Registry.Register(AssetKind.Ability, "uid://vigil", Vigil);
			Registry.Register(AssetKind.Ability, "uid://strike", Strike);
			Registry.Register(AssetKind.Ability, "uid://riposte", Riposte);
			Registry.Register(AssetKind.Ability, "uid://brace", Brace);
			Registry.Register(AssetKind.Ability, "uid://answer", Answer);
			Registry.Register(AssetKind.Ability, "uid://alert", Alert);
			Registry.Register(AssetKind.Ability, "uid://guard", Guard);
			Registry.Register(AssetKind.Ability, "uid://shoot", Shoot);
			Registry.Register(AssetKind.Ability, "uid://server-volley", ServerVolley);
			Registry.Register(AssetKind.Ability, "uid://volley", Volley);
			Registry.Register(AssetKind.Ability, "uid://recoil", Recoil);
			Registry.Register(AssetKind.Ability, "uid://startle", Startle);
			Registry.Register(AssetKind.Ability, "uid://charge", Charge);
			Registry.Register(AssetKind.Ability, "uid://burden", Burden);
			Registry.Register(AssetKind.Ability, "uid://sally", Sally);
			Registry.Register(AssetKind.Projectile, "uid://ball", Ball);
			Registry.Register(
				AssetKind.ActivationData,
				"blow",
				ActivationDataCodec.For(
					static (writer, data) =>
					{
						writer.WriteVarInt(data.Force);
						writer.WriteString(data.From);
					},
					static reader => new BlowData((int)reader.ReadVarInt(), reader.ReadString())));
			Registry.Register(
				AssetKind.ActivationData,
				"parcel",
				ActivationDataCodec.For(
					static (writer, parcel) => writer.WriteQuantized(parcel.Weight, 0.5f),
					static reader => new Parcel(reader.ReadQuantized(0.5f))));

			// Aligned to whole bytes, wherever in the packet the data is.
			Registry.Register(
				AssetKind.ActivationData,
				"purse",
				ActivationDataCodec.For(
					static (writer, purse) =>
					{
						writer.WriteBool(purse is not null);
						writer.Align();
						writer.WriteVarInt(purse?.Coins ?? 0);
					},
					static reader =>
					{
						bool isThere = reader.ReadBool();
						reader.Align();
						int coins = (int)reader.ReadVarInt();
						return isThere ? new Purse { Coins = coins } : null;
					}));
			Registry.Register(
				AssetKind.ActivationData,
				"toll",
				ActivationDataCodec.For(
					static (writer, toll) => writer.WriteVarInt(toll.Coins),
					static reader => new Toll((int)reader.ReadVarInt())));
			Registry.Register(
				AssetKind.ActivationData,
				"heavy toll",
				ActivationDataCodec.For(
					static (writer, toll) => writer.WriteVarInt(toll.Coins),
					static reader => new HeavyToll((int)reader.ReadVarInt(), 0)));
			Registry.Register(
				AssetKind.ActivationData,
				"unwritable",
				ActivationDataCodec.For(
					static (_, _) => throw new InvalidOperationException("This data can't be written."),
					static _ => new UnwritableData(0)));

			// Reads a flag more than was written.
			Registry.Register(
				AssetKind.ActivationData,
				"short",
				ActivationDataCodec.For(static (_, _) => { }, static reader => new ShortData(reader.ReadBool())));
			Registry.Seal();
		}

		public static Graph Lending(AbilityData ability, NodeRegion region = NodeRegion.None)
		{
			var graph = new Graph();
			var lend = new GrantAbilityNode { Region = region };
			graph.AddNode(lend);
			graph.VariableDefinitions.DefineObjectVariable("ability", ability);
			graph.VariableDefinitions.DefineObjectProperty("owner", new AbilityOwnerResolver());
			lend.BindInput(GrantAbilityNode.AbilityDataInput, "ability");
			lend.BindInput(GrantAbilityNode.SourceInput, "owner");
			graph.AddConnection(new Connection(
				graph.EntryNode.OutputPorts[EntryNode.OutputPort],
				lend.InputPorts[StateNode<GrantAbilityNodeContext>.InputPort]));
			return graph;
		}

		public Graph Scheming(string when, Action<Player> act)
		{
			Graph graph = Glow();
			Node scheme = when is "action" or "disabling" ? new SchemeActionNode(when, act) : new SchemeNode(when, act);
			scheme.Region = NodeRegion.ServerOnly;
			graph.AddNode(scheme);
			graph.AddConnection(new Connection(
				when == "disabling"
					? graph.Nodes[0].OutputPorts[StateNode<StateNodeContext>.SubgraphPort]
					: graph.EntryNode.OutputPorts[EntryNode.OutputPort],
				scheme.InputPorts[0]));
			return graph;
		}

		public Tag Tag(string name)
		{
			return Forge.Tags.Tag.RequestTag(Tags, name);
		}

		// Applies the grudge and the feud from the owner of each bequest.
		public void HoldGrudges(Player player)
		{
			foreach (ActiveEffectHandle bequest in player.EffectsManager.GetActiveEffects()
				.Where(x => x.Effect!.EffectData == Bequest)
				.ToArray())
			{
				player.EffectsManager.ApplyEffect(new Effect(Grudge, bequest.Effect!.Ownership));
				player.EffectsManager.ApplyEffect(new Effect(Feud, bequest.Effect.Ownership));
			}
		}

		// A part of its source's speed as the effect was applied.
		private static ModifierMagnitude OfSpeed(float part)
		{
			return new ModifierMagnitude(
				MagnitudeCalculationType.AttributeBased,
				attributeBasedFloat: new AttributeBasedFloat(
					new AttributeCaptureDefinition(Speed, AttributeCaptureSource.Source),
					AttributeCalculationType.CurrentValue,
					new ScalableFloat(part),
					new ScalableFloat(0),
					new ScalableFloat(0)));
		}

		private static Modifier Flat(string attribute, int amount)
		{
			return new Modifier(
				attribute,
				ModifierOperation.FlatBonus,
				new ModifierMagnitude(MagnitudeCalculationType.ScalableFloat, new ScalableFloat(amount)));
		}

		private static EffectData LoanOf(string name, params AbilityData[] abilities)
		{
			return new EffectData(
				name,
				new DurationData(DurationType.Infinite),
				effectComponents:
				[
					new GrantAbilityEffectComponent(
					[
						.. abilities.Select(x => new GrantAbilityConfig(
							x,
							new ScalableInt(1),
							AbilityDeactivationPolicy.CancelImmediately,
							AbilityDeactivationPolicy.CancelImmediately,
							false,
							false,
							LevelComparison.None)),
					]),
				]);
		}

		private static Graph CommitOnce()
		{
			var graph = new Graph();
			var commit = new TryCommitAbilityNode();
			graph.AddNode(commit);
			graph.AddConnection(new Connection(
				graph.EntryNode.OutputPorts[EntryNode.OutputPort],
				commit.InputPorts[ConditionNode.InputPort]));
			return graph;
		}

		private static Graph WaitForPress(string action)
		{
			var graph = new Graph();
			var wait = new InputActionNode(action, deactivateOnPressed: true);
			graph.AddNode(wait);
			graph.AddConnection(new Connection(
				graph.EntryNode.OutputPorts[EntryNode.OutputPort],
				wait.InputPorts[StateNode<InputActionNodeContext>.InputPort]));
			return graph;
		}

		private static Graph Wait(double seconds = 0.5)
		{
			var graph = new Graph();
			var wait = new TimerNode();
			graph.AddNode(wait);
			graph.VariableDefinitions.DefineProperty(
				"length", new VariantResolver(new Variant128(seconds), typeof(double)));
			wait.BindInput(TimerNode.DurationInput, "length");
			graph.AddConnection(new Connection(
				graph.EntryNode.OutputPorts[EntryNode.OutputPort],
				wait.InputPorts[StateNode<StateNodeContext>.InputPort]));
			return graph;
		}

		private EffectData Stacking(
			string name,
			StackPolicy policy,
			StackOwnerDenialPolicy? ownerDenial,
			params Modifier[] modifiers)
		{
			bool isHandedOver = ownerDenial == StackOwnerDenialPolicy.AlwaysAllow;
			return new EffectData(
				name,
				new DurationData(
					DurationType.HasDuration,
					new ModifierMagnitude(MagnitudeCalculationType.ScalableFloat, new ScalableFloat(2))),
				modifiers,
				stackingData: new StackingData(
					new ScalableInt(3),
					new ScalableInt(1),
					policy,
					StackLevelPolicy.SegregateLevels,
					StackMagnitudePolicy.DontStack,
					StackOverflowPolicy.DenyApplication,
					StackExpirationPolicy.ClearEntireStack,
					ownerDenial,
					isHandedOver ? StackOwnerOverridePolicy.Override : null,
					isHandedOver ? StackOwnerOverrideStackCountPolicy.IncreaseStacks : null,
					ApplicationRefreshPolicy: StackApplicationRefreshPolicy.NeverRefresh),
				effectComponents: [new FollowingComponent(this)]);
		}

		// What it applies, grants and starts comes from the run's own source, named in each way a graph can.
		private Graph PassOn()
		{
			var graph = new Graph();
			GraphVariableDefinitions definitions = graph.VariableDefinitions;
			var second = new ObjectVariableResolver<ActiveEffectHandle>("second");
			definitions.DefineObjectVariable<ActiveEffectHandle>("second");
			definitions.DefineObjectProperty("owner", new AbilityOwnerResolver());
			definitions.DefineObjectProperty("source", new AbilitySourceResolver());
			definitions.DefineObjectVariable("poise", Poise);
			definitions.DefineObjectVariable("trinket", Trinket);
			definitions.DefineObjectProperty("ripple 0", new EffectFromDataResolver(Ripples[0]));
			definitions.DefineObjectProperty("ripple 1", new EffectFromDataResolver(
				Ripples[1],
				ownershipResolver: new OwnershipResolver(new AbilitySourceResolver(), new AbilitySourceResolver())));
			definitions.DefineObjectProperty("ripple 2", new EffectFromDataResolver(
				Ripples[2],
				ownershipResolver: new OwnershipResolver(
					new ActiveEffectOwnerResolver(second),
					new ActiveEffectSourceResolver(second))));
			OutputPort last = graph.EntryNode.OutputPorts[EntryNode.OutputPort];

			for (int i = 0; i < Ripples.Length; i++)
			{
				var apply = new ApplyEffectNode();
				graph.AddNode(apply);
				apply.BindInput(ApplyEffectNode.EffectInput, $"ripple {i}");
				apply.BindInput(ApplyEffectNode.TargetInput, "owner");

				if (i == 1)
				{
					apply.BindOutput(ApplyEffectNode.ActiveEffectOutput, "second");
				}

				graph.AddConnection(new Connection(last, apply.InputPorts[ActionNode.InputPort]));
				last = apply.OutputPorts[ActionNode.OutputPort];
			}

			var forGood = new GrantAbilityPermanentlyNode();
			graph.AddNode(forGood);
			forGood.BindInput(GrantAbilityPermanentlyNode.AbilityDataInput, "trinket");
			forGood.BindInput(GrantAbilityPermanentlyNode.SourceInput, "source");
			graph.AddConnection(new Connection(last, forGood.InputPorts[ActionNode.InputPort]));
			var whileActive = new GrantAbilityNode();
			graph.AddNode(whileActive);
			whileActive.BindInput(GrantAbilityNode.AbilityDataInput, "poise");
			whileActive.BindInput(GrantAbilityNode.SourceInput, "source");
			graph.AddConnection(new Connection(
				forGood.OutputPorts[ActionNode.OutputPort],
				whileActive.InputPorts[StateNode<GrantAbilityNodeContext>.InputPort]));
			var start = new TryActivateAbilityNode();
			graph.AddNode(start);
			definitions.DefineObjectProperty(
				"own trinket",
				new GetAbilityHandleResolver(Trinket, sourceResolver: new AbilitySourceResolver()));
			start.BindInput(TryActivateAbilityNode.AbilityInput, "own trinket");
			graph.AddConnection(new Connection(
				forGood.OutputPorts[ActionNode.OutputPort],
				start.InputPorts[ConditionNode.InputPort]));
			return graph;
		}

		private Graph Watch()
		{
			var graph = new Graph();
			var listener = new EventListenerNode();
			var spark = new CountedSparkNode(Log);
			graph.AddNode(listener);
			graph.AddNode(spark);
			graph.VariableDefinitions.DefineObjectVariable("blow", Tag("event.blow"));
			graph.VariableDefinitions.DefineObjectProperty("owner", new AbilityOwnerResolver());
			graph.VariableDefinitions.DefineProperty("level", new AbilityLevelResolver());
			listener.BindInput(EventListenerNode.EventTagInput, "blow");
			listener.BindInput(EventListenerNode.ListenOnInput, "owner");
			spark.BindInput(CountedSparkNode.CountInput, "level");
			graph.AddConnection(new Connection(
				graph.EntryNode.OutputPorts[EntryNode.OutputPort],
				listener.InputPorts[StateNode<EventListenerNodeContext>.InputPort]));
			graph.AddConnection(new Connection(
				listener.OutputPorts[EventListenerNode.OnEventPort],
				spark.InputPorts[ActionNode.InputPort]));
			return graph;
		}

		private Graph Parry()
		{
			var graph = new Graph();
			var listener = new EventListenerNode();
			var spark = new CountedSparkNode(Log);
			var wait = new TimerNode();
			var count = new SetVariableNode();
			graph.AddNode(listener);
			graph.AddNode(spark);
			graph.AddNode(wait);
			graph.AddNode(count);
			graph.VariableDefinitions.DefineObjectVariable("blow", Tag("event.blow"));
			graph.VariableDefinitions.DefineVariable("blows", 0);
			graph.VariableDefinitions.DefineProperty(
				"length", new VariantResolver(new Variant128(0.75), typeof(double)));
			graph.VariableDefinitions.DefineProperty("seven", new VariantResolver(new Variant128(7), typeof(int)));
			wait.BindInput(TimerNode.DurationInput, "length");
			count.BindInput(SetVariableNode.SourceInput, "seven");
			count.BindOutput(SetVariableNode.TargetOutput, "blows");
			spark.BindInput(CountedSparkNode.CountInput, "blows");
			graph.VariableDefinitions.DefineObjectProperty("owner", new AbilityOwnerResolver());
			listener.BindInput(EventListenerNode.EventTagInput, "blow");
			listener.BindInput(EventListenerNode.ListenOnInput, "owner");
			graph.AddConnection(new Connection(
				graph.EntryNode.OutputPorts[EntryNode.OutputPort],
				listener.InputPorts[StateNode<EventListenerNodeContext>.InputPort]));
			graph.AddConnection(new Connection(
				listener.OutputPorts[EventListenerNode.OnEventPort],
				spark.InputPorts[ActionNode.InputPort]));

			// What the run sets on its own tick, between two blows.
			graph.AddConnection(new Connection(
				graph.EntryNode.OutputPorts[EntryNode.OutputPort],
				wait.InputPorts[StateNode<StateNodeContext>.InputPort]));
			graph.AddConnection(new Connection(
				wait.OutputPorts[TimerNode.OnTimerEndPort],
				count.InputPorts[ActionNode.InputPort]));
			return graph;
		}

		private Graph SparkOnce()
		{
			var graph = new Graph();
			var spark = new SparkNode(Log);
			graph.AddNode(spark);
			graph.AddConnection(new Connection(
				graph.EntryNode.OutputPorts[EntryNode.OutputPort],
				spark.InputPorts[ActionNode.InputPort]));
			return graph;
		}

		private Graph SparkTwice()
		{
			var graph = new Graph();
			var first = new SparkNode(Log) { Region = SparkRegion };
			var wait = new TimerNode();
			var second = new SparkNode(Log) { Region = SparkRegion };
			graph.AddNode(first);
			graph.AddNode(wait);
			graph.AddNode(second);
			graph.VariableDefinitions.DefineProperty(
				"length", new VariantResolver(new Variant128(SparkWait), typeof(double)));
			wait.BindInput(TimerNode.DurationInput, "length");
			graph.AddConnection(new Connection(
				graph.EntryNode.OutputPorts[EntryNode.OutputPort],
				first.InputPorts[ActionNode.InputPort]));
			graph.AddConnection(new Connection(
				graph.EntryNode.OutputPorts[EntryNode.OutputPort],
				wait.InputPorts[StateNode<StateNodeContext>.InputPort]));
			graph.AddConnection(new Connection(
				wait.OutputPorts[TimerNode.OnTimerEndPort],
				second.InputPorts[ActionNode.InputPort]));
			return graph;
		}

		private Graph Glow()
		{
			var graph = new Graph();
			var glow = new GlowNode(Log, 0.5);
			graph.AddNode(glow);
			graph.AddConnection(new Connection(
				graph.EntryNode.OutputPorts[EntryNode.OutputPort],
				glow.InputPorts[StateNode<StateNodeContext>.InputPort]));
			return graph;
		}

		private Graph Spark()
		{
			var graph = new Graph();
			var spark = new SparkNode(Log);
			var summon = new SummonNode(Log);
			var wait = new TimerNode();
			var muster = new GlowNode(Log, 0.25) { Region = NodeRegion.ServerOnly };
			var count = new SetVariableNode { Region = NodeRegion.ServerOnly };
			graph.AddNode(spark);
			graph.AddNode(summon);
			graph.AddNode(wait);
			graph.AddNode(muster);
			graph.AddNode(count);
			graph.VariableDefinitions.DefineProperty(
				"length", new VariantResolver(new Variant128(0.5), typeof(double)));
			graph.VariableDefinitions.DefineProperty("seven", new VariantResolver(new Variant128(7), typeof(int)));
			graph.VariableDefinitions.DefineVariable("mustered", 0);
			wait.BindInput(TimerNode.DurationInput, "length");
			count.BindInput(SetVariableNode.SourceInput, "seven");
			count.BindOutput(SetVariableNode.TargetOutput, "mustered");
			graph.AddConnection(new Connection(
				graph.EntryNode.OutputPorts[EntryNode.OutputPort],
				spark.InputPorts[ActionNode.InputPort]));
			graph.AddConnection(new Connection(
				spark.OutputPorts[ActionNode.OutputPort],
				summon.InputPorts[ActionNode.InputPort]));
			graph.AddConnection(new Connection(
				summon.OutputPorts[ActionNode.OutputPort],
				wait.InputPorts[StateNode<StateNodeContext>.InputPort]));
			graph.AddConnection(new Connection(
				summon.OutputPorts[ActionNode.OutputPort],
				muster.InputPorts[StateNode<StateNodeContext>.InputPort]));
			graph.AddConnection(new Connection(
				summon.OutputPorts[ActionNode.OutputPort],
				count.InputPorts[ActionNode.InputPort]));
			return graph;
		}

		private TagContainer Container(string tag)
		{
			return new TagContainer(Tags, [Tag(tag)]);
		}
	}

	// Dashes for the length of its effect, then ends: a coded behavior that takes part in snapshots.
	private sealed class ShootContext : BehaviorContext
	{
		public int Ticks { get; set; }
	}

	private sealed class ShootBehavior(Assets assets) : RollbackBehavior<ShootContext>
	{
		public override void OnStarted(AbilityBehaviorContext context)
		{
			base.OnStarted(context);
			var owner = (Player)context.Owner;
			owner.Shots.Launch(assets.Ball, owner.Position, new Vector3(4, 0, 0));
		}

		public override void OnEnded(AbilityBehaviorContext context)
		{
		}

		public override void OnFixedUpdate(double deltaTime)
		{
			if (++Context.Ticks >= 1)
			{
				Context.Ability?.InstanceHandle.End();
			}
		}
	}

	private sealed class BoostCalculator(Action calculating) : CustomModifierMagnitudeCalculator
	{
		public override float CalculateBaseMagnitude(
			Effect effect,
			IForgeEntity target,
			EffectEvaluatedData? effectEvaluatedData)
		{
			calculating();
			return effectEvaluatedData!.TryGetContextData(out float data) ? data : 0;
		}
	}

	private sealed class CheerCalculator : CustomModifierMagnitudeCalculator
	{
		private readonly AttributeCaptureDefinition _health;

		private readonly AttributeCalculationType _later;

		private readonly Action? _calculating;

		public CheerCalculator(
			AttributeCaptureDefinition health,
			AttributeCalculationType later,
			Action? calculating = null)
		{
			_health = health;
			_later = later;
			_calculating = calculating;
			AttributesToCapture.Add(health);
		}

		public override float CalculateBaseMagnitude(
			Effect effect,
			IForgeEntity target,
			EffectEvaluatedData? effectEvaluatedData)
		{
			_calculating?.Invoke();
			return CaptureAttributeMagnitude(
				_health,
				effect,
				target,
				effectEvaluatedData,
				effect.Level == 1 ? AttributeCalculationType.CurrentValue : _later,
				_later == AttributeCalculationType.MagnitudeEvaluatedUpToChannel ? 1 : 0);
		}
	}

	private sealed class CheerExecution : CustomExecution
	{
		private readonly AttributeCaptureDefinition _health;

		public CheerExecution(AttributeCaptureDefinition health)
		{
			_health = health;
			AttributesToCapture.Add(health);
		}

		public override ModifierEvaluatedData[] EvaluateExecution(
			Effect effect,
			IForgeEntity target,
			EffectEvaluatedData? effectEvaluatedData)
		{
			return
			[
				new ModifierEvaluatedData(
					target.Attributes[Morale],
					ModifierOperation.FlatBonus,
					CaptureAttributeMagnitude(_health, effect, target, effectEvaluatedData)),
			];
		}
	}

	private sealed class FollowingComponent(Assets assets) : IEffectComponent
	{
		public AttributeCaptureSource WatchedAttributeSource
		{
			get
			{
				assets.Watched?.Invoke();
				return AttributeCaptureSource.Target;
			}
		}

		public void OnOwnershipChanged(IForgeEntity target, in ActiveEffectEvaluatedData activeEffectEvaluatedData)
		{
			assets.Followed?.Invoke(activeEffectEvaluatedData.EffectEvaluatedData.Effect.Ownership.Source);
			assets.FollowedWith?.Invoke(activeEffectEvaluatedData.EffectEvaluatedData);
		}
	}

	private sealed class EchoBehavior(Assets assets) : RollbackBehavior<ShootContext>
	{
		public override void OnStarted(AbilityBehaviorContext context)
		{
			base.OnStarted(context);
			assets.OnEcho?.Invoke((Player)context.Owner);
			context.InstanceHandle.End();
		}

		public override void OnEnded(AbilityBehaviorContext context)
		{
		}
	}

	// Rolls as it starts, and notes what it got the first time.
	private sealed class RollBehavior(List<double> rolls) : RollbackBehavior<ShootContext>
	{
		public override void OnStarted(AbilityBehaviorContext context)
		{
			base.OnStarted(context);
			rolls.Add(((Player)context.Owner).Random!.NextDouble());
			context.InstanceHandle.End();
		}

		public override void OnEnded(AbilityBehaviorContext context)
		{
		}
	}

	private sealed record BlowData(int Force, string From);

	private sealed class Parcel(float weight)
	{
		public float Weight { get; } = weight;
	}

	private sealed class Purse
	{
		public int Coins { get; set; }

		public override string ToString()
		{
			return $"{Coins}";
		}
	}

	private record Toll(int Coins);

	private sealed record HeavyToll(int Coins, int Weight) : Toll(Coins);

	private sealed record UnsentData(int Value);

	private sealed record ShortData(bool Value);

	private sealed record UnwritableData(int Value);

	private sealed class RecoilBehavior(Assets assets) : RollbackBehavior<ShootContext>, IAbilityBehavior<BlowData>
	{
		public override void OnStarted(AbilityBehaviorContext context)
		{
			base.OnStarted(context);
			assets.Log.Add($"untyped {context.UntypedData}");

			if (context.UntypedData is Purse purse)
			{
				purse.Coins++;
			}
		}

		public void OnStarted(AbilityBehaviorContext context, BlowData data)
		{
			base.OnStarted(context);
			assets.Log.Add($"typed {data}");
		}

		public override void OnEnded(AbilityBehaviorContext context)
		{
		}
	}

	private sealed class ActComponent(Action act) : IEffectComponent
	{
		public void OnEffectApplied(IForgeEntity target, in EffectEvaluatedData effectEvaluatedData)
		{
			act();
		}
	}

	private sealed class ActBehavior(Action act) : IAbilityBehavior
	{
		public void OnStarted(AbilityBehaviorContext context)
		{
			act();
			context.InstanceHandle.End();
		}

		public void OnEnded(AbilityBehaviorContext context)
		{
		}
	}

	private sealed class HoldBehavior(Assets assets) : RollbackBehavior<ShootContext>
	{
		public override void OnStarted(AbilityBehaviorContext context)
		{
			base.OnStarted(context);
			assets.Held = context;
			assets.Charges.Add(context);
		}

		public override void OnEnded(AbilityBehaviorContext context)
		{
		}
	}

	private sealed class PealBehavior(Assets assets) : RollbackBehavior<ShootContext>
	{
		public override void OnEnded(AbilityBehaviorContext context)
		{
		}

		public override void OnFixedUpdate(double deltaTime)
		{
			AbilityBehaviorContext run = Context.Ability!;
			Context.Ticks++;

			if (Context.Ticks == assets.Peals.At)
			{
				run.Owner.CuesManager.ExecuteCue(assets.Tag("cue.dash"), run.Owner, null);
			}

			if (Context.Ticks == assets.Peals.EndsAt)
			{
				run.InstanceHandle.End();
			}
		}
	}

	private sealed class TollBehavior : RollbackBehavior<ShootContext>
	{
		public const int Ticks = 8;

		public override void OnEnded(AbilityBehaviorContext context)
		{
		}

		public override void OnFixedUpdate(double deltaTime)
		{
			if (++Context.Ticks == Ticks)
			{
				Context.Ability!.InstanceHandle.End();
			}
		}
	}

	private sealed class LookoutBehavior(Assets assets) : RollbackBehavior<ShootContext>
	{
		public int Watched => Context.Ticks;

		public override void OnStarted(AbilityBehaviorContext context)
		{
			base.OnStarted(context);
			assets.Watcher = this;
		}

		public override void OnEnded(AbilityBehaviorContext context)
		{
		}

		public override void OnFixedUpdate(double deltaTime)
		{
			var owner = (Player)Context.Ability!.Owner;

			if (new[] { assets.Hold, assets.Toll, assets.Charge }.Any(x => Find(owner, x)?.IsActive == true))
			{
				Context.Ticks++;
			}
		}
	}

	// One whose range goes as far as a number does.
	private sealed class WideAttributeSet : AttributeSet
	{
		public EntityAttribute Wealth { get; }

		public WideAttributeSet()
		{
			Wealth = InitializeAttribute(nameof(Wealth), 1_000_000_000, 0, 2_000_000_000);
		}
	}

	// A wall the balls end on, at an X of its own on each machine.
	private sealed class ShotWall : IShotHost
	{
		public float At { get; set; } = float.MaxValue;

		public ShotStep Fly(in ProjectileFlight flight, Vector3 start, Vector3 finish)
		{
			return finish.X - flight.Origin.X >= At
				? ShotStep.Impact(flight.Origin with { X = flight.Origin.X + At })
				: ShotStep.Flying;
		}
	}

	private sealed class DashBehavior(Assets assets) : ISnapshotAbilityBehavior
	{
		private const int Ticks = 15;

		private AbilityBehaviorContext? _context;

		private int _ticks;

		public void OnStarted(AbilityBehaviorContext context)
		{
			_context = context;
			_ticks = 0;
			context.Owner.CuesManager.ExecuteCue(assets.Tag("cue.dash"), context.Owner, null);
			context.Owner.EffectsManager.ApplyEffect(
				new Effect(assets.Dashing, new EffectOwnership(context.Owner, context.Owner)));
		}

		public void OnEnded(AbilityBehaviorContext context)
		{
			_context = null;
		}

		public void OnFixedUpdate(double deltaTime)
		{
			if (++_ticks >= Ticks)
			{
				_context?.InstanceHandle.End();
			}
		}

		public object? CaptureSnapshot()
		{
			return assets.FailsCapture
				? throw new InvalidOperationException("The dash can't be captured.")
				: (_ticks, _context);
		}

		public void RestoreSnapshot(object? snapshot)
		{
			(_ticks, _context) = ((int, AbilityBehaviorContext?))snapshot!;
		}

		public void DropRun()
		{
			_context = null;
		}
	}

	private sealed class GlowContext : StateNodeContext
	{
		public double Elapsed { get; set; }
	}

	// A presentation state that shows something for as long as it lasts, counted in fixed steps from activation.
	private sealed class GlowNode(List<string> log, double length) : StateNode<GlowContext>
	{
		public override NodeNetworkKind NetworkKind => NodeNetworkKind.Presentation;

		protected override void OnActivate(GraphContext graphContext)
		{
			GlowContext context = graphContext.GetNodeContext<GlowContext>(NodeID);
			context.Elapsed = 0;
			log.Add($"glow on {context.ActivationReason}");
		}

		protected override void OnDeactivate(GraphContext graphContext)
		{
			log.Add("glow off");
		}

		protected override void OnFixedUpdate(double deltaTime, GraphContext graphContext)
		{
			GlowContext context = graphContext.GetNodeContext<GlowContext>(NodeID);
			context.Elapsed += deltaTime;

			if (context.Elapsed >= length - 1e-9)
			{
				DeactivateNode(graphContext);
			}
		}

		protected override object? OnPresentationActivated(GraphContext graphContext)
		{
			log.Add("glow shown");
			return null;
		}

		protected override void OnPresentationDeactivated(object? presentation)
		{
			log.Add("glow hidden");
		}
	}

	// A presentation action that shows a spark once, and notes when it runs again for a correction instead. In a Client
	// Only region it needs no kind of its own.
	private sealed class SparkNode(List<string> log) : ActionNode
	{
		public override NodeNetworkKind NetworkKind =>
			Region == NodeRegion.ClientOnly ? NodeNetworkKind.Simulation : NodeNetworkKind.Presentation;

		protected override void Execute(GraphContext graphContext)
		{
			log.Add(graphContext.IsCorrecting ? "spark again while correcting" : "spark");
		}
	}

	// Does something as it starts, is updated for the only time or ends.
	private sealed class SchemeNode(string when, Action<Player> act) : StateNode<StateNodeContext>
	{
		protected override void OnActivate(GraphContext graphContext)
		{
			Act("start", graphContext);
		}

		protected override void OnDeactivate(GraphContext graphContext)
		{
			Act("end", graphContext);
		}

		protected override void OnFixedUpdate(double deltaTime, GraphContext graphContext)
		{
			Act("update", graphContext);
			DeactivateNode(graphContext);
		}

		private void Act(string now, GraphContext graphContext)
		{
			if (now == when)
			{
				act((Player)((AbilityBehaviorContext)graphContext.ActivationContext!).Owner);
			}
		}
	}

	// Does something as it executes or as the state it's under ends.
	private sealed class SchemeActionNode(string when, Action<Player> act) : ActionNode
	{
		protected override void Execute(GraphContext graphContext)
		{
			Act("action", graphContext);
		}

		protected override void AfterDisable(GraphContext graphContext)
		{
			Act("disabling", graphContext);
		}

		private void Act(string now, GraphContext graphContext)
		{
			if (now == when)
			{
				act((Player)((AbilityBehaviorContext)graphContext.ActivationContext!).Owner);
			}
		}
	}

	// A spark that shows the count it reads.
	private sealed class CountedSparkNode(List<string> log) : ActionNode
	{
		public const byte CountInput = 0;

		public override NodeNetworkKind NetworkKind => NodeNetworkKind.Presentation;

		protected override void DefineParameters(
			List<InputProperty> inputProperties,
			List<OutputVariable> outputVariables)
		{
			inputProperties.Add(new InputProperty("Count", typeof(int)));
		}

		protected override void Execute(GraphContext graphContext)
		{
			if (graphContext.IsCorrecting)
			{
				return;
			}

			graphContext.TryResolve(InputProperties[CountInput].BoundName, out int count);
			log.Add($"spark {count}");
		}
	}

	// Something only the server may do, such as spawning a networked entity.
	private sealed class SummonNode(List<string> log) : ActionNode
	{
		public override NodeNetworkKind NetworkKind => NodeNetworkKind.Authority;

		protected override void Execute(GraphContext graphContext)
		{
			log.Add("summon");
		}
	}

	// Walks along X at the speed attribute, a hundredth of a unit per point each second, while right is held.
	private sealed class WalkingMover(Player player) : IEntityMover
	{
		public BodyState Body { get; private set; } =
			new(Vector3.Zero, Quaternion.Identity, Vector3.Zero, Grounded: true);

		public Action? Moving { get; set; }

		public void Move(double fixedDeltaTime)
		{
			Moving?.Invoke();
			float speed = player.Input!.IsHeld("right") ? player.Attributes[Speed].CurrentValue / 100f : 0f;
			var velocity = new Vector3(speed, 0, 0);
			Body = Body with { Position = Body.Position + (velocity * (float)fixedDeltaTime), Velocity = velocity };
		}

		public void Push(Vector3 offset)
		{
			Body = Body with { Position = Body.Position + offset };
		}

		public BodyState CaptureState()
		{
			return Body;
		}

		public void RestoreState(in BodyState state)
		{
			Body = state;
		}
	}

	private sealed class Player : IForgeEntity
	{
		private readonly Dictionary<long, Vector3> _positions = [];

		public NetworkEntityId NetworkId { get; set; }

		public DeterministicRandom? Random { get; set; }

		public EntityAttributes Attributes { get; }

		public EntityTags Tags { get; }

		public EffectsManager EffectsManager { get; }

		public CuesManager CuesManager { get; }

		public EntityAbilities Abilities { get; }

		public EventManager Events { get; } = new();

		public Variables SharedVariables { get; } = new();

		public EntityInput? Input { get; }

		public WalkingMover Mover { get; }

		public EntityShots Shots { get; }

		public ShotWall Wall { get; } = new();

		public Vector3 Position => Mover.Body.Position;

		EntityShots? IForgeEntity.Shots => Shots;

		IEntityMover? IForgeEntity.Mover => Mover;

		public Player(Assets assets, CuesManager cues, bool pulses = false)
		{
			Attributes = new EntityAttributes(this, new TestAttributeSet());
			Tags = new EntityTags(new TagContainer(assets.Tags));
			EffectsManager = new EffectsManager(this, cues);
			CuesManager = cues;
			Abilities = new EntityAbilities(this);
			Input = new EntityInput(_actions);
			Mover = new WalkingMover(this);
			Abilities.GrantAbilityPermanently(assets.Dash, 1, LevelComparison.None, this);
			Abilities.GrantAbilityPermanently(assets.Chant, 1, LevelComparison.None, this);
			Abilities.GrantAbilityPermanently(assets.Flinch, 1, LevelComparison.None, this);
			Abilities.GrantAbilityPermanently(assets.Sparks, 1, LevelComparison.None, this);
			Abilities.GrantAbilityPermanently(assets.Brace, 1, LevelComparison.None, this);
			Abilities.GrantAbilityPermanently(assets.Answer, 1, LevelComparison.None, this);
			Abilities.GrantAbilityPermanently(assets.Alert, 1, LevelComparison.None, this);
			Abilities.GrantAbilityPermanently(assets.Guard, 1, LevelComparison.None, this);
			Abilities.GrantAbilityPermanently(assets.Shoot, 1, LevelComparison.None, this);
			Abilities.GrantAbilityPermanently(assets.ServerVolley, 1, LevelComparison.None, this);
			Abilities.GrantAbilityPermanently(assets.Volley, 1, LevelComparison.None, this);
			Shots = new EntityShots(this) { Host = Wall };
			assets.SetUp?.Invoke(this);

			if (pulses)
			{
				EffectsManager.ApplyEffect(new Effect(assets.Pulse, new EffectOwnership(this, this)));
			}
		}

		public Vector3 PositionAt(long tick)
		{
			return _positions[tick];
		}

		public void Remember(long tick)
		{
			_positions[tick] = Position;
		}
	}

	// Records the cues it's shown: the executed one as cue.dash, the persistent one by its tag.
	private sealed class CueLog(Assets assets, string persistent = "cue.trail") : ICueHandler
	{
		public List<string> Executed { get; } = [];

		public List<string> Applied { get; } = [];

		public List<string> Removed { get; } = [];

		public void Watch(CuesManager cues)
		{
			cues.RegisterCue(assets.Tag("cue.dash"), this);
			cues.RegisterCue(assets.Tag(persistent), this);
		}

		public void OnExecute(IForgeEntity? target, CueParameters? parameters)
		{
			Executed.Add("cue.dash");
		}

		public void OnApply(IForgeEntity? target, CueParameters? parameters)
		{
			Applied.Add(persistent);
		}

		public void OnRemove(IForgeEntity? target, bool interrupted)
		{
			Removed.Add(persistent);
		}

		public void OnUpdate(IForgeEntity? target, CueParameters? parameters)
		{
		}
	}

	private sealed class CueRecorder : ICueHandler
	{
		public List<string> Log { get; } = [];

		public void OnExecute(IForgeEntity? target, CueParameters? parameters)
		{
			Log.Add("execute");
		}

		public void OnApply(IForgeEntity? target, CueParameters? parameters)
		{
			Log.Add("apply");
		}

		public void OnRemove(IForgeEntity? target, bool interrupted)
		{
			Log.Add(interrupted ? "interrupt" : "remove");
		}

		public void OnUpdate(IForgeEntity? target, CueParameters? parameters)
		{
			Log.Add("update");
		}
	}

	private sealed class SwitchedRelevancy : IRelevancy
	{
		public IForgeEntity? Hidden { get; set; }

		public bool IsRelevant(PeerId peer, ReplicatedEntity entity, ReplicationServer server)
		{
			return entity.Entity != Hidden;
		}
	}

	private sealed class Rig : IReplicationHost
	{
		private readonly NetworkConditions _conditions;

		private readonly ConditionedTransport _serverLink;
		private readonly ConditionedTransport _clientLink;
		private readonly ClockDilation _dilation = new();
		private InputFrame _frame;
		private Player? _freed;
		private double _time;
		private TagContainer? _inputEvents;

		public Assets ServerAssets { get; } = new();

		public Assets Assets { get; } = new();

		public NetworkSession Server { get; }

		public NetworkSession Client { get; }

		public CuesManager ServerCues { get; } = new();

		public CuesManager ClientCues { get; }

		public CueLog ClientCueLog { get; }

		public CueLog ClientFireLog { get; }

		public Player ServerPlayer { get; private set; } = null!;

		public Player? ClientPlayer { get; private set; }

		// A second entity of the client, which has the same input.
		public Player? ServerPet { get; private set; }

		public Player? ClientPet { get; private set; }

		// Whether the players start with a periodic effect of their own.
		public bool Pulses { get; init; }

		// What the players' setup does once the network has them.
		public Action<Player, Assets>? AtSetup { get; init; }

		// Whether the players' setup activates Sparks.
		public bool SparksAtSetup { get; init; }

		// Whether the owner's copy of its player is given Dash after its other abilities, as the server's isn't.
		public bool OwnerGrantsDashLast { get; init; }

		// Whether the server's copy of the player has no ability as it's registered.
		public bool ServerHasNoAbilities { get; init; }

		// Whether the owner's client uses the player it had last for the next one, as one that pools them does.
		public bool OwnerReusesPlayer { get; init; }

		// Whether the players are made with a run of Poise, activated once.
		public bool PoisesBeforeRegistering { get; init; }

		// What happens to the server's copy of the player before it's registered.
		public Action<Player, Assets>? BeforeRegistering { get; init; }

		// Where the client was told to make its player.
		public BodyState? SpawnedAt { get; private set; }

		public ReplicationClient Mirror => Client.Mirror!;

		// Whether what the server sends is lost, on top of the link's conditions.
		public bool LosesServerPackets
		{
			get;
			set
			{
				field = value;
				_serverLink.Conditions = value ? _conditions with { LossRate = 1 } : _conditions;
			}
		}

		// Whether the client leaves the events its player raises out of what it sends.
		public bool KeepsEvents { get; set; }

		// Whether the host puts each command in the window itself, before it sends.
		public bool FillsTheWindow { get; init; }

		// How many ticks' commands the host puts in the window for each packet it sends.
		public int TicksPerPacket { get; init; } = 1;

		// Whether the host hands the client's input to the player itself, and none to the pet.
		public bool MovesPlayerAlone { get; set; }

		// What the host of each machine has the pet do on its own, on top of what the player does.
		public Func<NetworkSession, long, InputFrame?>? PetInput { get; set; }

		// The tick the pet is spawned in, once the server took its input.
		public long? SpawnsPetAfterInputOf { get; set; }

		// Whether what the client sends is lost, on top of the link's conditions.
		public bool LosesClientPackets
		{
			get;
			set
			{
				field = value;
				_clientLink.Conditions = value ? _conditions with { LossRate = 1 } : _conditions;
			}
		}

		public Rig(NetworkConditions conditions, int seed = 1)
		{
			_conditions = conditions;
			var network = new LoopbackNetwork();
			_serverLink = new ConditionedTransport(network.Server, conditions, new DeterministicRandom((ulong)seed));
			_clientLink = new ConditionedTransport(
				network.Connect(),
				conditions,
				new DeterministicRandom((ulong)seed * 31));
			Server = new NetworkSession(
				_serverLink,
				new SimulationClock(TickRate, 100),
				ServerAssets.Registry,
				ServerAssets.Tags,
				_actions);
			Client = new NetworkSession(
				_clientLink,
				new SimulationClock(TickRate),
				Assets.Registry,
				Assets.Tags,
				_actions);
			Client.Mirror!.Host = this;
			Client.Mirror.Spawned += x => SparkAtSetup((Player)x, Assets);
			ClientCues = new CuesManager { DeferDispatch = true };
			ClientCueLog = new CueLog(Assets);
			ClientCueLog.Watch(ClientCues);
			ClientFireLog = new CueLog(Assets, "cue.fire");
			ClientFireLog.Watch(ClientCues);
		}

		public Player JoinWithPlayer(
			Vector3 movedBeforeSent = default,
			string? holding = null,
			int stepsBeforeSpawn = 0)
		{
			_frame = holding is null ? default : new InputFrame { Held = 1UL << _actions.IndexOf(holding) };

			for (int i = 0; i < 120 && Client.State != SessionState.Ready; i++)
			{
				Step();
			}

			Client.State.Should().Be(SessionState.Ready);

			for (int i = 0; i < stepsBeforeSpawn; i++)
			{
				Step();
			}

			NetworkEntityId id = Server.Replication!.AllocateId();
			ServerPlayer = new Player(ServerAssets, ServerCues, Pulses)
			{
				NetworkId = id,
				Random = Seeded(id),
			};

			PoiseOnce(ServerPlayer, ServerAssets);
			BeforeRegistering?.Invoke(ServerPlayer, ServerAssets);

			if (ServerHasNoAbilities)
			{
				ServerPlayer.Abilities.ClearAllAbilities();
			}

			Server.Replication.Register(ServerPlayer, 0, Server.Peers[0].Id);
			SparkAtSetup(ServerPlayer, ServerAssets);
			ServerPlayer.Mover.Push(movedBeforeSent);

			for (int i = 0; i < 120 && ClientPlayer is null; i++)
			{
				Step();
			}

			ClientPlayer.Should().NotBeNull();

			if (holding is null)
			{
				Idle(60);
			}
			else
			{
				Hold(holding, 60);
			}

			return ClientPlayer;
		}

		// The next hold is the same press if this one holds on.
		public void Hold(string action, int ticks, bool holdsOn = false)
		{
			for (int i = 0; i < ticks; i++)
			{
				int slot = _actions.IndexOf(action);
				ulong bit = 1UL << slot;
				_frame = new InputFrame { Held = bit, Pressed = (_frame.Held & bit) == 0 ? bit : 0 };
				Step();
			}

			if (!holdsOn)
			{
				_frame = default;
			}
		}

		public void SendsHeld(string action, long tick)
		{
			Client.SendInput(new InputCommand(tick, new InputFrame { Held = 1UL << _actions.IndexOf(action) }));
		}

		// One step in which the client raises an input event, which the server lets clients raise.
		public void RaiseInputEvent(string eventTag)
		{
			_inputEvents = new TagContainer(ServerAssets.Tags, [ServerAssets.Tag(eventTag)]);
			ClientPlayer!.Input!.SubmitEvent(Assets.Tag(eventTag));
			Step();
		}

		// One step in which something happens in the server's player's own tick alone.
		public void InServerTick(Action happens)
		{
			ServerPlayer.Mover.Moving = happens;
			Step();
			ServerPlayer.Mover.Moving = null;
		}

		public void Press(string action)
		{
			int slot = _actions.IndexOf(action);
			ulong bit = 1UL << slot;
			_frame = new InputFrame { Held = bit, Pressed = bit };
			Step();
			_frame = new InputFrame { Released = bit };
			Step();
			_frame = default;
		}

		// A step the client's clock waits through, simulating no tick, with the action held.
		public void Wait(string action, bool pressed)
		{
			ulong bit = 1UL << _actions.IndexOf(action);
			_frame = new InputFrame { Held = bit, Pressed = pressed ? bit : 0 };
			Step(waits: true);
		}

		// The server's spawn of it alone, which the client hears of in the steps after.
		public void RegisterPet()
		{
			NetworkEntityId id = Server.Replication!.AllocateId();
			ServerPet = new Player(ServerAssets, ServerCues) { NetworkId = id, Random = Seeded(id) };
			Server.Replication.Register(ServerPet, 0, Server.Peers[0].Id);
		}

		public (Player Here, Player There) AddPet(string? holding = null)
		{
			RegisterPet();

			if (holding is null)
			{
				Idle(60);
			}
			else
			{
				Hold(holding, 60, holdsOn: true);
			}

			return (ClientPet!, ServerPet!);
		}

		public Player AddDummy()
		{
			var dummy = new Player(ServerAssets, ServerCues) { NetworkId = Server.Replication!.AllocateId() };
			Server.Replication.Register(dummy, 0, PeerId.None);
			Idle(30);
			return dummy;
		}

		public void Idle(int ticks)
		{
			_frame = default;

			for (int i = 0; i < ticks; i++)
			{
				Step();
			}
		}

		// One frame on both machines: what's in flight arrives, the client puts its player right, steers its clock and
		// predicts the ticks the step simulates, and the server sends what the last tick left and simulates the next.
		public void Step(bool waits = false)
		{
			_time += TickLength;
			_serverLink.Update(_time);
			_clientLink.Update(_time);
			Client.Update(_time);

			DilatedStep step = Client.State == SessionState.Ready
				? _dilation.Steer(Client.Clock.Tick, Client.ClockSync, _time, Client.ServerInputDepth)
				: new DilatedStep(Client.Clock.Tick, 1);

			if (waits)
			{
				step = new DilatedStep(Client.Clock.Tick, 0);
			}

			Client.Clock.Set(step.FirstTick);

			if (Client.Input.NewestTick > Client.Clock.Tick)
			{
				Client.Input.Clear();
			}

			ClientPlayer?.Input!.Submit(_frame);

			if (!MovesPlayerAlone)
			{
				ClientPet?.Input!.Submit(_frame);
			}

			if (step.Ticks > 0 && PetInput?.Invoke(Client, Client.Clock.Tick) is InputFrame own)
			{
				ClientPet?.Input!.Submit(own);
			}

			for (int i = 0; i < step.Ticks; i++)
			{
				if (ClientPlayer is Player player)
				{
					long tick = Client.Clock.Tick;
					Mirror.Predict(tick, TickLength);
					player.Remember(tick);
					InputFrame current = player.Input!.Current;
					IEnumerable<Tag> events = KeepsEvents ? [] : current.Events;
					var command = new InputCommand(
						tick,
						current,
						[.. events.Select(x => InputCommand.EventIndex(Assets.Tags, x))]);

					if (FillsTheWindow || TicksPerPacket > 1)
					{
						Client.Input.Add(command);
						command = new InputCommand(tick, default);
					}

					if (tick % TicksPerPacket == 0)
					{
						Client.SendInput(command);
					}
				}

				Client.Clock.Advance();
			}

			ClientPlayer?.Abilities.PresentAbilities();
			ClientCues.PresentCues();

			Server.Update(_time);
			try
			{
				Server.Replication!.Send(Server.Clock.Tick - 1);
			}
			catch (InvalidOperationException) when (ServerAssets.FailsCapture)
			{
				// The send went out without the checksum.
			}

			if (!MovesPlayerAlone)
			{
				Server.TakeInput(Server.Clock.Tick, _inputEvents);
			}

			if (SpawnsPetAfterInputOf == Server.Clock.Tick)
			{
				RegisterPet();
			}

			if (PetInput?.Invoke(Server, Server.Clock.Tick) is InputFrame petFrame)
			{
				ServerPet?.Input!.Submit(petFrame);
			}

			if (ServerPlayer is not null)
			{
				if (MovesPlayerAlone)
				{
					Server.Peers[0].Input.Take(Server.Clock.Tick, out InputCommand taken);
					ServerPlayer.Input!.Submit(taken.Frame);
				}

				EntitySimulation.Tick(ServerPlayer, Server.Clock.Tick, TickLength);
				ServerPlayer.Remember(Server.Clock.Tick);
			}

			if (ServerPet is not null)
			{
				EntitySimulation.Tick(ServerPet, Server.Clock.Tick, TickLength);
			}

			Server.Clock.Advance();
		}

		public IForgeEntity? SpawnPredicted(
			NetworkEntityId id,
			int sceneIndex,
			PeerId owner,
			BodyState? body,
			SpawnKey? key)
		{
			SpawnedAt = body;
			return Spawn(id, sceneIndex, owner);
		}

		public IForgeEntity? Spawn(NetworkEntityId id, int sceneIndex, PeerId owner)
		{
			Player player = _freed ?? new Player(Assets, ClientCues, Pulses);
			_freed = null;
			player.NetworkId = id;
			player.Random = Seeded(id);

			if (id == ServerPet?.NetworkId)
			{
				ClientPet = player;
			}
			else if (owner == Client.LocalPeer)
			{
				PoiseOnce(player, Assets);

				if (OwnerGrantsDashLast)
				{
					player.Abilities.ClearAbility(Find(player, Assets.Dash)!);
					player.Abilities.GrantAbilityPermanently(Assets.Dash, 1, LevelComparison.None, player);
				}

				ClientPlayer = player;
			}

			return player;
		}

		public void Despawn(IForgeEntity entity)
		{
			if (entity == ClientPlayer)
			{
				_freed = OwnerReusesPlayer ? ClientPlayer : null;
				ClientPlayer = null;
			}
		}

		// Rolls from the entity's id, the same on both machines until its first tick, as a game seeds a networked
		// entity.
		private static DeterministicRandom Seeded(NetworkEntityId id)
		{
			var random = new DeterministicRandom(id.Value);
			random.BeginTick(0);
			return random;
		}

		private void PoiseOnce(Player player, Assets assets)
		{
			if (PoisesBeforeRegistering)
			{
				ActivateOnce(player, assets.Poise);
			}
		}

		private void SparkAtSetup(Player player, Assets assets)
		{
			if (SparksAtSetup)
			{
				player.Abilities.TryGetAbility(assets.Sparks, out AbilityHandle? sparks, player).Should().BeTrue();
				sparks!.TryActivate(out _).Should().BeTrue();
			}

			AtSetup?.Invoke(player, assets);
		}
	}
}
