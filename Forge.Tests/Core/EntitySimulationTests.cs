// Copyright © Gamesmiths Guild.

using FluentAssertions;
using Gamesmiths.Forge.Abilities;
using Gamesmiths.Forge.Core;
using Gamesmiths.Forge.Cues;
using Gamesmiths.Forge.Effects;
using Gamesmiths.Forge.Effects.Duration;
using Gamesmiths.Forge.Effects.Magnitudes;
using Gamesmiths.Forge.Effects.Modifiers;
using Gamesmiths.Forge.Statescript;
using Gamesmiths.Forge.Statescript.Nodes;
using Gamesmiths.Forge.Tags;
using Gamesmiths.Forge.Tests.Helpers;

namespace Gamesmiths.Forge.Tests.Core;

public class EntitySimulationTests(TagsAndCuesFixture fixture) : IClassFixture<TagsAndCuesFixture>
{
	// A power of two, so a duration authored as a float is exactly a whole number of steps. With 1/60 the float
	// duration is a hair longer than the double steps it is counted down by, and ends one tick later.
	private const double Step = 1.0 / 64.0;

	private const string Attribute = "TestAttributeSet.Attribute1";

	private readonly TagsManager _tagsManager = fixture.TagsManager;
	private readonly CuesManager _cuesManager = fixture.CuesManager;

	[Fact]
	[Trait("Simulation", "Tick")]
	public void An_entity_s_tick_is_the_one_it_was_last_begun_at()
	{
		var entity = new TestEntity(_tagsManager, _cuesManager);
		EntitySimulation.TickOf(entity).Should().Be(-1);

		EntitySimulation.Tick(entity, 7, Step);
		EntitySimulation.BeginTick(entity, 3);

		EntitySimulation.TickOf(entity).Should().Be(3, "a replay runs an earlier tick again");
	}

	[Fact]
	[Trait("Simulation", "Tick")]
	public void Ticks_advance_effects_by_the_fixed_step()
	{
		var entity = new TestEntity(_tagsManager, _cuesManager);
		entity.EffectsManager.ApplyEffect(BuffFor(seconds: 1.0, entity));

		for (long tick = 1; tick < 64; tick++)
		{
			EntitySimulation.Tick(entity, tick, Step);
		}

		entity.Attributes[Attribute].CurrentValue.Should().Be(
			11,
			"63 steps of a sixty-fourth of a second are short of one");

		EntitySimulation.Tick(entity, 64, Step);

		entity.Attributes[Attribute].CurrentValue.Should().Be(1, "the sixty-fourth step completes the second");
	}

	[Fact]
	[Trait("Simulation", "Tick")]
	public void Effects_advance_before_fixed_graphs_in_the_same_tick()
	{
		var entity = new TestEntity(_tagsManager, _cuesManager);
		var probe = new AttributeProbeNode(Attribute);
		ActivateGraph(entity, probe);

		entity.EffectsManager.ApplyEffect(BuffFor(seconds: Step, entity));
		entity.Attributes[Attribute].CurrentValue.Should().Be(11);

		EntitySimulation.Tick(entity, 1, Step);

		probe.SeenOnFixedUpdate.Should().Equal(
			[1],
			"the buff expires in this tick's effect pass, before the graph's fixed pass looks at the attribute");
	}

	[Fact]
	[Trait("Simulation", "Tick")]
	public void The_mover_moves_after_the_input_stage_and_before_effects_and_graphs()
	{
		var input = new EntityInput(new InputActionSet(["dash"]));
		var entity = new TestEntity(_tagsManager, _cuesManager) { Input = input };
		AbilityHandle dash = entity.Abilities.GrantAbilityPermanently(
			new AbilityData(
				"Dash",
				behaviorFactory: () => new LastingBehavior(),
				inputBinding: AbilityInputBinding.ForAction("dash")),
			1,
			LevelComparison.Higher,
			null);
		var mover = new ProbeMover(entity, dash);
		entity.Mover = mover;
		var probe = new AttributeProbeNode(Attribute);
		ActivateGraph(entity, probe);
		entity.EffectsManager.ApplyEffect(BuffFor(seconds: Step, entity));

		input.Submit(new InputFrame { Held = 0b1, Pressed = 0b1 });
		EntitySimulation.Tick(entity, 1, Step);

		mover.Moves.Should().Equal(
			[(Step, true, 11)],
			"the body moves by the step once, after the press activated the dash and before the buff expired");
		probe.SeenOnFixedUpdate.Should().Equal([1], "graphs advance after the buff expired");
	}

