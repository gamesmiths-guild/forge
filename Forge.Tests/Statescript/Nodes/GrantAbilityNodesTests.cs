// Copyright © Gamesmiths Guild.

using FluentAssertions;
using Gamesmiths.Forge.Abilities;
using Gamesmiths.Forge.Core;
using Gamesmiths.Forge.Cues;
using Gamesmiths.Forge.Statescript;
using Gamesmiths.Forge.Statescript.Nodes;
using Gamesmiths.Forge.Statescript.Nodes.Action;
using Gamesmiths.Forge.Statescript.Nodes.Condition;
using Gamesmiths.Forge.Statescript.Nodes.State;
using Gamesmiths.Forge.Statescript.Properties;
using Gamesmiths.Forge.Statescript.Providers;
using Gamesmiths.Forge.Tags;
using Gamesmiths.Forge.Tests.Helpers;

namespace Gamesmiths.Forge.Tests.Statescript.Nodes;

public class GrantAbilityNodesTests(TagsAndCuesFixture tagsAndCuesFixture) : IClassFixture<TagsAndCuesFixture>
{
	private readonly TagsManager _tagsManager = tagsAndCuesFixture.TagsManager;
	private readonly CuesManager _cuesManager = tagsAndCuesFixture.CuesManager;

	[Fact]
	[Trait("Graph", "GrantAbility")]
	public void Grant_ability_node_grants_while_active_and_revokes_on_deactivation()
	{
		var owner = new TestEntity(_tagsManager, _cuesManager);
		var abilityData = new AbilityData("Granted");

		var graph = new Graph();
		graph.VariableDefinitions.DefineObjectVariable("abilityData", abilityData);
		graph.VariableDefinitions.DefineObjectVariable<IForgeEntity>("target", owner);
		graph.VariableDefinitions.DefineObjectVariable<AbilityHandle>("grantedAbility");

		var grantNode = new GrantAbilityNode();
		grantNode.BindInput(GrantAbilityNode.AbilityDataInput, "abilityData");
		grantNode.BindInput(GrantAbilityNode.EntityInput, "target");
		grantNode.BindOutput(GrantAbilityNode.AbilityOutput, "grantedAbility");

		graph.AddNode(grantNode);
		graph.AddConnection(new Connection(
			graph.EntryNode.OutputPorts[EntryNode.OutputPort],
			grantNode.InputPorts[StateNode<GrantAbilityNodeContext>.InputPort]));

		var processor = new GraphProcessor(graph);
		processor.StartGraph();

		owner.Abilities.TryGetAbility(abilityData, out AbilityHandle? handle);
		handle.Should().NotBeNull();
		handle.IsValid.Should().BeTrue();

		processor.GraphContext.GraphVariables.TryGetObject("grantedAbility", out object? outputHandle)
			.Should().BeTrue();
		outputHandle.Should().Be(handle);

		processor.StopGraph();

		owner.Abilities.TryGetAbility(abilityData, out AbilityHandle? removedHandle);
		removedHandle.Should().BeNull();
	}

	[Fact]
	[Trait("Graph", "GrantAbility")]
	public void Grant_ability_node_takes_back_a_grant_whose_listener_threw()
	{
		var owner = new TestEntity(_tagsManager, _cuesManager);
		var graph = new Graph();
		graph.VariableDefinitions.DefineObjectVariable("abilityData", new AbilityData("Granted"));
		graph.VariableDefinitions.DefineObjectVariable<IForgeEntity>("target", owner);

		var grantNode = new GrantAbilityNode();
		grantNode.BindInput(GrantAbilityNode.AbilityDataInput, "abilityData");
		grantNode.BindInput(GrantAbilityNode.EntityInput, "target");
		graph.AddNode(grantNode);
		graph.AddConnection(new Connection(
			graph.EntryNode.OutputPorts[EntryNode.OutputPort],
			grantNode.InputPorts[StateNode<GrantAbilityNodeContext>.InputPort]));
		owner.Abilities.OnAbilityGranted += _ => throw new InvalidOperationException("listener");
		var processor = new GraphProcessor(graph);

		processor.Invoking(x => x.StartGraph()).Should().Throw<InvalidOperationException>().WithMessage("listener");
		owner.Abilities.GrantedAbilities.Should().ContainSingle();

		processor.StopGraph();

		owner.Abilities.GrantedAbilities.Should().BeEmpty();
	}

