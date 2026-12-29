// Copyright © Gamesmiths Guild.

using System.Numerics;
using FluentAssertions;
using Gamesmiths.Forge.Abilities;
using Gamesmiths.Forge.Core;
using Gamesmiths.Forge.Cues;
using Gamesmiths.Forge.Effects;
using Gamesmiths.Forge.Effects.Components;
using Gamesmiths.Forge.Effects.Duration;
using Gamesmiths.Forge.Effects.Magnitudes;
using Gamesmiths.Forge.Effects.Modifiers;
using Gamesmiths.Forge.Effects.Stacking;
using Gamesmiths.Forge.Events;
using Gamesmiths.Forge.Networking;
using Gamesmiths.Forge.Networking.Replication;
using Gamesmiths.Forge.Statescript;
using Gamesmiths.Forge.Statescript.Nodes;
using Gamesmiths.Forge.Statescript.Nodes.State;
using Gamesmiths.Forge.Statescript.Properties;
using Gamesmiths.Forge.Tags;
using Gamesmiths.Forge.Tests.Helpers;

namespace Gamesmiths.Forge.Tests.Networking;

/// <summary>
/// A client predicts what its own entity's graphs spawn: it makes the spawn as the graph does, ahead of the server,
/// under the key the server gives the spawn it makes in the same tick, and the server's spawn, arriving, binds the one
/// the client made. Spawns join the entity on the client's timeline, rolling back and running again with it.
/// </summary>
public class SpawnPredictionTests
{
	private const int TickRate = 60;

	private const double TickLength = 1.0 / TickRate;

	private const string SpeedAttribute = "TestAttributeSet.Attribute100";

	private static readonly string[] _tagNames = ["state.slowed"];

	private static readonly InputActionSet _actions = new(["right", "fire", "volley"]);

	[Fact]
	[Trait("Networking", "Prediction")]
	public void A_shot_shows_at_once_and_the_server_s_spawn_binds_it()
	{
		var rig = new Rig(NetworkConditions.Good);
		rig.JoinWithPlayer();
		long corrections = rig.Mirror.Corrections;

		rig.Press("fire");

		Bolt bolt = rig.ClientBolts.Should().ContainSingle("the client made it as it fired, ahead of the server")
			.Subject;
		bolt.NetworkId.IsValid.Should().BeFalse("the server's spawn of it hasn't arrived yet");
		rig.Mirror.Predicted.Should().Contain(bolt);
		long confirmations = rig.Mirror.Confirmations;

		rig.Idle(30);

		Bolt served = rig.ServerBolts
			.Should().ContainSingle().Subject;
		bolt.NetworkId
			.Should().Be(served.NetworkId);
		rig.Mirror.Find(served.NetworkId)
			.Should().BeSameAs(bolt);
		rig.ClientBolts
			.Should().ContainSingle("the server's spawn bound the one the client made");
		rig.Mirror.Corrections
			.Should().Be(corrections, "the bolt flew as the server's did");
		rig.Mirror.Confirmations
			.Should().BeGreaterThan(confirmations + 10);
		bolt.Position.X
			.Should().BeApproximately(served.Position.X + (float)(Bolt.Speed * rig.TicksAhead * TickLength), 0.01f);
	}