	[Fact]
	[Trait("Simulation", "Tick")]
	public void What_throws_keeps_neither_a_later_stage_nor_another_entity_from_the_tick()
	{
		TestEntity[] entities =
		[
			new(_tagsManager, _cuesManager) { Mover = new ThrowingMover() },
			new(_tagsManager, _cuesManager),
		];
		AttributeProbeNode[] probes = [new(Attribute), new(Attribute)];

		for (int i = 0; i < entities.Length; i++)
		{
			ActivateGraph(entities[i], probes[i]);
			entities[i].EffectsManager.ApplyEffect(BuffFor(seconds: Step, entities[i]));
		}

		Action tick = () => EntitySimulation.Tick(entities, 1, Step);

		tick.Should().Throw<InvalidOperationException>().WithMessage("mover");
		probes[0].SeenOnFixedUpdate.Should().Equal([1], "the buff ended and the graph advanced after it");
		probes[1].SeenOnFixedUpdate.Should().Equal([1], "the other entity has its tick too");
	}

	[Fact]
	[Trait("Simulation", "Tick")]
	public void An_ability_that_throws_keeps_no_other_from_the_tick()
	{
		var entity = new TestEntity(_tagsManager, _cuesManager);
		var behavior = new ThrowingBehavior();
		entity.Abilities.GrantAbilityPermanently(
			new AbilityData("Throws", behaviorFactory: () => behavior),
			1,
			LevelComparison.None,
			entity).TryActivate(out _).Should().BeTrue();
		var node = new TrackingStateNode();
		ActivateGraph(entity, node);

		entity.Invoking(x => EntitySimulation.Tick(x, 1, Step))
			.Should().Throw<InvalidOperationException>().WithMessage("ability");

		node.FixedUpdateCount.Should().Be(1);
	}

	[Theory]
	[Trait("Simulation", "Tick")]
	[InlineData(true)]
	[InlineData(false)]
	public void An_input_a_listener_replaces_still_has_its_tick(bool isRemoved)
	{
		var entity = new TestEntity(_tagsManager, _cuesManager);
		var input = new EntityInput(new InputActionSet(["jump"]));
		entity.Input = input;
		AbilityHandle jump = entity.Abilities.GrantAbilityPermanently(
			new AbilityData(
				"Jump",
				behaviorFactory: () => new ThrowingBehavior(),
				inputBinding: AbilityInputBinding.ForAction("jump")),
			1,
			LevelComparison.None,
			entity);
		var tag = Tag.RequestTag(_tagsManager, "simple.tag");
		entity.Events.Subscribe(
			tag,
			_ => entity.Input = isRemoved ? null : new EntityInput(new InputActionSet(["jump"])));
		input.Submit(new InputFrame { Held = 1, Pressed = 1 }.WithEvent(tag));

		entity.Invoking(x => EntitySimulation.Tick(x, 1, Step))
			.Should().Throw<InvalidOperationException>().WithMessage("ability");

		jump.IsActive.Should().BeTrue();
	}

	[Fact]
	[Trait("Simulation", "Tick")]
	public void Ticks_leave_the_frame_rail_alone()
	{
		var entity = new TestEntity(_tagsManager, _cuesManager);
		var node = new TrackingStateNode();
		ActivateGraph(entity, node);

		EntitySimulation.Tick(entity, 1, Step);

		node.FixedUpdateCount.Should().Be(1);
		node.UpdateCount.Should().Be(0);
	}

	[Fact]
	[Trait("Simulation", "Tick")]
	public void Each_tick_restarts_the_entity_random_for_that_tick()
	{
		var random = new DeterministicRandom(77UL);
		var entity = new TestEntity(_tagsManager, _cuesManager) { Random = random };
		var reference = new DeterministicRandom(77UL);

		EntitySimulation.Tick(entity, 5, Step);
		long drawnOnTickFive = random.NextInt64();

		reference.BeginTick(5);
		drawnOnTickFive.Should().Be(reference.NextInt64());

		EntitySimulation.Tick(entity, 5, Step);
		random.NextInt64().Should().Be(drawnOnTickFive, "replaying a tick repeats its rolls");
	}

	[Fact]
	[Trait("Simulation", "Tick")]
	public void An_entity_without_a_random_still_ticks()
	{
		var entity = new TestEntity(_tagsManager, _cuesManager);
		entity.EffectsManager.ApplyEffect(BuffFor(seconds: Step, entity));

		FluentActions.Invoking(() => EntitySimulation.Tick(entity, 1, Step)).Should().NotThrow();
		entity.Attributes[Attribute].CurrentValue.Should().Be(1);
	}