	[Theory]
	[Trait("Graph", "GrantAbility")]
	[InlineData(true)]
	[InlineData(false)]
	public void Grant_ability_node_takes_its_source_from_a_variable_before_a_property(bool isSet)
	{
		var owner = new TestEntity(_tagsManager, _cuesManager);
		var source = new TestEntity(_tagsManager, _cuesManager);
		TestEntity? chosen = isSet ? new TestEntity(_tagsManager, _cuesManager) : null;
		var abilityData = new AbilityData("Granted");

		var graph = new Graph();
		graph.VariableDefinitions.DefineObjectVariable("abilityData", abilityData);
		graph.VariableDefinitions.DefineObjectVariable<IForgeEntity>("source", chosen!);
		graph.VariableDefinitions.DefineObjectProperty("source", new AbilitySourceResolver());

		var grantNode = new GrantAbilityNode();
		grantNode.BindInput(GrantAbilityNode.AbilityDataInput, "abilityData");
		grantNode.BindInput(GrantAbilityNode.SourceInput, "source");
		graph.AddNode(grantNode);
		graph.AddConnection(new Connection(
			graph.EntryNode.OutputPorts[EntryNode.OutputPort],
			grantNode.InputPorts[StateNode<GrantAbilityNodeContext>.InputPort]));

		AbilityHandle granter = owner.Abilities.GrantAbilityPermanently(
			new AbilityData("Granter", behaviorFactory: () => new GraphAbilityBehavior(graph)),
			1,
			LevelComparison.None,
			source);
		granter.TryActivate(out _).Should().BeTrue();

		owner.Abilities.TryGetAbility(abilityData, out _, chosen, exactSourceMatch: true).Should().BeTrue();
	}

	[Fact]
	[Trait("Graph", "GrantAbility")]
	public void Grant_ability_node_output_feeds_try_activate_ability_node()
	{
		var owner = new TestEntity(_tagsManager, _cuesManager);

		var grantedGraph = new Graph();
		var captureNode = new CaptureGraphContextNode();
		grantedGraph.AddNode(captureNode);
		grantedGraph.AddConnection(new Connection(
			grantedGraph.EntryNode.OutputPorts[EntryNode.OutputPort],
			captureNode.InputPorts[ActionNode.InputPort]));

		var abilityData = new AbilityData(
			"Granted Proc",
			behaviorFactory: () => new GraphAbilityBehavior(grantedGraph));

		var graph = new Graph();
		graph.VariableDefinitions.DefineObjectVariable("abilityData", abilityData);
		graph.VariableDefinitions.DefineObjectVariable<IForgeEntity>("target", owner);
		graph.VariableDefinitions.DefineObjectVariable<AbilityHandle>("grantedAbility");

		var grantNode = new GrantAbilityNode();
		grantNode.BindInput(GrantAbilityNode.AbilityDataInput, "abilityData");
		grantNode.BindInput(GrantAbilityNode.EntityInput, "target");
		grantNode.BindOutput(GrantAbilityNode.AbilityOutput, "grantedAbility");

		var activateNode = new TryActivateAbilityNode();
		activateNode.BindInput(TryActivateAbilityNode.AbilityInput, "grantedAbility");

		graph.AddNode(grantNode);
		graph.AddNode(activateNode);
		graph.AddConnection(new Connection(
			graph.EntryNode.OutputPorts[EntryNode.OutputPort],
			grantNode.InputPorts[StateNode<GrantAbilityNodeContext>.InputPort]));
		graph.AddConnection(new Connection(
			grantNode.OutputPorts[StateNode<GrantAbilityNodeContext>.OnActivatePort],
			activateNode.InputPorts[ConditionNode.InputPort]));

		var processor = new GraphProcessor(graph);
		processor.StartGraph();

		captureNode.CapturedGraphContext.Should().NotBeNull();
	}

	[Fact]
	[Trait("Graph", "GrantAbility")]
	public void Grant_ability_permanently_node_grants_beyond_the_graph_lifetime()
	{
		var owner = new TestEntity(_tagsManager, _cuesManager);
		var abilityData = new AbilityData("Unlocked");

		var graph = new Graph();
		graph.VariableDefinitions.DefineObjectVariable("abilityData", abilityData);
		graph.VariableDefinitions.DefineObjectVariable<IForgeEntity>("target", owner);

		var grantNode = new GrantAbilityPermanentlyNode();
		grantNode.BindInput(GrantAbilityPermanentlyNode.AbilityDataInput, "abilityData");
		grantNode.BindInput(GrantAbilityPermanentlyNode.EntityInput, "target");

		graph.AddNode(grantNode);
		graph.AddConnection(new Connection(
			graph.EntryNode.OutputPorts[EntryNode.OutputPort],
			grantNode.InputPorts[ActionNode.InputPort]));

		var processor = new GraphProcessor(graph);
		processor.StartGraph();

		processor.GraphContext.IsActive.Should().BeFalse();

		owner.Abilities.TryGetAbility(abilityData, out AbilityHandle? handle);
		handle.Should().NotBeNull();
		handle.IsValid.Should().BeTrue();
	}