	// The client predicting both starts nothing of the shot's in the shooter's tick, and runs what a listener of a run
	// it has answers.
	[Theory]
	[Trait("Networking", "Prediction")]
	[InlineData(true)]
	[InlineData(false)]
	public void What_a_shot_answers_in_its_shooter_s_tick_shows_once(bool startsRun)
	{
		var rig = new Rig(NetworkConditions.Good, boltSeconds: 100);
		rig.ServerAssets.BoltsAnswer = true;
		rig.Assets.BoltsAnswer = true;
		rig.JoinWithPlayer();
		rig.Press("fire");
		rig.Idle(30);
		var cues = new RecordingCueHandler();
		rig.ClientCues.RegisterCue(Tag.RequestTag(rig.Assets.Tags, "state.slowed"), cues);
		long corrections = rig.Mirror.Corrections;
		rig.ServerAssets.Shoot = (x, _) => Answer(x, rig.ServerAssets, rig.ServerPlayer, rig.ServerBolts[0]);
		rig.Assets.Shoot = (x, _) => Answer(x, rig.Assets, rig.ClientPlayer!, rig.ClientBolts[0]);

		rig.Press("fire");
		rig.Idle(30);

		cues.ExecuteCount.Should().Be(1);
		rig.Mirror.Corrections.Should().Be(corrections);

		void Answer(GraphContext context, Assets assets, Player player, Bolt bolt)
		{
			context.TryGetActivationContext(out AbilityBehaviorContext? run);

			if (run!.Owner == bolt)
			{
				player.CuesManager.ExecuteCue(Tag.RequestTag(assets.Tags, "state.slowed"), player, null);
				return;
			}

			if (startsRun)
			{
				bolt.Abilities.TryGetAbility(assets.Fire, out AbilityHandle? answer).Should().BeTrue();
				answer!.TryActivate(out _).Should().Be(assets == rig.ServerAssets);
				return;
			}

			bolt.Events.Raise(new EventData
			{
				EventTags = new TagContainer(assets.Tags, [Tag.RequestTag(assets.Tags, "state.slowed")]),
				Target = bolt,
			});
		}
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void The_server_and_the_owner_key_two_shots_of_one_node_in_a_tick_apart()
	{
		var rig = new Rig(NetworkConditions.Good);
		rig.JoinWithPlayer();

		rig.Press("volley");
		rig.Idle(30);

		rig.ClientBolts.Should().HaveCount(2);
		rig.ClientKeys.Should().Equal(rig.ServerKeys, "both machines number a node's spawns in a tick the same");
		rig.ClientKeys.Select(x => x.Sequence).Should().Equal(0, 1);

		for (int i = 0; i < 2; i++)
		{
			rig.ClientBolts[i].NetworkId.Should().Be(rig.ServerBolts[i].NetworkId, "each was bound to its own");
		}
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void A_shot_the_owner_does_not_make_takes_none_of_its_keys()
	{
		var rig = new Rig(NetworkConditions.Good);
		rig.JoinWithPlayer();
		EntityAbilities abilities = rig.ServerPlayer.Abilities;
		abilities.ClearAllAbilities();
		abilities.GrantAbilityPermanently(rig.ServerAssets.ServerFire, 1, LevelComparison.None, rig.ServerPlayer);
		abilities.GrantAbilityPermanently(rig.ServerAssets.Fire, 1, LevelComparison.None, rig.ServerPlayer);
		rig.Idle(30);

		rig.Press("fire");
		Bolt bolt = rig.ClientBolts.Should().ContainSingle().Subject;
		rig.Idle(30);

		rig.ServerBolts.Should().HaveCount(2);
		rig.ServerKeys.Should().Equal(rig.ClientKeys);
		bolt.NetworkId.Should().Be(rig.ServerBolts[1].NetworkId, "the first is the server's alone");
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void A_shot_the_server_never_fires_goes_to_limbo_and_is_let_go_once_nothing_can_bring_it_back()
	{
		var rig = new Rig(NetworkConditions.Good);
		rig.JoinWithPlayer();
		rig.ServerRefuses = true;

		rig.Press("fire");
		Bolt bolt = rig.ClientBolts.Should().ContainSingle().Subject;
		rig.Idle(30);

		rig.Limbo.Should().Contain(bolt, "the server's packets reached its tick without spawning it");
		rig.Mirror.Predicted.Should().NotContain(bolt);
		rig.Despawned.Should().NotContain(bolt, "a late spawn could still bring it back");

		rig.Idle(130);

		rig.Despawned.Should().Contain(bolt, "no correction reaches the tick it was made in anymore");
		rig.Returned.Should().NotContain(bolt);

		bolt.Abilities.GrantAbilityPermanently(new AbilityData("Own", serverOnly: true), 1, LevelComparison.None, null)
			.TryActivate(out _).Should().BeTrue("it's the host's again, with nothing left to the server");
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void A_correction_from_before_a_shot_finds_the_same_bolt_again()
	{
		var rig = new Rig(NetworkConditions.Good);
		rig.JoinWithPlayer();
		long corrections = rig.Mirror.Corrections;

		rig.SlowServerPlayer();
		rig.Press("fire");
		Bolt bolt = rig.ClientBolts.Should().ContainSingle().Subject;
		rig.Idle(30);

		rig.Mirror.Corrections.Should().BeGreaterThan(corrections, "the slow landed before the shot");
		rig.Limbo.Should().Contain(bolt, "the rollback went back to before the tick it was made in");
		rig.Returned.Should().Contain(bolt, "running that tick again made it again");
		rig.ClientBolts.Should().ContainSingle("the correction found the bolt it made instead of making another");
		bolt.NetworkId.Should().Be(rig.ServerBolts.Single().NetworkId);
		rig.Mirror.Predicted.Should().Contain(bolt);
	}

	[Theory]
	[Trait("Networking", "Prediction")]
	[InlineData(true)]
	[InlineData(false)]
	public void A_correction_goes_on_when_a_listener_throws_as_a_shot_goes_to_limbo_or_comes_back(bool entering)
	{
		var rig = new Rig(NetworkConditions.Good);
		rig.JoinWithPlayer();
		long corrections = rig.Mirror.Corrections;
		rig.SlowServerPlayer();
		rig.Press("fire");
		Bolt bolt = rig.ClientBolts.Should().ContainSingle().Subject;
		bool throws = true;
		var heard = new List<IForgeEntity>();

		if (entering)
		{
			rig.Mirror.EnteredLimbo += Fail;
			rig.Mirror.EnteredLimbo += heard.Add;
		}
		else
		{
			rig.Mirror.LeftLimbo += Fail;
			rig.Mirror.LeftLimbo += heard.Add;
		}

		rig.Invoking(x => x.Idle(30)).Should().Throw<InvalidOperationException>().WithMessage("listener");
		rig.Mirror.Corrections.Should().Be(corrections + 1, "the correction was made whole");
		heard.Should().Equal(bolt);
		rig.Mirror.Predicted.Should().Contain(bolt);
		rig.Idle(30);

		bolt.NetworkId.Should().Be(rig.ServerBolts.Single().NetworkId);
		rig.ClientBolts.Should().ContainSingle();

		void Fail(IForgeEntity entity)
		{
			entity.Should().Be(bolt);

			if (throws)
			{
				throws = false;
				throw new InvalidOperationException("listener");
			}
		}
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void What_throws_first_in_a_tick_comes_out_though_it_is_a_listener()
	{
		var rig = new Rig(NetworkConditions.Good);
		rig.JoinWithPlayer();
		rig.SlowServerPlayer();
		rig.Press("fire");
		bool hasReturned = false;
		rig.Mirror.LeftLimbo += _ =>
		{
			hasReturned = true;
			throw new InvalidOperationException("listener");
		};
		rig.ClientPlayer!.Mover.Moving = () =>
		{
			if (hasReturned)
			{
				hasReturned = false;
				throw new InvalidOperationException("mover");
			}
		};

		rig.Invoking(x => x.Idle(30)).Should().Throw<InvalidOperationException>().WithMessage("listener");

		hasReturned.Should().BeFalse("the player moved after its shot came back");
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void What_a_skipped_tick_throws_comes_out_though_a_later_one_cannot_be_recorded()
	{
		var rig = new Rig(NetworkConditions.Good);
		rig.JoinWithPlayer();
		Player player = rig.ClientPlayer!;
		long skipped = rig.Client.Clock.Tick + 1;
		var thrown = new List<string>();
		player.Mover.Moving = () => ThrowAt(skipped, "mover");
		player.Mover.Capturing = () => ThrowAt(skipped + 1, "capture");
		rig.Client.Clock.Set(skipped + 1);

		rig.Invoking(x => x.Mirror.Predict(skipped + 1, rig.Client.Clock.FixedDeltaTime))
			.Should().Throw<InvalidOperationException>().WithMessage("mover");

		thrown.Should().Equal("mover", "capture");

		void ThrowAt(long tick, string message)
		{
			if (EntitySimulation.TickOf(player) == tick)
			{
				thrown.Add(message);
				throw new InvalidOperationException(message);
			}
		}
	}

	[Theory]
	[Trait("Networking", "Prediction")]
	[InlineData(false, 1)]
	[InlineData(true, 2)]
	public void A_tick_that_could_not_be_recorded_runs_again_only_after_a_correction(bool isCorrected, int runs)
	{
		var rig = new Rig(NetworkConditions.Good);
		rig.JoinWithPlayer();
		Player player = rig.ClientPlayer!;
		WalkingMover pushed = rig.ServerPlayer.Mover;
		Vector3 push = isCorrected ? Vector3.One : Vector3.Zero;
		pushed.Moving = () => pushed.RestoreState(pushed.Body with { Position = pushed.Body.Position + push });

		// The packet after the failed tick arrives before the next one.
		rig.Idle(31);
		long corrections = rig.Mirror.Corrections;
		long unrecorded = rig.Client.Clock.Tick + 1;
		int ran = 0;
		player.Mover.Moving = () => ran += EntitySimulation.TickOf(player) == unrecorded ? 1 : 0;
		player.Mover.Capturing = () =>
		{
			if (EntitySimulation.TickOf(player) == unrecorded)
			{
				player.Mover.Capturing = null;
				throw new InvalidOperationException("capture");
			}
		};
		rig.Invoking(x => x.Idle(10)).Should().Throw<InvalidOperationException>().WithMessage("capture");

		rig.Idle(1);

		ran.Should().Be(runs);
		(rig.Mirror.Corrections > corrections).Should().Be(isCorrected);
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void A_packet_held_until_it_is_shown_stays_when_the_ticks_up_to_it_cannot_be_recorded()
	{
		var rig = new Rig(NetworkConditions.Good) { ShowsBehind = 2 };
		rig.JoinWithPlayer();
		Player other = rig.AddServerPlayer();
		rig.Idle(30);
		rig.Despawned.Should().BeEmpty();
		Player player = rig.ClientPlayer!;
		player.Mover.Capturing = () =>
		{
			if (EntitySimulation.TickOf(player) > rig.Client.Clock.Tick)
			{
				player.Mover.Capturing = null;
				throw new InvalidOperationException("capture");
			}
		};

		rig.Server.Replication!.Unregister(other);
		rig.Server.Clock.Set(rig.Server.Clock.Tick + 40);

		// Only the first packet since arrives, before the server hears that it did.
		rig.Idle(2);
		rig.ServerLink.Conditions = NetworkConditions.Good with { LossRate = 1 };
		rig.Invoking(x => x.Idle(20)).Should().Throw<InvalidOperationException>().WithMessage("capture");
		rig.Idle(20);
		rig.ServerLink.Conditions = NetworkConditions.Good;
		rig.Idle(60);
		rig.Despawned.Should().ContainSingle("the packet that said so was acknowledged");
	}

	[Theory]
	[Trait("Networking", "Prediction")]
	[InlineData(true)]
	[InlineData(false)]
	public void The_host_takes_a_shot_away_though_a_listener_throws(bool fired)
	{
		var rig = new Rig(NetworkConditions.Good);
		rig.JoinWithPlayer();
		rig.ServerRefuses = !fired;
		rig.Press("fire");
		Bolt bolt = rig.ClientBolts.Should().ContainSingle().Subject;
		rig.Idle(30);
		rig.Mirror.Despawned += _ => throw new InvalidOperationException("listener");

		Action leave = fired ? rig.Mirror.Clear : () => rig.Idle(120);

		leave.Should().Throw<InvalidOperationException>().WithMessage("listener");
		rig.Despawned.Should().Contain(bolt);
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void A_bolt_freed_on_its_owner_waits_in_limbo_for_the_server_s_despawn()
	{
		var rig = new Rig(NetworkConditions.Good);
		rig.JoinWithPlayer();

		rig.Press("fire");
		Bolt bolt = rig.ClientBolts.Should().ContainSingle().Subject;

		for (int i = 0; i < 90 && !rig.Limbo.Contains(bolt); i++)
		{
			rig.Idle(1);
		}

		rig.Limbo.Should().Contain(bolt, "its graph freed it");
		rig.Despawned.Should().NotContain(bolt, "the server freed its own later, ahead being behind");

		rig.Idle(30);

		rig.Despawned.Should().Contain(bolt, "the server's despawn of it arrived");
		rig.Returned.Should().NotContain(bolt);
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void A_bolt_s_despawn_isn_t_undone_by_copies_of_its_spawn_shown_after_it()
	{
		// Acknowledgements take longer than the bolt lives, so every packet until its despawn carries its spawn.
		var rig =
			new Rig(NetworkConditions.Good, new NetworkConditions(0.3, 0, 0), boltSeconds: 0.2) { ShowsBehind = 4 };
		rig.JoinWithPlayer();

		rig.Press("fire");
		Bolt bolt = rig.ClientBolts.Should().ContainSingle().Subject;

		for (int i = 0; i < 90 && !rig.Despawned.Contains(bolt); i++)
		{
			rig.Idle(1);
		}

		rig.Despawned.Should().Contain(bolt, "the server's despawn of it arrived");

		rig.Idle(30);

		rig.ClientBolts.Should().ContainSingle("a spawn the client took as it arrived isn't taken again as it's shown");
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void A_spawn_the_owner_did_not_make_joins_its_timeline_at_the_tick_the_server_made_it_in()
	{
		var rig = new Rig(NetworkConditions.Good);
		rig.JoinWithPlayer();
		rig.ClientRefuses = true;

		rig.Press("fire");
		rig.ClientBolts.Should().BeEmpty();
		rig.Idle(30);

		Bolt bolt = rig.ClientBolts.Should().ContainSingle("the server's spawn made it").Subject;
		Bolt served = rig.ServerBolts.Single();
		bolt.NetworkId.Should().Be(served.NetworkId);
		rig.Mirror.Predicted.Should().Contain(bolt);
		long corrections = rig.Mirror.Corrections;

		rig.Idle(10);

		rig.Mirror.Corrections
			.Should().Be(corrections, "it ran from the tick the server made it in, as the server's did");
		bolt.Position.X
			.Should().BeApproximately(served.Position.X + (float)(Bolt.Speed * rig.TicksAhead * TickLength), 0.01f);
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void A_spawn_of_a_server_only_region_stays_through_a_correction_from_before_it()
	{
		var rig = new Rig(NetworkConditions.Good);
		rig.JoinWithPlayer();
		GrantScout(rig.ClientPlayer!, rig.Assets);
		GrantScout(rig.ServerPlayer, rig.ServerAssets);
		rig.Idle(10);
		long corrections = rig.Mirror.Corrections;

		// The packets saying the slow landed are lost until the one with the spawn.
		rig.SlowServerPlayer();
		rig.ServerLink.Conditions = NetworkConditions.Good with { LossRate = 1 };
		rig.Press("fire");
		rig.Idle(10);
		rig.ServerLink.Conditions = NetworkConditions.Good;
		rig.Idle(20);

		rig.Mirror.Corrections.Should().BeGreaterThan(corrections);
		Bolt bolt = rig.ClientBolts.Should().ContainSingle("the server's spawn made it").Subject;
		rig.Mirror.Predicted.Should().Contain(bolt);
		rig.ServerKeys.Should().BeEmpty("the owner doesn't make it");
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void A_run_that_came_with_its_ability_goes_on_through_a_correction_from_its_start()
	{
		var rig = new Rig(NetworkConditions.Good, boltSeconds: 10);
		rig.JoinWithPlayer();
		GrantScout(rig.ClientPlayer!, rig.Assets);
		GrantScout(rig.ServerPlayer, rig.ServerAssets);
		rig.Idle(10);

		// A packet holds one entry, so a spawn waits a send behind the player's state.
		rig.Server.Replication!.BudgetBytes = 1;
		rig.Server.Replication.SendInterval = 3;
		rig.ServerAssets.Shoot = (_, _) =>
		{
			rig.ServerPlayer.Abilities.GrantAbilityPermanently(
				rig.ServerAssets.Fade, 1, LevelComparison.None, rig.ServerPlayer)
				.TryActivate(out _).Should().BeTrue();
		};
		var ended = new List<AbilityEndedData>();
		rig.ClientPlayer!.Abilities.OnAbilityEnded += x =>
		{
			if (x.AbilityData == rig.Assets.Fade)
			{
				ended.Add(x);
			}
		};
		long corrections = rig.Mirror.Corrections;

		rig.Press("fire");
		long pressed = rig.Client.Clock.Tick - 2;

		while (rig.Server.Clock.Tick < pressed)
		{
			rig.Step();
		}

		// It joins the timeline where the run's tick starts from.
		rig.SpawnServerBolt();
		rig.Idle(30);

		rig.Mirror.Corrections.Should().Be(corrections + 2, "the bolt came in a packet of its own");
		rig.ClientPlayer.Abilities.TryGetAbility(rig.Assets.Fade, out AbilityHandle? fade).Should().BeTrue();
		fade!.IsActive.Should().BeTrue();
		ended.Should().BeEmpty();
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void A_shot_whose_spawn_comes_late_comes_back_from_limbo()
	{
		var rig = new Rig(NetworkConditions.Good);
		rig.JoinWithPlayer();

		// A packet holds one entry, so the bolt's spawn waits a send behind its owner's state.
		rig.Server.Replication!.BudgetBytes = 1;
		rig.Press("fire");
		Bolt bolt = rig.ClientBolts.Should().ContainSingle().Subject;
		rig.Idle(30);

		rig.Limbo.Should().Contain(bolt, "a packet of its tick came without its spawn");
		rig.Returned.Should().Contain(bolt, "its spawn, in the next, brought it back");
		bolt.NetworkId.Should().Be(rig.ServerBolts.Single().NetworkId);
		rig.Mirror.Predicted.Should().Contain(bolt);
		long corrections = rig.Mirror.Corrections;

		rig.Idle(10);

		rig.Mirror.Corrections.Should().Be(corrections, "it came back where the server's is");
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void A_bolt_freed_in_the_tick_it_was_made_in_is_made_again_by_a_correction_from_before_it()
	{
		var rig = new Rig(NetworkConditions.Good);
		rig.JoinWithPlayer();
		rig.FreesAtOnce = true;
		long corrections = rig.Mirror.Corrections;

		rig.SlowServerPlayer();
		rig.Press("fire");
		Bolt bolt = rig.ClientBolts.Should().ContainSingle().Subject;
		rig.Limbo.Should().Contain(bolt, "its graph freed it as it made it");
		rig.Idle(30);

		rig.Mirror.Corrections.Should().BeGreaterThan(corrections, "the slow landed before the shot");
		rig.Returned.Should().Contain(bolt, "running its tick again made it again, as that tick left it");
		rig.ClientBolts.Should().ContainSingle();
		rig.Mirror.Predicted.Should().NotContain(bolt, "the tick that made it again freed it again");
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void A_correction_from_before_a_shot_the_server_never_fired_keeps_it_in_limbo()
	{
		var rig = new Rig(NetworkConditions.Good);
		rig.JoinWithPlayer();
		rig.ServerRefuses = true;
		long corrections = rig.Mirror.Corrections;

		// The slow lands before the shot, and the packets saying so are lost until the server is past the shot's tick.
		rig.SlowServerPlayer();
		rig.ServerLink.Conditions = NetworkConditions.Good with { LossRate = 1 };
		rig.Press("fire");
		Bolt bolt = rig.ClientBolts.Should().ContainSingle().Subject;
		rig.Idle(10);
		rig.ServerLink.Conditions = NetworkConditions.Good;
		rig.Idle(30);

		rig.Mirror.Corrections.Should().BeGreaterThan(corrections);
		rig.Limbo.Should().Contain(bolt, "the server's packets reached its tick without spawning it");
		rig.Returned.Should().NotContain(bolt, "running its tick again doesn't bring back what the server didn't make");
		rig.ClientBolts.Should().ContainSingle("the correction found it, kept out, instead of making another");
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void A_shot_whose_spawn_comes_after_the_timeline_can_reach_its_ticks_comes_back_as_last_recorded()
	{
		var rig = new Rig(NetworkConditions.Good);
		rig.JoinWithPlayer();

		// A packet holds one entry, so a packet of the shot's tick comes without its spawn.
		rig.Server.Replication!.BudgetBytes = 1;
		rig.Press("fire");
		Bolt bolt = rig.ClientBolts.Should().ContainSingle().Subject;
		long shot = rig.ClientKeys.Single().Tick;

		while (rig.Server.Replication.LastSendTick < shot)
		{
			rig.Idle(1);
		}

		// Then nothing arrives until a spawn of the server's that no key finds comes with the shot's, joining the
		// timeline after the last tick the shot was recorded in, so the timeline can't go back to before it.
		rig.ServerLink.Conditions = NetworkConditions.Good with { LossRate = 1 };
		rig.Idle(10);
		rig.Limbo.Should().Contain(bolt, "a packet of its tick came without its spawn");
		rig.SpawnServerBolt();
		rig.Idle(5);
		rig.Server.Replication.BudgetBytes = ReplicationServer.DefaultBudgetBytes;
		rig.ServerLink.Conditions = NetworkConditions.Good;
		rig.Idle(15);

		bolt.NetworkId.Should().Be(rig.ServerBolts[0].NetworkId);
		rig.Returned.Should().Contain(bolt, "its spawn arrived, though the timeline can't go back to its ticks");
		rig.Mirror.Predicted.Should().Contain(bolt);
		long corrections = rig.Mirror.Corrections;

		rig.Idle(10);

		rig.Mirror.Corrections.Should().Be(corrections, "the server's word put it right as it came back");
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void A_shot_fired_before_its_shooter_s_first_tick_is_the_server_s_and_reaches_its_owner()
	{
		var rig = new Rig(NetworkConditions.Good);
		rig.JoinWithPlayer();
		int known = rig.ClientBolts.Count;

		rig.FireFromNewServerPlayer();
		rig.Idle(30);

		rig.ServerKeys.Should().BeEmpty("a tick before the first has nothing to key the spawn by");
		rig.ClientBolts.Should().HaveCount(known + 1, "its spawn, keyless, reached the owner");
		rig.ClientBolts[^1].NetworkId.Should().Be(rig.ServerBolts.Single().NetworkId);
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void A_shot_its_host_took_away_before_the_server_s_spawn_leaves_the_timeline_and_the_spawn_makes_another()
	{
		var rig = new Rig(NetworkConditions.Good);
		rig.JoinWithPlayer();

		rig.Press("fire");
		Bolt bolt = rig.ClientBolts.Should().ContainSingle().Subject;

		rig.Mirror.ForgetPredicted(bolt).Should().BeTrue();
		rig.Mirror.Predicted.Should().NotContain(bolt);
		rig.Idle(30);

		rig.Despawned
			.Should().NotContain(bolt, "its host took it away already");
		rig.Limbo
			.Should().NotContain(bolt);
		Bolt made = rig.ClientBolts
			.Should().HaveCount(2, "the server's spawn found nothing to bind").And.Subject.Last();
		made.NetworkId
			.Should().Be(rig.ServerBolts.Single().NetworkId);
		rig.Mirror.Predicted
			.Should().Contain(made);
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void An_ability_from_a_shot_its_host_took_away_is_from_the_server_s_shot_once_it_arrives()
	{
		var rig = new Rig(NetworkConditions.Good);
		rig.JoinWithPlayer();
		GrantWithShot(rig.ServerAssets, rig.ServerPlayer, () => rig.ServerBolts[0]);
		GrantWithShot(rig.Assets, rig.ClientPlayer!, () => rig.ClientBolts[0]);

		// A packet holds one entry, so the server's word of the ability comes before its spawn of the shot.
		rig.Server.Replication!.BudgetBytes = 1;
		rig.Press("fire");
		Bolt bolt = rig.ClientBolts.Should().ContainSingle().Subject;
		EntityAbilities abilities = rig.ClientPlayer!.Abilities;
		abilities.TryGetAbility(rig.Assets.Fade, out AbilityHandle? fade, bolt, exactSourceMatch: true)
			.Should().BeTrue();

		for (int i = 0; i < 90 && !rig.Limbo.Contains(bolt); i++)
		{
			rig.Idle(1);
		}

		rig.Limbo.Should().Contain(bolt);
		rig.Mirror.ForgetPredicted(bolt).Should().BeTrue();
		rig.Server.Replication.BudgetBytes = ReplicationServer.DefaultBudgetBytes;
		rig.Idle(15);

		Bolt made = rig.ClientBolts.Should().HaveCount(2).And.Subject.Last();
		abilities.TryGetAbility(rig.Assets.Fade, out AbilityHandle? found, made, exactSourceMatch: true)
			.Should().BeTrue();
		found.Should().Be(fade);
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void An_ability_from_a_shot_is_not_taken_for_one_from_a_shot_only_the_server_made()
	{
		var rig = new Rig(NetworkConditions.Good);
		rig.JoinWithPlayer();
		EntityAbilities abilities = rig.ClientPlayer!.Abilities;
		Action<GraphContext, int> serverShoot = rig.ServerAssets.Shoot!;
		Action<GraphContext, int> clientShoot = rig.Assets.Shoot!;
		int shots = 0;
		rig.ServerAssets.Shoot = (context, node) =>
		{
			serverShoot(context, node);
			rig.ServerPlayer.Abilities.GrantAbilityPermanently(
				rig.ServerAssets.Fade, rig.ServerBolts.Count, LevelComparison.None, rig.ServerBolts[^1]);
		};
		rig.Assets.Shoot = (context, node) =>
		{
			rig.ClientRefuses = ++shots % 2 == 1;
			clientShoot(context, node);

			if (!rig.ClientRefuses)
			{
				abilities.GrantAbilityPermanently(rig.Assets.Fade, 2, LevelComparison.None, rig.ClientBolts[0]);
			}
		};

		// A packet holds one entry, so the server's word of the abilities comes before its spawns of the shots.
		rig.Server.Replication!.BudgetBytes = 1;
		rig.Press("volley");
		Bolt mine = rig.ClientBolts.Should().ContainSingle().Subject;
		abilities.TryGetAbility(rig.Assets.Fade, out AbilityHandle? fade, mine, exactSourceMatch: true)
			.Should().BeTrue();

		for (int i = 0; i < 90 && !rig.Limbo.Contains(mine); i++)
		{
			rig.Idle(1);
		}

		rig.Limbo.Should().Contain(mine);
		rig.Server.Replication.BudgetBytes = ReplicationServer.DefaultBudgetBytes;
		rig.Idle(15);
		long corrections = rig.Mirror.Corrections;
		rig.Idle(10);

		mine.NetworkId.Should().Be(rig.ServerBolts[1].NetworkId);
		abilities.TryGetAbility(rig.Assets.Fade, out AbilityHandle? found, mine, exactSourceMatch: true)
			.Should().BeTrue();
		found.Should().Be(fade);
		fade!.Level.Should().Be(2);
		IForgeEntity theirs = rig.Mirror.Find(rig.ServerBolts[0].NetworkId)!;
		abilities.TryGetAbility(rig.Assets.Fade, out AbilityHandle? other, theirs, exactSourceMatch: true)
			.Should().BeTrue();
		other!.Level.Should().Be(1);
		rig.Mirror.Corrections.Should().Be(corrections);

		rig.ServerPlayer.Abilities.TryGetAbility(
			rig.ServerAssets.Fade, out AbilityHandle? gone, rig.ServerBolts[0], exactSourceMatch: true)
			.Should().BeTrue();
		rig.ServerPlayer.Abilities.ClearAbility(gone!);
		rig.Idle(15);

		fade.IsValid.Should().BeTrue();
		other.IsValid.Should().BeFalse();
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void An_ability_from_a_shot_stays_as_the_server_clears_another_shot_s_before_either_is_confirmed()
	{
		var rig = new Rig(NetworkConditions.Good);
		rig.JoinWithPlayer();
		GrantWithShot(rig.ServerAssets, rig.ServerPlayer, () => rig.ServerBolts[^1]);
		GrantWithShot(rig.Assets, rig.ClientPlayer!, () => rig.ClientBolts[^1]);
		rig.Server.Replication!.BudgetBytes = 1;
		rig.Press("volley");
		rig.ClientBolts.Should().HaveCount(2);
		EntityAbilities abilities = rig.ClientPlayer!.Abilities;
		abilities.TryGetAbility(
			rig.Assets.Fade, out AbilityHandle? cleared, rig.ClientBolts[0], exactSourceMatch: true)
			.Should().BeTrue();
		abilities.TryGetAbility(rig.Assets.Fade, out AbilityHandle? kept, rig.ClientBolts[1], exactSourceMatch: true)
			.Should().BeTrue();

		for (int i = 0; i < 90 && rig.ServerBolts.Count < 2; i++)
		{
			rig.Idle(1);
		}

		rig.ServerPlayer.Abilities.TryGetAbility(
			rig.ServerAssets.Fade, out AbilityHandle? gone, rig.ServerBolts[0], exactSourceMatch: true)
			.Should().BeTrue();
		rig.ServerPlayer.Abilities.ClearAbility(gone!);

		for (int i = 0; i < 90 && cleared!.IsValid && kept!.IsValid; i++)
		{
			rig.Idle(1);
		}

		rig.ClientBolts.Should().OnlyContain(x => !x.NetworkId.IsValid);
		cleared!.IsValid.Should().BeFalse();
		kept!.IsValid.Should().BeTrue();

		rig.Server.Replication.BudgetBytes = ReplicationServer.DefaultBudgetBytes;
		rig.Idle(15);

		kept.IsValid.Should().BeTrue();
		rig.ClientBolts[1].NetworkId.Should().Be(rig.ServerBolts[1].NetworkId);
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void A_bound_shot_its_host_took_away_is_let_go_and_the_server_s_word_of_it_finds_nothing()
	{
		var rig = new Rig(NetworkConditions.Good);
		rig.JoinWithPlayer();

		rig.Press("fire");
		Bolt bolt = rig.ClientBolts.Should().ContainSingle().Subject;
		rig.Idle(30);
		NetworkEntityId id = bolt.NetworkId;
		id.IsValid.Should().BeTrue();

		rig.Mirror.ForgetPredicted(bolt).Should().BeTrue();
		rig.Mirror.ForgetPredicted(bolt).Should().BeFalse("it's no longer one this client predicts");
		rig.Idle(120);

		rig.Mirror.Find(id).Should().BeNull();
		rig.Mirror.Predicted.Should().NotContain(bolt);
		rig.ServerBolts.Should().BeEmpty("the server's faded and went");
		rig.Despawned.Should().NotContain(bolt, "its host took it away already");
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void A_spawn_its_host_takes_away_as_it_spawns_never_joins_and_copies_of_it_make_nothing()
	{
		var rig = new Rig(NetworkConditions.Good);
		rig.JoinWithPlayer();
		rig.ClientRefuses = true;
		rig.ForgetsOnSpawn = true;

		rig.Press("fire");
		rig.Idle(30);

		Bolt bolt = rig.ClientBolts.Should().ContainSingle("copies of the spawn on their way made no other").Subject;
		rig.Mirror.Predicted.Should().NotContain(bolt, "its host took it away as it spawned");
		rig.Mirror.Find(bolt.NetworkId).Should().BeNull();

		rig.Idle(90);

		rig.ServerBolts.Should().BeEmpty("the server's faded and went");
		rig.ClientBolts.Should().ContainSingle();
		rig.Despawned.Should().NotContain(bolt, "its host took it away already");
	}

	[Fact]
	[Trait("Networking", "Prediction")]
	public void An_effect_on_a_player_and_its_shot_stays_the_shots_as_the_server_hands_the_players_over()
	{
		var rig = new Rig(NetworkConditions.Good, boltSeconds: 5);
		rig.JoinWithPlayer();
		Player other = rig.AddServerPlayer();
		rig.Idle(30);
		Player player = rig.ClientPlayer!;
		rig.ServerAssets.Shot = x => Share(rig.ServerAssets, rig.ServerPlayer, x);
		rig.Assets.Shot = x => Share(rig.Assets, player, x);
		rig.Press("fire");
		rig.Idle(30);
		Bolt bolt = rig.ClientBolts.Single();
		int changes = 0;
		bolt.EffectsManager.OnActiveEffectChanged += _ => changes++;

		rig.ServerPlayer.EffectsManager.ApplyEffect(
			new Effect(rig.ServerAssets.Banner, new EffectOwnership(other, other)));
		rig.Idle(30);

		OwnerOn(player).Should().Be(rig.Mirror.Find(other.NetworkId));
		OwnerOn(bolt).Should().Be(player);
		changes.Should().Be(0);

		static void Share(Assets assets, Player player, Bolt bolt)
		{
			var effect = new Effect(assets.Banner, new EffectOwnership(player, player));
			player.EffectsManager.ApplyEffect(effect);
			bolt.EffectsManager.ApplyEffect(effect);
		}

		static IForgeEntity? OwnerOn(IForgeEntity entity)
		{
			return entity.EffectsManager.GetActiveEffects().Single().Effect!.Ownership.Owner;
		}
	}

	private static void GrantWithShot(Assets assets, Player player, Func<Bolt> shot)
	{
		Action<GraphContext, int> shoot = assets.Shoot!;
		assets.Shoot = (context, node) =>
		{
			shoot(context, node);
			player.Abilities.GrantAbilityPermanently(assets.Fade, 1, LevelComparison.None, shot());
		};
	}

	// Has the player nothing but an ability bound to fire that shoots on the server alone.
	private static void GrantScout(Player player, Assets assets)
	{
		player.Abilities.ClearAllAbilities();
		Graph graph = assets.Shooting(1, NodeRegion.ServerOnly);
		var scout = new AbilityData(
			"Scout",
			behaviorFactory: () => new GraphAbilityBehavior(graph),
			inputBinding: AbilityInputBinding.ForAction("fire"));
		player.Abilities.GrantAbilityPermanently(scout, 1, LevelComparison.None, player);
	}

	private sealed class Assets
	{
		public TagsManager Tags { get; } = new(_tagNames);

		public NetworkAssetRegistry Registry { get; } = new();

		// Half a second: -0.5 to the speed, and the state.slowed tag.
		public EffectData Slow { get; }

		// Lasts, and goes to the owner of its last stack.
		public EffectData Banner { get; }

		// Bound to fire: shoots a bolt.
		public AbilityData Fire { get; }

		// Bound to fire and named as the other is: shoots a bolt on the server alone.
		public AbilityData ServerFire { get; }

		// Bound to volley: shoots two bolts from one node.
		public AbilityData Volley { get; }

		// A bolt's: frees it after its seconds, one by default.
		public AbilityData Fade { get; }

		// A bolt's, running from its setup: shoots as it hears an event.
		public AbilityData Answer { get; }

		// Whether a bolt has Fire and Answer too, for its shooter to set off.
		public bool BoltsAnswer { get; set; }

		// Makes the bolts a graph shoots, on its machine, with the node's index.
		public Action<GraphContext, int>? Shoot { get; set; }

		// Told of each bolt a graph shot, on its machine.
		public Action<Bolt>? Shot { get; set; }

		// Frees a bolt its graph is done with, on its machine.
		public Action<IForgeEntity>? Vanish { get; set; }

		public Assets(double boltSeconds = 1)
		{
			Slow = new EffectData(
				"Slow",
				new DurationData(
					DurationType.HasDuration,
					new ModifierMagnitude(MagnitudeCalculationType.ScalableFloat, new ScalableFloat(0.5f))),
				[
					new Modifier(
						SpeedAttribute,
						ModifierOperation.FlatBonus,
						new ModifierMagnitude(MagnitudeCalculationType.ScalableFloat, new ScalableFloat(-50))),
				],
				effectComponents:
				[
					new ModifierTagsEffectComponent(new TagContainer(Tags, [Tag.RequestTag(Tags, "state.slowed")])),
				]);

			Banner = new EffectData(
				"Banner",
				new DurationData(DurationType.Infinite),
				stackingData: new StackingData(
					new ScalableInt(3),
					new ScalableInt(1),
					StackPolicy.AggregateByTarget,
					StackLevelPolicy.SegregateLevels,
					StackMagnitudePolicy.Sum,
					StackOverflowPolicy.AllowApplication,
					StackExpirationPolicy.ClearEntireStack,
					OwnerDenialPolicy: StackOwnerDenialPolicy.AlwaysAllow,
					OwnerOverridePolicy: StackOwnerOverridePolicy.Override,
					OwnerOverrideStackCountPolicy: StackOwnerOverrideStackCountPolicy.IncreaseStacks));

			Graph fire = Shooting(1);
			Fire = new AbilityData(
				"Fire",
				behaviorFactory: () => new GraphAbilityBehavior(fire),
				inputBinding: AbilityInputBinding.ForAction("fire"));

			Graph serverFire = Shooting(1);
			ServerFire = new AbilityData(
				"Fire",
				behaviorFactory: () => new GraphAbilityBehavior(serverFire),
				inputBinding: AbilityInputBinding.ForAction("fire"),
				serverOnly: true);

			Graph volley = Shooting(2);
			Volley = new AbilityData(
				"Volley",
				behaviorFactory: () => new GraphAbilityBehavior(volley),
				inputBinding: AbilityInputBinding.ForAction("volley"));

			Graph fade = Fading(boltSeconds);
			Fade = new AbilityData("Fade", behaviorFactory: () => new GraphAbilityBehavior(fade));

			Graph answer = Answering();
			Answer = new AbilityData("Answer", behaviorFactory: () => new GraphAbilityBehavior(answer));

			Registry.Register(AssetKind.Scene, "uid://player", "Player");
			Registry.Register(AssetKind.Scene, "uid://bolt", "Bolt");
			Registry.Register(AssetKind.Effect, "uid://slow", Slow);
			Registry.Register(AssetKind.Effect, "uid://banner", Banner);
			Registry.Register(AssetKind.Ability, "uid://fire", Fire);
			Registry.Register(AssetKind.Ability, "uid://server_fire", ServerFire);
			Registry.Register(AssetKind.Ability, "uid://volley", Volley);
			Registry.Register(AssetKind.Ability, "uid://fade", Fade);
			Registry.Register(AssetKind.Ability, "uid://answer", Answer);
			Registry.Seal();
		}

		public Graph Shooting(int bolts, NodeRegion region = NodeRegion.None)
		{
			var graph = new Graph();
			var shoot = new ShootNode(this, bolts) { Region = region };
			graph.AddNode(shoot);
			graph.AddConnection(new Connection(
				graph.EntryNode.OutputPorts[EntryNode.OutputPort],
				shoot.InputPorts[ActionNode.InputPort]));
			return graph;
		}

		private Graph Answering()
		{
			var graph = new Graph();
			var listener = new EventListenerNode();
			var shoot = new ShootNode(this, 1);
			graph.AddNode(listener);
			graph.AddNode(shoot);
			graph.VariableDefinitions.DefineObjectVariable("heard", Tag.RequestTag(Tags, "state.slowed"));
			graph.VariableDefinitions.DefineObjectProperty("owner", new AbilityOwnerResolver());
			listener.BindInput(EventListenerNode.EventTagInput, "heard");
			listener.BindInput(EventListenerNode.ListenOnInput, "owner");
			graph.AddConnection(new Connection(
				graph.EntryNode.OutputPorts[EntryNode.OutputPort],
				listener.InputPorts[StateNode<EventListenerNodeContext>.InputPort]));
			graph.AddConnection(new Connection(
				listener.OutputPorts[EventListenerNode.OnEventPort],
				shoot.InputPorts[ActionNode.InputPort]));
			return graph;
		}

		private Graph Fading(double seconds)
		{
			var graph = new Graph();
			var wait = new TimerNode();
			var vanish = new VanishNode(this);
			graph.AddNode(wait);
			graph.AddNode(vanish);
			graph.VariableDefinitions.DefineProperty(
				"length", new VariantResolver(new Variant128(seconds), typeof(double)));
			wait.BindInput(TimerNode.DurationInput, "length");
			graph.AddConnection(new Connection(
				graph.EntryNode.OutputPorts[EntryNode.OutputPort],
				wait.InputPorts[StateNode<StateNodeContext>.InputPort]));
			graph.AddConnection(new Connection(
				wait.OutputPorts[TimerNode.OnTimerEndPort],
				vanish.InputPorts[ActionNode.InputPort]));
			return graph;
		}
	}

	// Shoots bolts through its machine's spawning, as a networked scene's spawn node would.
	private sealed class ShootNode(Assets assets, int bolts) : ActionNode
	{
		protected override void Execute(GraphContext graphContext)
		{
			for (int i = 0; i < bolts; i++)
			{
				assets.Shoot!(graphContext, Index);
			}
		}
	}

	private sealed class VanishNode(Assets assets) : ActionNode
	{
		protected override void Execute(GraphContext graphContext)
		{
			graphContext.TryGetActivationContext(out AbilityBehaviorContext? context);
			assets.Vanish!(context!.Owner);
		}
	}

	// Walks along X at the speed attribute, a hundredth of a unit per point each second, while right is held.
	private sealed class WalkingMover(Player player) : IEntityMover
	{
		public BodyState Body { get; private set; } =
			new(Vector3.Zero, Quaternion.Identity, Vector3.Zero, Grounded: true);

		public Action? Moving { get; set; }

		public Action? Capturing { get; set; }

		public void Move(double fixedDeltaTime)
		{
			Moving?.Invoke();
			float speed = player.Input!.IsHeld("right") ? player.Attributes[SpeedAttribute].CurrentValue / 100f : 0f;
			var velocity = new Vector3(speed, 0, 0);
			Body = Body with { Position = Body.Position + (velocity * (float)fixedDeltaTime), Velocity = velocity };
		}

		public BodyState CaptureState()
		{
			Capturing?.Invoke();
			return Body;
		}

		public void RestoreState(in BodyState state)
		{
			Body = state;
		}
	}

	// Flies along X at a bolt's speed.
	private sealed class FlyingMover(Vector3 from, float speed) : IEntityMover
	{
		public BodyState Body { get; private set; } =
			new(from, Quaternion.Identity, new Vector3(speed, 0, 0), Grounded: false);

		public void Move(double fixedDeltaTime)
		{
			Body = Body with { Position = Body.Position + (Body.Velocity * (float)fixedDeltaTime) };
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
		public NetworkEntityId NetworkId { get; set; }

		public DeterministicRandom? Random { get; init; }

		public EntityAttributes Attributes { get; }

		public EntityTags Tags { get; }

		public EffectsManager EffectsManager { get; }

		public CuesManager CuesManager { get; }

		public EntityAbilities Abilities { get; }

		public EventManager Events { get; } = new();

		public Variables SharedVariables { get; } = new();

		public EntityInput? Input { get; } = new(_actions);

		public WalkingMover Mover { get; }

		IEntityMover? IForgeEntity.Mover => Mover;

		public Player(Assets assets, CuesManager cues)
		{
			Attributes = new EntityAttributes(this, new TestAttributeSet());
			Tags = new EntityTags(new TagContainer(assets.Tags));
			EffectsManager = new EffectsManager(this, cues);
			CuesManager = cues;
			Abilities = new EntityAbilities(this);
			Mover = new WalkingMover(this);
			Abilities.GrantAbilityPermanently(assets.Fire, 1, LevelComparison.None, this);
			Abilities.GrantAbilityPermanently(assets.Volley, 1, LevelComparison.None, this);
		}
	}

	private sealed class Bolt : IForgeEntity
	{
		private readonly Assets _assets;

		public static float Speed => 5;

		public NetworkEntityId NetworkId { get; set; }

		public DeterministicRandom? Random { get; init; }

		public EntityAttributes Attributes { get; }

		public EntityTags Tags { get; }

		public EffectsManager EffectsManager { get; }

		public CuesManager CuesManager { get; }

		public EntityAbilities Abilities { get; }

		public EventManager Events { get; } = new();

		public Variables SharedVariables { get; } = new();

		public EntityInput? Input => null;

		public FlyingMover Mover { get; }

		public Vector3 Position => Mover.Body.Position;

		IEntityMover? IForgeEntity.Mover => Mover;

		public Bolt(Assets assets, CuesManager cues, Vector3 from)
		{
			Attributes = new EntityAttributes(this);
			Tags = new EntityTags(new TagContainer(assets.Tags));
			EffectsManager = new EffectsManager(this, cues);
			CuesManager = cues;
			Abilities = new EntityAbilities(this);
			Mover = new FlyingMover(from, Speed);
			_assets = assets;
		}

		// Its setup, as a scene's would: it starts fading.
		public void Setup()
		{
			Abilities.GrantAbilityPermanently(_assets.Fade, 1, LevelComparison.None, this).TryActivate(out _);

			if (_assets.BoltsAnswer)
			{
				Abilities.GrantAbilityPermanently(_assets.Fire, 1, LevelComparison.None, this);
				Abilities.GrantAbilityPermanently(_assets.Answer, 1, LevelComparison.None, this).TryActivate(out _);
			}
		}
	}

	private sealed class Rig : IReplicationHost
	{
		private readonly ConditionedTransport _clientLink;
		private readonly ClockDilation _dilation = new();
		private readonly List<Bolt> _serverVanished = [];
		private InputFrame _frame;
		private double _time;

		public Assets ServerAssets { get; }

		public Assets Assets { get; }

		public NetworkSession Server { get; }

		public NetworkSession Client { get; }

		public CuesManager ServerCues { get; } = new();

		public CuesManager ClientCues { get; } = new() { DeferDispatch = true };

		public Player ServerPlayer { get; private set; } = null!;

		public Player? ClientPlayer { get; private set; }

		public List<Bolt> ServerBolts { get; } = [];

		public List<Bolt> ClientBolts { get; } = [];

		public List<SpawnKey> ServerKeys { get; } = [];

		public List<SpawnKey> ClientKeys { get; } = [];

		public List<IForgeEntity> Limbo { get; } = [];

		public List<IForgeEntity> Returned { get; } = [];

		public List<IForgeEntity> Despawned { get; } = [];

		// Whether the server's graph shoots without the server making the bolt.
		public bool ServerRefuses { get; set; }

		// Whether the client's graph shoots without the client making the bolt, leaving it to the server's spawn.
		public bool ClientRefuses { get; set; }

		// Whether the client's host takes away each bolt the server's spawn makes, as it spawns.
		public bool ForgetsOnSpawn { get; set; }

		// Whether the client's graph frees each bolt in the tick it makes it in.
		public bool FreesAtOnce { get; set; }

		// How many ticks behind the newest state the client shows the server's, holding packets until then.
		public int? ShowsBehind { get; set; }

		public ConditionedTransport ServerLink { get; }

		public ReplicationClient Mirror => Client.Mirror!;

		// How many ticks the client's clock is ahead of the server's.
		public long TicksAhead => Client.Clock.Tick - Server.Clock.Tick;

		public Rig(NetworkConditions conditions, NetworkConditions? clientConditions = null, double boltSeconds = 1)
		{
			ServerAssets = new Assets(boltSeconds);
			Assets = new Assets(boltSeconds);
			var network = new LoopbackNetwork();
			ServerLink = new ConditionedTransport(network.Server, conditions, new DeterministicRandom(1));
			_clientLink = new ConditionedTransport(
				network.Connect(),
				clientConditions ?? conditions,
				new DeterministicRandom(31));
			Server = new NetworkSession(
				ServerLink,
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
			Mirror.Host = this;
			Mirror.EnteredLimbo += Limbo.Add;
			Mirror.LeftLimbo += Returned.Add;
			Mirror.Spawned += x =>
			{
				(x as Bolt)?.Setup();

				if (ForgetsOnSpawn && x is Bolt)
				{
					Mirror.ForgetPredicted(x).Should().BeTrue();
				}
			};
			ServerAssets.Shoot = ServerShoot;
			ServerAssets.Vanish = x => _serverVanished.Add((Bolt)x);
			Assets.Shoot = ClientShoot;
			Assets.Vanish = x => Mirror.PredictDespawn(x).Should().BeTrue();
		}

		public void JoinWithPlayer()
		{
			for (int i = 0; i < 120 && Client.State != SessionState.Ready; i++)
			{
				Step();
			}

			Client.State.Should().Be(SessionState.Ready);
			NetworkEntityId id = Server.Replication!.AllocateId();
			ServerPlayer = new Player(ServerAssets, ServerCues)
			{
				NetworkId = id,
				Random = new DeterministicRandom(id.Value),
			};

			Server.Replication.Register(ServerPlayer, 0, Server.Peers[0].Id);

			for (int i = 0; i < 120 && ClientPlayer is null; i++)
			{
				Step();
			}

			ClientPlayer.Should().NotBeNull();
			Idle(60);
		}

		// Spawns a bolt of the server's for the client's peer, not from a graph, so no key finds it there.
		public void SpawnServerBolt()
		{
			NetworkEntityId id = Server.Replication!.AllocateId();
			var bolt = new Bolt(ServerAssets, ServerCues, Vector3.Zero)
			{
				NetworkId = id,
				Random = new DeterministicRandom(id.Value),
			};

			bolt.Setup();
			Server.Replication.Register(bolt, 1, Server.Peers[0].Id);
			ServerBolts.Add(bolt);
		}

		// Registers another player of the server's for the client's peer and fires its shot before its first tick.
		public void FireFromNewServerPlayer()
		{
			NetworkEntityId id = Server.Replication!.AllocateId();
			var player = new Player(ServerAssets, ServerCues)
			{
				NetworkId = id,
				Random = new DeterministicRandom(id.Value),
			};
			Server.Replication.Register(player, 0, Server.Peers[0].Id);
			player.Abilities.GrantedAbilities.First()
				.TryActivate(out _).Should().BeTrue();
		}

		// Registers a player of the server's own.
		public Player AddServerPlayer()
		{
			var player = new Player(ServerAssets, ServerCues) { NetworkId = Server.Replication!.AllocateId() };
			Server.Replication.Register(player, 0, PeerId.None);
			return player;
		}

		// Slows the server's player from outside its ticks, as the world would.
		public void SlowServerPlayer()
		{
			ServerPlayer.EffectsManager.ApplyEffect(
				new Effect(ServerAssets.Slow, new EffectOwnership(ServerPlayer, ServerPlayer)));
		}

		public void Press(string action)
		{
			ulong bit = 1UL << _actions.IndexOf(action);
			_frame = new InputFrame { Held = bit, Pressed = bit };
			Step();
			_frame = new InputFrame { Released = bit };
			Step();
			_frame = default;
		}

		public void Idle(int ticks)
		{
			_frame = default;

			for (int i = 0; i < ticks; i++)
			{
				Step();
			}
		}

		// One frame on both machines: what's in flight arrives, the client puts its timeline right, steers its clock
		// and predicts the ticks the step simulates, and the server sends what the last tick left and simulates the
		// next, its player and bolts together.
		public void Step()
		{
			_time += TickLength;
			ServerLink.Update(_time);
			_clientLink.Update(_time);
			Client.Update(_time);

			if (ShowsBehind is int behind)
			{
				Mirror.HoldsUntilShown = true;
				Mirror.Show(Mirror.LastServerTick - behind);
			}

			DilatedStep step = Client.State == SessionState.Ready
				? _dilation.Steer(Client.Clock.Tick, Client.ClockSync, _time, Client.ServerInputDepth)
				: new DilatedStep(Client.Clock.Tick, 1);
			Client.Clock.Set(step.FirstTick);

			if (Client.Input.NewestTick > Client.Clock.Tick)
			{
				Client.Input.Clear();
			}

			ClientPlayer?.Input!.Submit(_frame);

			for (int i = 0; i < step.Ticks; i++)
			{
				if (ClientPlayer is Player player)
				{
					Mirror.Predict(Client.Clock.Tick, TickLength);
					Client.SendInput(new InputCommand(Client.Clock.Tick, player.Input!.Current));
				}

				Client.Clock.Advance();
			}

			ClientCues.PresentCues();

			Server.Update(_time);
			Server.Replication!.Send(Server.Clock.Tick - 1);
			Server.TakeInput(Server.Clock.Tick);

			if (ServerPlayer is not null)
			{
				EntitySimulation.Tick([ServerPlayer, .. ServerBolts], Server.Clock.Tick, TickLength);
			}

			foreach (Bolt bolt in _serverVanished)
			{
				Server.Replication.Unregister(bolt);
				ServerBolts.Remove(bolt);
				EntitySimulation.Teardown(bolt);
			}

			_serverVanished.Clear();
			Server.Clock.Advance();
		}

		public IForgeEntity? SpawnPredicted(
			NetworkEntityId id,
			int sceneIndex,
			PeerId owner,
			BodyState? body,
			SpawnKey? key)
		{
			if (sceneIndex == 0)
			{
				return Spawn(id, sceneIndex, owner);
			}

			var bolt = new Bolt(Assets, ClientCues, body!.Value.Position)
			{
				NetworkId = id,
				Random = key is SpawnKey made ? Seeded(made, Client.SessionSeed) : new DeterministicRandom(id.Value),
			};

			ClientBolts.Add(bolt);
			return bolt;
		}

		public IForgeEntity? Spawn(NetworkEntityId id, int sceneIndex, PeerId owner)
		{
			if (sceneIndex != 0)
			{
				return null;
			}

			var player = new Player(Assets, ClientCues) { NetworkId = id, Random = new DeterministicRandom(id.Value) };

			if (owner == Client.LocalPeer)
			{
				ClientPlayer = player;
			}

			return player;
		}

		public void Despawn(IForgeEntity entity)
		{
			Despawned.Add(entity);
		}

		// Where a shot's bolt starts: ahead of its shooter, each of a node's bolts in a tick a step further.
		private static Vector3 Muzzle(IForgeEntity shooter, SpawnKey key)
		{
			return shooter.Mover!.CaptureState().Position + new Vector3(0.5f * (key.Sequence + 1), 0, 0);
		}

		private static DeterministicRandom Seeded(SpawnKey key, ulong sessionSeed)
		{
			var random = new DeterministicRandom(key.SeedFor(sessionSeed));
			random.BeginTick(0);
			return random;
		}

		private void ServerShoot(GraphContext graphContext, int node)
		{
			SpawnKey? key = Server.Replication!.KeySpawn(graphContext, node);

			if (ServerRefuses)
			{
				return;
			}

			NetworkEntityId id = Server.Replication.AllocateId();
			var bolt = new Bolt(
				ServerAssets,
				ServerCues,
				key is SpawnKey made ? Muzzle(ServerPlayer, made) : Vector3.Zero)
			{
				NetworkId = id,
				Random = key is SpawnKey seeded
					? Seeded(seeded, Server.SessionSeed)
					: new DeterministicRandom(id.Value),
			};

			if (key is SpawnKey keyed)
			{
				ServerKeys.Add(keyed);
			}

			bolt.Setup();
			ServerAssets.Shot?.Invoke(bolt);
			Server.Replication.Register(bolt, 1, Server.Peers[0].Id, key);
			ServerBolts.Add(bolt);
		}

		private void ClientShoot(GraphContext graphContext, int node)
		{
			SpawnKey key = Mirror.KeySpawn(graphContext, node)!.Value;

			if (ClientRefuses)
			{
				return;
			}

			if (Mirror.FindSpawn(key) is IForgeEntity found)
			{
				if (FreesAtOnce)
				{
					Mirror.PredictDespawn(found);
				}

				return;
			}

			var bolt = new Bolt(Assets, ClientCues, Muzzle(ClientPlayer!, key))
			{
				Random = Seeded(key, Client.SessionSeed),
			};

			if (!Mirror.PredictSpawn(bolt, key, x => bolt.NetworkId = x))
			{
				return;
			}

			bolt.Setup();
			Assets.Shot?.Invoke(bolt);
			ClientKeys.Add(key);
			ClientBolts.Add(bolt);

			if (FreesAtOnce)
			{
				Mirror.PredictDespawn(bolt);
			}
		}
	}
}