	[Theory]
	[Trait("Simulation", "Tick")]
	[InlineData(1)]
	[InlineData(300)]
	public void A_roll_on_another_entity_draws_from_its_current_tick(int drawsOnPreviousTick)
	{
		var target = new TestEntity(_tagsManager, _cuesManager) { Random = new DeterministicRandom(9UL) };
		var source = new TestEntity(_tagsManager, _cuesManager) { Random = new DeterministicRandom(8UL) };
		var roller = new TargetRollNode(target);
		ActivateGraph(source, roller);

		target.Random.BeginTick(1);

		for (int i = 0; i < drawsOnPreviousTick; i++)
		{
			target.Random.NextInt64();
		}

		EntitySimulation.Tick([source, target], 2, Step);

		var reference = new DeterministicRandom(9UL);
		reference.BeginTick(2);
		roller.Rolls.Should().Equal(
			[reference.NextInt64()],
			"the source advances first, but the target's random has already restarted for the tick");
	}

	private static Effect BuffFor(double seconds, TestEntity entity)
	{
		var effectData = new EffectData(
			"Buff",
			new DurationData(
				DurationType.HasDuration,
				new ModifierMagnitude(MagnitudeCalculationType.ScalableFloat, new ScalableFloat((float)seconds))),
			[
				new Modifier(
					Attribute,
					ModifierOperation.FlatBonus,
					new ModifierMagnitude(MagnitudeCalculationType.ScalableFloat, new ScalableFloat(10))),
			]);

		return new Effect(effectData, new EffectOwnership(entity, entity));
	}

	private static void ActivateGraph(TestEntity entity, Node stateNode)
	{
		var graph = new Graph();
		graph.AddNode(stateNode);
		graph.AddConnection(new Connection(
			graph.EntryNode.OutputPorts[EntryNode.OutputPort],
			stateNode.InputPorts[StateNode<StateNodeContext>.InputPort]));

		var abilityData = new AbilityData("Probe", behaviorFactory: () => new GraphAbilityBehavior(graph));
		AbilityHandle handle = entity.Abilities.GrantAbilityPermanently(abilityData, 1, LevelComparison.None, entity);
		handle.TryActivate(out _).Should().BeTrue();
	}

	private sealed class AttributeProbeNode(string attribute) : StateNode<StateNodeContext>
	{
		private readonly string _attribute = attribute;

		public List<int> SeenOnFixedUpdate { get; } = [];

		protected override void OnActivate(GraphContext graphContext)
		{
		}

		protected override void OnDeactivate(GraphContext graphContext)
		{
		}

		protected override void OnFixedUpdate(double deltaTime, GraphContext graphContext)
		{
			graphContext.TryGetActivationContext(out AbilityBehaviorContext? context).Should().BeTrue();
			SeenOnFixedUpdate.Add(context!.Owner.Attributes[_attribute].CurrentValue);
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

	private sealed class ThrowingBehavior : IAbilityBehavior
	{
		public void OnStarted(AbilityBehaviorContext context)
		{
		}

		public void OnEnded(AbilityBehaviorContext context)
		{
		}

		public void OnFixedUpdate(double deltaTime)
		{
			throw new InvalidOperationException("ability");
		}
	}

	private sealed class ThrowingMover : IEntityMover
	{
		public void Move(double fixedDeltaTime)
		{
			throw new InvalidOperationException("mover");
		}

		public BodyState CaptureState()
		{
			return default;
		}

		public void RestoreState(in BodyState state)
		{
		}
	}

	// Records each move's step, and what the input stage and the effects had done by then.
	private sealed class ProbeMover(IForgeEntity entity, AbilityHandle dash) : IEntityMover
	{
		private readonly IForgeEntity _entity = entity;
		private readonly AbilityHandle _dash = dash;

		public List<(double Step, bool DashActive, int Attribute)> Moves { get; } = [];

		public void Move(double fixedDeltaTime)
		{
			Moves.Add((fixedDeltaTime, _dash.IsActive, _entity.Attributes[Attribute].CurrentValue));
		}

		public BodyState CaptureState()
		{
			return default;
		}

		public void RestoreState(in BodyState state)
		{
		}
	}

	// Rolls on another entity's random, the way a chance-based effect applied to it would.
	private sealed class TargetRollNode(IForgeEntity target) : StateNode<StateNodeContext>
	{
		private readonly IForgeEntity _target = target;

		public List<long> Rolls { get; } = [];

		protected override void OnActivate(GraphContext graphContext)
		{
		}

		protected override void OnDeactivate(GraphContext graphContext)
		{
		}

		protected override void OnFixedUpdate(double deltaTime, GraphContext graphContext)
		{
			Rolls.Add(_target.Random!.NextInt64());
		}
	}
}