	[Fact]
	[Trait("Graph", "GrantAbility")]
	public void Try_activate_abilities_by_tag_node_routes_by_activation_result()
	{
		var owner = new TestEntity(_tagsManager, _cuesManager);
		var abilityTag = Tag.RequestTag(_tagsManager, "simple.tag");

		var behaviorGraph = new Graph();
		var captureNode = new CaptureGraphContextNode();
		behaviorGraph.AddNode(captureNode);
		behaviorGraph.AddConnection(new Connection(
			behaviorGraph.EntryNode.OutputPorts[EntryNode.OutputPort],
			captureNode.InputPorts[ActionNode.InputPort]));

		var abilityData = new AbilityData(
			"Tagged",
			abilityTags: abilityTag.GetSingleTagContainer(),
			behaviorFactory: () => new GraphAbilityBehavior(behaviorGraph));

		owner.Abilities.GrantAbilityPermanently(abilityData, 1, LevelComparison.None, sourceEntity: null);

		var graph = new Graph();
		graph.VariableDefinitions.DefineObjectVariable("tag", abilityTag);
		graph.VariableDefinitions.DefineObjectVariable<IForgeEntity>("entity", owner);

		var activateNode = new TryActivateAbilitiesByTagNode();
		activateNode.BindInput(TryActivateAbilitiesByTagNode.TagInput, "tag");
		activateNode.BindInput(TryActivateAbilitiesByTagNode.EntityInput, "entity");

		var onTrue = new TrackingActionNode();
		var onFalse = new TrackingActionNode();

		graph.AddNode(activateNode);
		graph.AddNode(onTrue);
		graph.AddNode(onFalse);
		graph.AddConnection(new Connection(
			graph.EntryNode.OutputPorts[EntryNode.OutputPort],
			activateNode.InputPorts[ConditionNode.InputPort]));
		graph.AddConnection(new Connection(
			activateNode.OutputPorts[ConditionNode.TruePort],
			onTrue.InputPorts[ActionNode.InputPort]));
		graph.AddConnection(new Connection(
			activateNode.OutputPorts[ConditionNode.FalsePort],
			onFalse.InputPorts[ActionNode.InputPort]));

		var processor = new GraphProcessor(graph);
		processor.StartGraph();

		onTrue.ExecutionCount.Should().Be(1);
		onFalse.ExecutionCount.Should().Be(0);
		captureNode.CapturedGraphContext.Should().NotBeNull();
	}

	[Fact]
	[Trait("Graph", "GrantAbility")]
	public void Cancel_abilities_node_spares_abilities_carrying_the_without_tags()
	{
		var owner = new TestEntity(_tagsManager, _cuesManager);
		var channelTag = Tag.RequestTag(_tagsManager, "simple.tag");
		var unstoppableTag = Tag.RequestTag(_tagsManager, "other.tag");

		AbilityHandle plainHandle = GrantAndActivateChannelingAbility(owner, "Channel", channelTag);
		AbilityHandle unstoppableHandle = GrantAndActivateChannelingAbility(
			owner,
			"Unstoppable Channel",
			channelTag,
			unstoppableTag);

		var graph = new Graph();
		graph.VariableDefinitions.DefineObjectVariable("withTag", channelTag);
		graph.VariableDefinitions.DefineObjectVariable("withoutTag", unstoppableTag);
		graph.VariableDefinitions.DefineObjectVariable<IForgeEntity>("target", owner);

		var cancelNode = new CancelAbilitiesNode();
		cancelNode.BindInput(CancelAbilitiesNode.WithTagsInput, "withTag");
		cancelNode.BindInput(CancelAbilitiesNode.WithoutTagsInput, "withoutTag");
		cancelNode.BindInput(CancelAbilitiesNode.TargetInput, "target");

		graph.AddNode(cancelNode);
		graph.AddConnection(new Connection(
			graph.EntryNode.OutputPorts[EntryNode.OutputPort],
			cancelNode.InputPorts[ActionNode.InputPort]));

		new GraphProcessor(graph).StartGraph();

		plainHandle.IsActive.Should().BeFalse();
		unstoppableHandle.IsActive.Should().BeTrue();
	}

	// Wiping every active ability is reachable through EntityAbilities.CancelAbilities, but it must not be what an
	// unconfigured node does by accident.
	[Fact]
	[Trait("Graph", "GrantAbility")]
	public void Cancel_abilities_node_with_both_tag_inputs_unbound_cancels_nothing()
	{
		var owner = new TestEntity(_tagsManager, _cuesManager);
		var channelTag = Tag.RequestTag(_tagsManager, "simple.tag");

		AbilityHandle handle = GrantAndActivateChannelingAbility(owner, "Channel", channelTag);

		var graph = new Graph();
		graph.VariableDefinitions.DefineObjectVariable<IForgeEntity>("target", owner);

		var cancelNode = new CancelAbilitiesNode();
		cancelNode.BindInput(CancelAbilitiesNode.TargetInput, "target");

		graph.AddNode(cancelNode);
		graph.AddConnection(new Connection(
			graph.EntryNode.OutputPorts[EntryNode.OutputPort],
			cancelNode.InputPorts[ActionNode.InputPort]));

		new GraphProcessor(graph).StartGraph();

		handle.IsActive.Should().BeTrue();
	}

	[Fact]
	[Trait("Graph", "GrantAbility")]
	public void Cancel_abilities_by_tag_node_cancels_matching_active_abilities()
	{
		var owner = new TestEntity(_tagsManager, _cuesManager);
		var abilityTag = Tag.RequestTag(_tagsManager, "simple.tag");
		var endedAbilities = new List<AbilityEndedData>();
		owner.Abilities.OnAbilityEnded += endedAbilities.Add;

		var behaviorGraph = new Graph();
		behaviorGraph.VariableDefinitions.DefineVariable("duration", 100.0);
		TimerNode timer = NodeBindings.CreateTimerNode("duration");
		behaviorGraph.AddNode(timer);
		behaviorGraph.AddConnection(new Connection(
			behaviorGraph.EntryNode.OutputPorts[EntryNode.OutputPort],
			timer.InputPorts[StateNode<TimerNodeContext>.InputPort]));

		var abilityData = new AbilityData(
			"Channel",
			abilityTags: abilityTag.GetSingleTagContainer(),
			behaviorFactory: () => new GraphAbilityBehavior(behaviorGraph));

		AbilityHandle handle = owner.Abilities.GrantAbilityPermanently(
			abilityData,
			1,
			LevelComparison.None,
			sourceEntity: null);
		handle.TryActivate(out _).Should().BeTrue();
		handle.IsActive.Should().BeTrue();

		var graph = new Graph();
		graph.VariableDefinitions.DefineObjectVariable("tag", abilityTag);
		graph.VariableDefinitions.DefineObjectVariable<IForgeEntity>("target", owner);

		var cancelNode = new CancelAbilitiesNode();
		cancelNode.BindInput(CancelAbilitiesNode.WithTagsInput, "tag");
		cancelNode.BindInput(CancelAbilitiesNode.TargetInput, "target");

		graph.AddNode(cancelNode);
		graph.AddConnection(new Connection(
			graph.EntryNode.OutputPorts[EntryNode.OutputPort],
			cancelNode.InputPorts[ActionNode.InputPort]));

		var processor = new GraphProcessor(graph);
		processor.StartGraph();

		handle.IsActive.Should().BeFalse();
		endedAbilities.Should().ContainSingle().Which.WasCanceled.Should().BeTrue();
	}

	[Fact]
	[Trait("Graph", "GrantAbility")]
	public void Try_activate_ability_node_activates_through_a_handle()
	{
		var owner = new TestEntity(_tagsManager, _cuesManager);

		var behaviorGraph = new Graph();
		var captureNode = new CaptureGraphContextNode();
		behaviorGraph.AddNode(captureNode);
		behaviorGraph.AddConnection(new Connection(
			behaviorGraph.EntryNode.OutputPorts[EntryNode.OutputPort],
			captureNode.InputPorts[ActionNode.InputPort]));

		var abilityData = new AbilityData(
			"Handle Activated",
			behaviorFactory: () => new GraphAbilityBehavior(behaviorGraph));

		AbilityHandle handle = owner.Abilities.GrantAbilityPermanently(
			abilityData,
			1,
			LevelComparison.None,
			sourceEntity: null);

		var graph = new Graph();
		graph.VariableDefinitions.DefineObjectVariable("ability", handle);

		var activateNode = new TryActivateAbilityNode();
		activateNode.BindInput(TryActivateAbilityNode.AbilityInput, "ability");

		var onTrue = new TrackingActionNode();

		graph.AddNode(activateNode);
		graph.AddNode(onTrue);
		graph.AddConnection(new Connection(
			graph.EntryNode.OutputPorts[EntryNode.OutputPort],
			activateNode.InputPorts[ConditionNode.InputPort]));
		graph.AddConnection(new Connection(
			activateNode.OutputPorts[ConditionNode.TruePort],
			onTrue.InputPorts[ActionNode.InputPort]));

		var processor = new GraphProcessor(graph);
		processor.StartGraph();

		onTrue.ExecutionCount.Should().Be(1);
		captureNode.CapturedGraphContext.Should().NotBeNull();
	}

	[Fact]
	[Trait("Graph", "GrantAbility")]
	public void Cancel_ability_node_cancels_the_running_ability()
	{
		var owner = new TestEntity(_tagsManager, _cuesManager);
		var endedAbilities = new List<AbilityEndedData>();
		owner.Abilities.OnAbilityEnded += endedAbilities.Add;

		var abilityGraph = new Graph();
		abilityGraph.VariableDefinitions.DefineVariable("delay", 1.0);
		TimerNode timer = NodeBindings.CreateTimerNode("delay");
		var cancelNode = new CancelAbilityNode();

		abilityGraph.AddNode(timer);
		abilityGraph.AddNode(cancelNode);
		abilityGraph.AddConnection(new Connection(
			abilityGraph.EntryNode.OutputPorts[EntryNode.OutputPort],
			timer.InputPorts[StateNode<TimerNodeContext>.InputPort]));
		abilityGraph.AddConnection(new Connection(
			timer.OutputPorts[TimerNode.OnTimerEndPort],
			cancelNode.InputPorts[ActionNode.InputPort]));

		var abilityData = new AbilityData(
			"Self Canceling",
			behaviorFactory: () => new GraphAbilityBehavior(abilityGraph));

		AbilityHandle handle = owner.Abilities.GrantAbilityPermanently(
			abilityData,
			1,
			LevelComparison.None,
			sourceEntity: null);
		handle.TryActivate(out _).Should().BeTrue();
		handle.IsActive.Should().BeTrue();

		owner.Abilities.FixedUpdateAbilities(1.0);

		handle.IsActive.Should().BeFalse();
		endedAbilities.Should().ContainSingle().Which.WasCanceled.Should().BeTrue();
	}

	[Fact]
	[Trait("Graph", "GrantAbility")]
	public void Grant_ability_and_activate_once_node_procs_the_ability()
	{
		var owner = new TestEntity(_tagsManager, _cuesManager);

		var behaviorGraph = new Graph();
		var captureNode = new CaptureGraphContextNode();
		behaviorGraph.AddNode(captureNode);
		behaviorGraph.AddConnection(new Connection(
			behaviorGraph.EntryNode.OutputPorts[EntryNode.OutputPort],
			captureNode.InputPorts[ActionNode.InputPort]));

		var abilityData = new AbilityData(
			"Proc",
			behaviorFactory: () => new GraphAbilityBehavior(behaviorGraph));

		var graph = new Graph();
		graph.VariableDefinitions.DefineObjectVariable("abilityData", abilityData);
		graph.VariableDefinitions.DefineObjectVariable<IForgeEntity>("entity", owner);
		graph.VariableDefinitions.DefineObjectVariable<AbilityHandle>("grantedAbility");

		var procNode = new TryGrantAbilityAndActivateOnceNode();
		procNode.BindInput(TryGrantAbilityAndActivateOnceNode.AbilityDataInput, "abilityData");
		procNode.BindInput(TryGrantAbilityAndActivateOnceNode.EntityInput, "entity");
		procNode.BindOutput(TryGrantAbilityAndActivateOnceNode.AbilityOutput, "grantedAbility");

		var onTrue = new TrackingActionNode();

		graph.AddNode(procNode);
		graph.AddNode(onTrue);
		graph.AddConnection(new Connection(
			graph.EntryNode.OutputPorts[EntryNode.OutputPort],
			procNode.InputPorts[ConditionNode.InputPort]));
		graph.AddConnection(new Connection(
			procNode.OutputPorts[ConditionNode.TruePort],
			onTrue.InputPorts[ActionNode.InputPort]));

		var processor = new GraphProcessor(graph);
		processor.StartGraph();

		onTrue.ExecutionCount.Should().Be(1);
		captureNode.CapturedGraphContext.Should().NotBeNull();

		// Transient grant: the ability is removed after it ends, so there is no lingering handle to output even
		// though the proc activated.
		owner.Abilities.TryGetAbility(abilityData, out AbilityHandle? handle);
		handle.Should().BeNull();

		processor.GraphContext.GraphVariables.TryGetObject("grantedAbility", out object? outputHandle)
			.Should().BeTrue();
		outputHandle.Should().BeNull();
	}

	[Fact]
	[Trait("Graph", "GrantAbility")]
	public void Try_grant_ability_and_activate_once_node_outputs_a_lingering_proc_handle()
	{
		var owner = new TestEntity(_tagsManager, _cuesManager);

		// No behavior factory means nothing ends the instance, so the transient grant outlives the node.
		var abilityData = new AbilityData("Lingering Proc");

		var graph = new Graph();
		graph.VariableDefinitions.DefineObjectVariable("abilityData", abilityData);
		graph.VariableDefinitions.DefineObjectVariable<IForgeEntity>("entity", owner);
		graph.VariableDefinitions.DefineObjectVariable<AbilityHandle>("grantedAbility");

		var procNode = new TryGrantAbilityAndActivateOnceNode();
		procNode.BindInput(TryGrantAbilityAndActivateOnceNode.AbilityDataInput, "abilityData");
		procNode.BindInput(TryGrantAbilityAndActivateOnceNode.EntityInput, "entity");
		procNode.BindOutput(TryGrantAbilityAndActivateOnceNode.AbilityOutput, "grantedAbility");

		var onTrue = new TrackingActionNode();

		graph.AddNode(procNode);
		graph.AddNode(onTrue);
		graph.AddConnection(new Connection(
			graph.EntryNode.OutputPorts[EntryNode.OutputPort],
			procNode.InputPorts[ConditionNode.InputPort]));
		graph.AddConnection(new Connection(
			procNode.OutputPorts[ConditionNode.TruePort],
			onTrue.InputPorts[ActionNode.InputPort]));

		var processor = new GraphProcessor(graph);
		processor.StartGraph();

		onTrue.ExecutionCount.Should().Be(1);

		owner.Abilities.TryGetAbility(abilityData, out AbilityHandle? handle).Should().BeTrue();
		handle!.IsActive.Should().BeTrue();

		processor.GraphContext.GraphVariables.TryGetObject("grantedAbility", out object? outputHandle)
			.Should().BeTrue();
		outputHandle.Should().Be(handle);
	}

	[Fact]
	[Trait("Graph", "GrantAbility")]
	public void Try_activate_ability_node_passes_activation_data_to_the_ability()
	{
		var owner = new TestEntity(_tagsManager, _cuesManager);
		var captured = new List<Shout>();

		AbilityHandle handle = owner.Abilities.GrantAbilityPermanently(
			new AbilityData("Shouter", behaviorFactory: () => new ShoutBehavior(captured)),
			1,
			LevelComparison.None,
			sourceEntity: null);

		var graph = new Graph();
		graph.VariableDefinitions.DefineVariable("volume", 8);
		graph.VariableDefinitions.DefineObjectVariable("ability", handle);
		graph.VariableDefinitions.DefineObjectProperty(
			"activationData",
			new AbilityActivatorResolver(new ShoutProvider()));

		var activateNode = new TryActivateAbilityNode();
		activateNode.BindInput(TryActivateAbilityNode.AbilityInput, "ability");
		activateNode.BindInput(TryActivateAbilityNode.ActivationDataInput, "activationData");

		var onTrue = new TrackingActionNode();

		graph.AddNode(activateNode);
		graph.AddNode(onTrue);
		graph.AddConnection(new Connection(
			graph.EntryNode.OutputPorts[EntryNode.OutputPort],
			activateNode.InputPorts[ConditionNode.InputPort]));
		graph.AddConnection(new Connection(
			activateNode.OutputPorts[ConditionNode.TruePort],
			onTrue.InputPorts[ActionNode.InputPort]));

		var processor = new GraphProcessor(graph);
		processor.StartGraph();

		onTrue.ExecutionCount.Should().Be(1);
		captured.Should().ContainSingle().Which.Volume.Should().Be(8);
	}

	[Fact]
	[Trait("Graph", "GrantAbility")]
	public void Try_activate_abilities_by_tag_node_passes_activation_data_to_matching_abilities()
	{
		var owner = new TestEntity(_tagsManager, _cuesManager);
		var abilityTag = Tag.RequestTag(_tagsManager, "simple.tag");
		TagContainer abilityTags = new(_tagsManager, [abilityTag]);

		var captured = new List<Shout>();
		int untypedStarts = 0;

		owner.Abilities.GrantAbilityPermanently(
			new AbilityData(
				"Typed",
				abilityTags: abilityTags,
				behaviorFactory: () => new ShoutBehavior(captured)),
			1,
			LevelComparison.None,
			sourceEntity: null);

		owner.Abilities.GrantAbilityPermanently(
			new AbilityData(
				"Untyped",
				abilityTags: abilityTags,
				behaviorFactory: () => new CountingBehavior(() => untypedStarts++)),
			1,
			LevelComparison.None,
			sourceEntity: null);

		var graph = new Graph();
		graph.VariableDefinitions.DefineVariable("volume", 4);
		graph.VariableDefinitions.DefineObjectVariable("tag", abilityTag);
		graph.VariableDefinitions.DefineObjectVariable<IForgeEntity>("entity", owner);
		graph.VariableDefinitions.DefineObjectProperty(
			"activationData",
			new AbilityActivatorResolver(new ShoutProvider()));

		var activateNode = new TryActivateAbilitiesByTagNode();
		activateNode.BindInput(TryActivateAbilitiesByTagNode.TagInput, "tag");
		activateNode.BindInput(TryActivateAbilitiesByTagNode.EntityInput, "entity");
		activateNode.BindInput(TryActivateAbilitiesByTagNode.ActivationDataInput, "activationData");

		var onTrue = new TrackingActionNode();

		graph.AddNode(activateNode);
		graph.AddNode(onTrue);
		graph.AddConnection(new Connection(
			graph.EntryNode.OutputPorts[EntryNode.OutputPort],
			activateNode.InputPorts[ConditionNode.InputPort]));
		graph.AddConnection(new Connection(
			activateNode.OutputPorts[ConditionNode.TruePort],
			onTrue.InputPorts[ActionNode.InputPort]));

		var processor = new GraphProcessor(graph);
		processor.StartGraph();

		onTrue.ExecutionCount.Should().Be(1);

		// The matching ability got the data; the one that does not accept it still activated without it.
		captured.Should().ContainSingle().Which.Volume.Should().Be(4);
		untypedStarts.Should().Be(1);
	}

	[Fact]
	[Trait("Graph", "GrantAbility")]
	public void Grant_ability_and_activate_once_node_passes_activation_data_to_the_ability()
	{
		var owner = new TestEntity(_tagsManager, _cuesManager);
		var captured = new List<Shout>();

		var abilityData = new AbilityData("Proc", behaviorFactory: () => new ShoutBehavior(captured));

		var graph = new Graph();
		graph.VariableDefinitions.DefineVariable("volume", 12);
		graph.VariableDefinitions.DefineObjectVariable("abilityData", abilityData);
		graph.VariableDefinitions.DefineObjectVariable<IForgeEntity>("entity", owner);
		graph.VariableDefinitions.DefineObjectProperty(
			"activationData",
			new AbilityActivatorResolver(new ShoutProvider()));

		var procNode = new TryGrantAbilityAndActivateOnceNode();
		procNode.BindInput(TryGrantAbilityAndActivateOnceNode.AbilityDataInput, "abilityData");
		procNode.BindInput(TryGrantAbilityAndActivateOnceNode.EntityInput, "entity");
		procNode.BindInput(TryGrantAbilityAndActivateOnceNode.ActivationDataInput, "activationData");

		var onTrue = new TrackingActionNode();

		graph.AddNode(procNode);
		graph.AddNode(onTrue);
		graph.AddConnection(new Connection(
			graph.EntryNode.OutputPorts[EntryNode.OutputPort],
			procNode.InputPorts[ConditionNode.InputPort]));
		graph.AddConnection(new Connection(
			procNode.OutputPorts[ConditionNode.TruePort],
			onTrue.InputPorts[ActionNode.InputPort]));

		var processor = new GraphProcessor(graph);
		processor.StartGraph();

		onTrue.ExecutionCount.Should().Be(1);
		captured.Should().ContainSingle().Which.Volume.Should().Be(12);

		// Transient grant: the ability is removed after it ends.
		owner.Abilities.TryGetAbility(abilityData, out AbilityHandle? handle);
		handle.Should().BeNull();
	}

	[Fact]
	[Trait("Graph", "GrantAbility")]
	public void Grant_ability_node_takes_back_a_grant_that_stopped_the_graph()
	{
		var owner = new TestEntity(_tagsManager, _cuesManager);
		var abilityData = new AbilityData("Granted");

		var graph = new Graph();
		graph.VariableDefinitions.DefineObjectVariable("abilityData", abilityData);
		graph.VariableDefinitions.DefineObjectVariable<IForgeEntity>("target", owner);

		var grantNode = new GrantAbilityNode();
		grantNode.BindInput(GrantAbilityNode.AbilityDataInput, "abilityData");
		grantNode.BindInput(GrantAbilityNode.EntityInput, "target");
		graph.AddNode(grantNode);
		graph.AddConnection(new Connection(
			graph.EntryNode.OutputPorts[EntryNode.OutputPort],
			grantNode.InputPorts[StateNode<GrantAbilityNodeContext>.InputPort]));

		var processor = new GraphProcessor(graph);

		// What hears of the grant ends the graph, whose stop runs the node's deactivation before the node holds it.
		owner.Abilities.OnAbilityGranted += _ => processor.StopGraph();
		processor.StartGraph();

		owner.Abilities.TryGetAbility(abilityData, out _).Should().BeFalse("the grant ended with its node");
	}

	[Fact]
	[Trait("Graph", "GrantAbility")]
	public void Grant_ability_permanently_node_writes_no_handle_into_a_graph_its_grant_started_over()
	{
		var owner = new TestEntity(_tagsManager, _cuesManager);
		var abilityData = new AbilityData("Unlocked");

		var graph = new Graph();
		graph.VariableDefinitions.DefineObjectVariable("abilityData", abilityData);
		graph.VariableDefinitions.DefineObjectVariable<IForgeEntity>("target", owner);
		graph.VariableDefinitions.DefineObjectVariable<AbilityHandle>("grantedAbility");

		var grantNode = new GrantAbilityPermanentlyNode();
		grantNode.BindInput(GrantAbilityPermanentlyNode.AbilityDataInput, "abilityData");
		grantNode.BindInput(GrantAbilityPermanentlyNode.EntityInput, "target");
		grantNode.BindOutput(GrantAbilityPermanentlyNode.AbilityOutput, "grantedAbility");
		NodeBindings.AddOnFirstRunOnly(graph, grantNode);

		var processor = new GraphProcessor(graph);

		// What hears of the grant ends the graph, and it starts over before the node returns.
		owner.Abilities.OnAbilityGranted += _ => processor.StopGraph();
		NodeBindings.RestartOnFirstCompletion(processor, variables => variables.SetVar("isFirstRun", false));
		processor.StartGraph();

		processor.GraphContext.GraphVariables.TryGetObject("grantedAbility", out object? outputHandle)
			.Should().BeTrue();
		outputHandle.Should().BeNull("the new run granted nothing, and the handle belongs to the run that ended");
	}

	[Fact]
	[Trait("Graph", "GrantAbility")]
	public void Try_grant_ability_and_activate_once_node_writes_no_handle_into_a_graph_its_grant_started_over()
	{
		var owner = new TestEntity(_tagsManager, _cuesManager);
		var abilityData = new AbilityData("Proc");

		var graph = new Graph();
		graph.VariableDefinitions.DefineObjectVariable("abilityData", abilityData);
		graph.VariableDefinitions.DefineObjectVariable<IForgeEntity>("entity", owner);
		graph.VariableDefinitions.DefineObjectVariable<AbilityHandle>("grantedAbility");

		var procNode = new TryGrantAbilityAndActivateOnceNode();
		procNode.BindInput(TryGrantAbilityAndActivateOnceNode.AbilityDataInput, "abilityData");
		procNode.BindInput(TryGrantAbilityAndActivateOnceNode.EntityInput, "entity");
		procNode.BindOutput(TryGrantAbilityAndActivateOnceNode.AbilityOutput, "grantedAbility");
		NodeBindings.AddOnFirstRunOnly(graph, procNode);

		var processor = new GraphProcessor(graph);

		// What hears of the grant ends the graph, and it starts over before the node returns.
		owner.Abilities.OnAbilityGranted += _ => processor.StopGraph();
		NodeBindings.RestartOnFirstCompletion(processor, variables => variables.SetVar("isFirstRun", false));
		processor.StartGraph();

		processor.GraphContext.GraphVariables.TryGetObject("grantedAbility", out object? outputHandle)
			.Should().BeTrue();
		outputHandle.Should().BeNull("the new run granted nothing, and the handle belongs to the run that ended");
	}

	// Grants and activates an ability whose behavior parks on a long timer, so it stays active until something cancels
	// it.
	private AbilityHandle GrantAndActivateChannelingAbility(
		TestEntity owner,
		string abilityName,
		params Tag[] abilityTags)
	{
		var behaviorGraph = new Graph();
		behaviorGraph.VariableDefinitions.DefineVariable("duration", 100.0);
		TimerNode timer = NodeBindings.CreateTimerNode("duration");
		behaviorGraph.AddNode(timer);
		behaviorGraph.AddConnection(new Connection(
			behaviorGraph.EntryNode.OutputPorts[EntryNode.OutputPort],
			timer.InputPorts[StateNode<TimerNodeContext>.InputPort]));

		var abilityData = new AbilityData(
			abilityName,
			abilityTags: new TagContainer(_tagsManager, [.. abilityTags]),
			behaviorFactory: () => new GraphAbilityBehavior(behaviorGraph));

		AbilityHandle handle = owner.Abilities.GrantAbilityPermanently(
			abilityData,
			1,
			LevelComparison.None,
			sourceEntity: null);

		handle.TryActivate(out _).Should().BeTrue();
		handle.IsActive.Should().BeTrue();

		return handle;
	}

	private sealed record Shout(int Volume);

	private sealed class ShoutProvider : AbilityActivationDataProvider<Shout>
	{
		public override Shout CreateData(GraphContext graphContext, AbilityActivationDataInputs inputs)
		{
			graphContext.TryResolve("volume", out int volume);
			return new Shout(volume);
		}
	}

	private sealed class ShoutBehavior(List<Shout> captured) : IAbilityBehavior<Shout>
	{
		public void OnStarted(AbilityBehaviorContext context, Shout data)
		{
			captured.Add(data);
			context.InstanceHandle.End();
		}

		public void OnEnded(AbilityBehaviorContext context)
		{
			// No-op.
		}
	}

	private sealed class CountingBehavior(System.Action onStarted) : IAbilityBehavior
	{
		public void OnStarted(AbilityBehaviorContext context)
		{
			onStarted();
			context.InstanceHandle.End();
		}

		public void OnEnded(AbilityBehaviorContext context)
		{
			// No-op.
		}
	}
}
