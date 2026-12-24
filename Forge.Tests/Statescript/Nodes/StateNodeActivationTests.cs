// Copyright © Gamesmiths Guild.

using FluentAssertions;
using Gamesmiths.Forge.Statescript;
using Gamesmiths.Forge.Statescript.Nodes;
using Gamesmiths.Forge.Statescript.Nodes.State;
using Gamesmiths.Forge.Statescript.Ports;
using Gamesmiths.Forge.Tests.Helpers;

using static Gamesmiths.Forge.Tests.Helpers.NodeBindings;

namespace Gamesmiths.Forge.Tests.Statescript.Nodes;

public class StateNodeActivationTests
{
	[Fact]
	[Trait("Graph", "Activation")]
	public void A_connection_that_stops_the_graph_ends_the_delivery_to_the_rest()
	{
		var graph = new Graph();
		var node = new TrackingStateNode();
		var exit = new ExitNode();
		var later = new TrackingStateNode();
		graph.AddNode(node);
		graph.AddNode(exit);
		graph.AddNode(later);
		graph.AddConnection(new Connection(
			graph.EntryNode.OutputPorts[EntryNode.OutputPort],
			node.InputPorts[TrackingStateNode.InputPort]));
		graph.AddConnection(new Connection(
			node.OutputPorts[TrackingStateNode.OnActivatePort],
			exit.InputPorts[ExitNode.InputPort]));
		graph.AddConnection(new Connection(
			node.OutputPorts[TrackingStateNode.OnActivatePort],
			later.InputPorts[TrackingStateNode.InputPort]));

		var processor = new GraphProcessor(graph);
		processor.StartGraph();

		later.ActivateCount.Should().Be(0, "a node reached after the graph stopped would run in a graph that is gone");
		processor.GraphContext.IsActive.Should().BeFalse();
	}

	[Fact]
	[Trait("Graph", "Activation")]
	public void A_stop_reached_from_one_ending_port_ends_the_ones_after_it()
	{
		var graph = new Graph();
		graph.VariableDefinitions.DefineVariable("interval", 1.0);
		graph.VariableDefinitions.DefineVariable("loops", 1);

		// Its last interval ends it through OnInterval and then OnFinished.
		var loopTimer = new LoopTimerNode();
		loopTimer.BindInput(LoopTimerNode.IntervalInput, "interval");
		loopTimer.BindInput(LoopTimerNode.LoopCountInput, "loops");
		var exit = new ExitNode();
		var later = new TrackingStateNode();
		graph.AddNode(loopTimer);
		graph.AddNode(exit);
		graph.AddNode(later);
		graph.AddConnection(new Connection(
			graph.EntryNode.OutputPorts[EntryNode.OutputPort],
			loopTimer.InputPorts[LoopTimerNode.InputPort]));
		graph.AddConnection(new Connection(
			loopTimer.OutputPorts[LoopTimerNode.OnIntervalPort],
			exit.InputPorts[ExitNode.InputPort]));
		graph.AddConnection(new Connection(
			loopTimer.OutputPorts[LoopTimerNode.OnFinishedPort],
			later.InputPorts[TrackingStateNode.InputPort]));

		var processor = new GraphProcessor(graph);
		processor.StartGraph();
		processor.FixedUpdateGraph(1.0);

		later.ActivateCount.Should().Be(0, "a node reached after the graph stopped would run in a graph that is gone");
		processor.GraphContext.IsActive.Should().BeFalse();
	}

	[Fact]
	[Trait("Graph", "Activation")]
	public void A_stop_reached_from_one_port_ends_the_ports_emitted_after_it()
	{
		var graph = new Graph();
		graph.VariableDefinitions.DefineVariable("condition", false);

		// Becoming true emits OnBecameTrue and then the true subgraph.
		var monitor = new ConditionMonitorNode();
		monitor.BindInput(ConditionMonitorNode.ConditionInput, "condition");
		var exit = new ExitNode();
		var later = new TrackingStateNode();
		graph.AddNode(monitor);
		graph.AddNode(exit);
		graph.AddNode(later);
		graph.AddConnection(new Connection(
			graph.EntryNode.OutputPorts[EntryNode.OutputPort],
			monitor.InputPorts[ConditionMonitorNode.InputPort]));
		graph.AddConnection(new Connection(
			monitor.OutputPorts[ConditionMonitorNode.OnBecameTruePort],
			exit.InputPorts[ExitNode.InputPort]));
		graph.AddConnection(new Connection(
			monitor.OutputPorts[ConditionMonitorNode.TrueSubgraphPort],
			later.InputPorts[TrackingStateNode.InputPort]));

		var processor = new GraphProcessor(graph);
		processor.StartGraph();
		processor.GraphContext.GraphVariables.SetVar("condition", true);
		processor.FixedUpdateGraph(1.0);

		later.ActivateCount.Should().Be(0, "a node reached after the graph stopped would run in a graph that is gone");
		processor.GraphContext.IsActive.Should().BeFalse();
	}

	[Fact]
	[Trait("Graph", "Activation")]
	public void An_activation_that_stops_the_graph_emits_nothing_after_it()
	{
		var graph = new Graph();
		var node = new StopsGraphNode(onActivate: true);
		TrackingActionNode onActivate = ConnectOnActivateTracker(graph, node);

		var processor = new GraphProcessor(graph);
		node.Processor = processor;
		processor.StartGraph();

		onActivate.ExecutionCount.Should().Be(0, "the graph stopped before the node finished activating");
	}

	[Fact]
	[Trait("Graph", "Activation")]
	public void A_restart_that_stops_the_graph_emits_nothing_after_it()
	{
		var graph = new Graph();
		var node = new StopsGraphNode(onActivate: false);
		TrackingActionNode onActivate = ConnectOnActivateTracker(graph, node);
		ConnectRetrigger(graph, node, 1.0);

		var processor = new GraphProcessor(graph);
		node.Processor = processor;
		processor.StartGraph();
		processor.FixedUpdateGraph(1.0);

		onActivate.ExecutionCount.Should().Be(1, "the graph stopped before the restart finished");
	}

	[Fact]
	[Trait("Graph", "Activation")]
	public void An_activation_whose_graph_starts_over_emits_nothing_into_the_new_run()
	{
		var graph = new Graph();
		var node = new DefersThenStopsGraphNode();
		var onActivate = new TrackingActionNode();
		var subgraph = new TrackingActionNode();
		var onEmitted = new TrackingActionNode();
		var onEnded = new TrackingActionNode();
		graph.AddNode(node);
		graph.AddNode(onActivate);
		graph.AddNode(subgraph);
		graph.AddNode(onEmitted);
		graph.AddNode(onEnded);
		graph.AddConnection(new Connection(
			graph.EntryNode.OutputPorts[EntryNode.OutputPort],
			node.InputPorts[DefersThenStopsGraphNode.InputPort]));
		graph.AddConnection(new Connection(
			node.OutputPorts[DefersThenStopsGraphNode.OnActivatePort],
			onActivate.InputPorts[ActionNode.InputPort]));
		graph.AddConnection(new Connection(
			node.OutputPorts[DefersThenStopsGraphNode.SubgraphPort],
			subgraph.InputPorts[ActionNode.InputPort]));
		graph.AddConnection(new Connection(
			node.OutputPorts[DefersThenStopsGraphNode.OnEmittedPort],
			onEmitted.InputPorts[ActionNode.InputPort]));
		graph.AddConnection(new Connection(
			node.OutputPorts[DefersThenStopsGraphNode.OnEndedPort],
			onEnded.InputPorts[ActionNode.InputPort]));

		var processor = new GraphProcessor(graph);
		node.Processor = processor;
		RestartOnFirstCompletion(processor);
		processor.StartGraph();

		// Only the new run's activation got as far as emitting, and what the stopped one deferred went with it.
		onActivate.ExecutionCount.Should().Be(1);
		subgraph.ExecutionCount.Should().Be(1);
		node.ActivatedCount.Should().Be(1);
		onEmitted.ExecutionCount.Should().Be(0);
		onEnded.ExecutionCount.Should().Be(0);
		IsActive(processor, node).Should().BeTrue();
	}

	[Fact]
	[Trait("Graph", "Activation")]
	public void An_activation_ended_and_started_again_from_inside_it_leaves_the_new_one_to_itself()
	{
		var graph = new Graph();
		var node = new StartsAgainNode();
		var onActivate = new TrackingActionNode();
		var onEmitted = new TrackingActionNode();
		graph.AddNode(node);
		graph.AddNode(onActivate);
		graph.AddNode(onEmitted);
		graph.AddConnection(new Connection(
			graph.EntryNode.OutputPorts[EntryNode.OutputPort],
			node.InputPorts[StartsAgainNode.InputPort]));
		graph.AddConnection(new Connection(
			node.OutputPorts[StartsAgainNode.OnActivatePort],
			onActivate.InputPorts[ActionNode.InputPort]));
		graph.AddConnection(new Connection(
			node.OutputPorts[StartsAgainNode.OnEmittedPort],
			onEmitted.InputPorts[ActionNode.InputPort]));

		var processor = new GraphProcessor(graph);
		processor.StartGraph();

		// Only the activation that is still running emits, and what the ended one deferred went with it.
		onActivate.ExecutionCount.Should().Be(1);
		onEmitted.ExecutionCount.Should().Be(1);
		node.ActivatedCount.Should().Be(1);
		IsActive(processor, node).Should().BeTrue();
	}

	[Theory]
	[Trait("Graph", "Activation")]
	[InlineData(false)]
	[InlineData(true)]
	public void A_node_ended_and_started_again_from_its_update_leaves_the_new_activation_to_itself(bool fixedStep)
	{
		var graph = new Graph();
		var keepAlive = new TrackingStateNode();
		var node = new StartsAgainOnUpdateNode();
		var onUpdated = new TrackingActionNode();
		graph.AddNode(keepAlive);
		graph.AddNode(node);
		graph.AddNode(onUpdated);
		graph.AddConnection(new Connection(
			graph.EntryNode.OutputPorts[EntryNode.OutputPort],
			keepAlive.InputPorts[TrackingStateNode.InputPort]));
		graph.AddConnection(new Connection(
			graph.EntryNode.OutputPorts[EntryNode.OutputPort],
			node.InputPorts[StartsAgainOnUpdateNode.InputPort]));
		graph.AddConnection(new Connection(
			node.OutputPorts[StartsAgainOnUpdateNode.OnUpdatedPort],
			onUpdated.InputPorts[ActionNode.InputPort]));

		var processor = new GraphProcessor(graph);
		processor.StartGraph();

		if (fixedStep)
		{
			processor.FixedUpdateGraph(1.0);
		}
		else
		{
			processor.UpdateGraph(1.0);
		}

		onUpdated.ExecutionCount.Should().Be(0, "the update that would report belongs to the activation that ended");
		IsActive(processor, node).Should().BeTrue();
	}

	[Fact]
	[Trait("Graph", "Activation")]
	public void A_graph_whose_only_node_is_ended_and_started_again_from_its_update_keeps_running()
	{
		var graph = new Graph();
		var node = new StartsAgainOnUpdateNode();
		graph.AddNode(node);
		graph.AddConnection(new Connection(
			graph.EntryNode.OutputPorts[EntryNode.OutputPort],
			node.InputPorts[StartsAgainOnUpdateNode.InputPort]));

		var processor = new GraphProcessor(graph);
		int completions = 0;
		processor.OnGraphCompleted = () => completions++;
		processor.StartGraph();
		processor.UpdateGraph(1.0);

		completions.Should().Be(0, "the node was started again before the update it ended in returned");
		IsActive(processor, node).Should().BeTrue();
	}

	[Theory]
	[Trait("Graph", "Activation")]
	[InlineData("abort")]
	[InlineData("parent")]
	public void A_start_waiting_for_the_code_it_came_from_is_dropped_by_an_ending_after_it(string endedBy)
	{
		var graph = new Graph();
		var keepAlive = new TrackingStateNode();
		var parent = new TrackingStateNode();
		var node = new StartsAgainOnUpdateNode();
		graph.AddNode(keepAlive);
		graph.AddNode(parent);
		graph.AddNode(node);
		graph.AddConnection(new Connection(
			graph.EntryNode.OutputPorts[EntryNode.OutputPort],
			keepAlive.InputPorts[TrackingStateNode.InputPort]));
		graph.AddConnection(new Connection(
			graph.EntryNode.OutputPorts[EntryNode.OutputPort],
			parent.InputPorts[TrackingStateNode.InputPort]));
		graph.AddConnection(new Connection(
			parent.OutputPorts[TrackingStateNode.SubgraphPort],
			node.InputPorts[StartsAgainOnUpdateNode.InputPort]));

		// Started again from its own update, the node is then aborted, or its parent ends, before the update returns.
		Node ended = endedBy == "abort" ? node : parent;
		node.AfterStartingAgain = graphContext =>
			ended.InputPorts[TrackingStateNode.AbortPort].ReceiveMessage(graphContext);

		var processor = new GraphProcessor(graph);
		processor.StartGraph();
		processor.UpdateGraph(1.0);

		IsActive(processor, node).Should().BeFalse("what ended the node came after the start that was waiting");
	}

	[Fact]
	[Trait("Graph", "Activation")]
	public void A_graph_start_waiting_for_node_code_is_dropped_by_a_stop_after_it()
	{
		var graph = new Graph();
		GraphProcessor? processor = null;
		bool done = false;

		// Started over from a node's update and stopped, once, before the update returns.
		var node = new CallbackStateNode(() =>
		{
			if (!done)
			{
				done = true;
				processor!.StartGraph();
				processor.StopGraph();
			}
		});

		graph.AddNode(node);
		graph.AddConnection(new Connection(
			graph.EntryNode.OutputPorts[EntryNode.OutputPort],
			node.InputPorts[CallbackStateNode.InputPort]));

		processor = new GraphProcessor(graph);
		processor.StartGraph();
		processor.UpdateGraph(1.0);

		processor.GraphContext.IsActive.Should().BeFalse("the stop came after the start that was waiting");
	}

	[Fact]
	[Trait("Graph", "Activation")]
	public void A_graph_start_waiting_for_node_code_is_dropped_by_a_stop_after_the_graph_completed()
	{
		var graph = new Graph();
		GraphProcessor? processor = null;
		CallbackStateNode? node = null;
		bool done = false;

		// Started over from the update of its only node, which then ends, once, before the update returns.
		node = new CallbackStateNode(() =>
		{
			if (!done)
			{
				done = true;
				processor!.StartGraph();
				node!.InputPorts[CallbackStateNode.AbortPort].ReceiveMessage(processor.GraphContext);
			}
		});

		graph.AddNode(node);
		graph.AddConnection(new Connection(
			graph.EntryNode.OutputPorts[EntryNode.OutputPort],
			node.InputPorts[CallbackStateNode.InputPort]));

		processor = new GraphProcessor(graph);
		processor.StartGraph();

		// The graph completes as the update returns, and its completion stops it.
		processor.OnGraphCompleted = processor.StopGraph;
		processor.UpdateGraph(1.0);

		processor.GraphContext.IsActive.Should().BeFalse("the stop came after the start that was waiting");
	}

	[Fact]
	[Trait("Graph", "Activation")]
	public void A_start_asked_for_during_a_stop_follows_it_though_the_teardown_reaches_an_exit_after()
	{
		var graph = new Graph();
		graph.VariableDefinitions.DefineVariable("run", 1);
		var starter = new StartsGraphOnDeactivateNode(variables => variables.SetVar("run", 2));
		var exiting = new TrackingStateNode();
		var exit = new ExitNode();
		graph.AddNode(starter);
		graph.AddNode(exiting);
		graph.AddNode(exit);
		graph.AddConnection(new Connection(
			graph.EntryNode.OutputPorts[EntryNode.OutputPort],
			starter.InputPorts[StartsGraphOnDeactivateNode.InputPort]));
		graph.AddConnection(new Connection(
			graph.EntryNode.OutputPorts[EntryNode.OutputPort],
			exiting.InputPorts[TrackingStateNode.InputPort]));
		graph.AddConnection(new Connection(
			exiting.OutputPorts[TrackingStateNode.OnDeactivatePort],
			exit.InputPorts[ExitNode.InputPort]));

		var processor = new GraphProcessor(graph);
		starter.Processor = processor;
		processor.StartGraph();

		// The stop's teardown asks for a start, then reaches an Exit, which is part of the same stop.
		processor.StopGraph();

		processor.GraphContext.GraphVariables.TryGetVar("run", out int run).Should().BeTrue();
		run.Should().Be(2, "the start asked for during the stop followed it");
	}

	[Fact]
	[Trait("Graph", "Activation")]
	public void A_node_ended_and_started_again_by_one_port_emits_none_after_it()
	{
		var graph = new Graph();
		var keepAlive = new TrackingStateNode();
		var node = new ReportsTwiceNode();
		var startAgain = new EndsAndStartsNodeOnceNode(node);
		var onSecond = new TrackingActionNode();
		graph.AddNode(keepAlive);
		graph.AddNode(node);
		graph.AddNode(startAgain);
		graph.AddNode(onSecond);
		graph.AddConnection(new Connection(
			graph.EntryNode.OutputPorts[EntryNode.OutputPort],
			keepAlive.InputPorts[TrackingStateNode.InputPort]));
		graph.AddConnection(new Connection(
			graph.EntryNode.OutputPorts[EntryNode.OutputPort],
			node.InputPorts[ReportsTwiceNode.InputPort]));
		graph.AddConnection(new Connection(
			node.OutputPorts[ReportsTwiceNode.OnFirstPort],
			startAgain.InputPorts[ActionNode.InputPort]));
		graph.AddConnection(new Connection(
			node.OutputPorts[ReportsTwiceNode.OnSecondPort],
			onSecond.InputPorts[ActionNode.InputPort]));

		var processor = new GraphProcessor(graph);
		processor.StartGraph();

		// Reported from outside the graph's own calls, as an event handler does.
		node.Report(processor.GraphContext);

		onSecond.ExecutionCount.Should().Be(0, "the report belongs to the activation that ended");
		IsActive(processor, node).Should().BeTrue();
	}

	[Fact]
	[Trait("Graph", "Activation")]
	public void A_node_started_again_once_its_last_activation_is_over_keeps_its_context()
	{
		var graph = new Graph();
		var keepAlive = new TrackingStateNode();
		var node = new TrackingStateNode();
		graph.AddNode(keepAlive);
		graph.AddNode(node);
		graph.AddConnection(new Connection(
			graph.EntryNode.OutputPorts[EntryNode.OutputPort],
			keepAlive.InputPorts[TrackingStateNode.InputPort]));
		graph.AddConnection(new Connection(
			graph.EntryNode.OutputPorts[EntryNode.OutputPort],
			node.InputPorts[TrackingStateNode.InputPort]));

		var processor = new GraphProcessor(graph);
		processor.StartGraph();
		StateNodeContext context = processor.GraphContext.GetNodeContext<StateNodeContext>(node.NodeID);

		node.InputPorts[TrackingStateNode.AbortPort].ReceiveMessage(processor.GraphContext);
		node.InputPorts[TrackingStateNode.InputPort].ReceiveMessage(processor.GraphContext);

		processor.GraphContext.GetNodeContext<StateNodeContext>(node.NodeID).Should().BeSameAs(context);
		context.Active.Should().BeTrue();
		context.WasAborted.Should().BeFalse("the abort ended the activation before this one");
	}

	[Fact]
	[Trait("Graph", "Activation")]
	public void A_retrigger_from_its_own_abort_does_not_restart_a_node_that_is_ending()
	{
		var graph = new Graph();
		var keepAlive = new TrackingStateNode();
		var node = new RestartableTrackingNode(restartOnRetrigger: true);
		var retrigger = new StartsNodeOnceNode(node);
		graph.AddNode(keepAlive);
		graph.AddNode(node);
		graph.AddNode(retrigger);
		graph.AddConnection(new Connection(
			graph.EntryNode.OutputPorts[EntryNode.OutputPort],
			keepAlive.InputPorts[TrackingStateNode.InputPort]));
		graph.AddConnection(new Connection(
			graph.EntryNode.OutputPorts[EntryNode.OutputPort],
			node.InputPorts[TrackingStateNode.InputPort]));
		graph.AddConnection(new Connection(
			node.OutputPorts[TrackingStateNode.OnAbortPort],
			retrigger.InputPorts[ActionNode.InputPort]));

		var processor = new GraphProcessor(graph);
		processor.StartGraph();
		node.InputPorts[TrackingStateNode.AbortPort].ReceiveMessage(processor.GraphContext);

		node.RestartCount.Should().Be(0, "a restart there would only be torn down by the abort it ran inside");
		IsActive(processor, node).Should().BeFalse();
	}

	[Fact]
	[Trait("Graph", "Activation")]
	public void A_node_ended_and_started_again_from_its_abort_leaves_the_new_activation_running()
	{
		var graph = new Graph();
		var keepAlive = new TrackingStateNode();
		var node = new TrackingStateNode();
		var startAgain = new EndsAndStartsNodeOnceNode(node);
		graph.AddNode(keepAlive);
		graph.AddNode(node);
		graph.AddNode(startAgain);
		graph.AddConnection(new Connection(
			graph.EntryNode.OutputPorts[EntryNode.OutputPort],
			keepAlive.InputPorts[TrackingStateNode.InputPort]));
		graph.AddConnection(new Connection(
			graph.EntryNode.OutputPorts[EntryNode.OutputPort],
			node.InputPorts[TrackingStateNode.InputPort]));
		graph.AddConnection(new Connection(
			node.OutputPorts[TrackingStateNode.OnAbortPort],
			startAgain.InputPorts[ActionNode.InputPort]));

		var processor = new GraphProcessor(graph);
		processor.StartGraph();
		node.InputPorts[TrackingStateNode.AbortPort].ReceiveMessage(processor.GraphContext);

		node.ActivateCount.Should().Be(2);
		node.DeactivateCount.Should().Be(1, "the abort ends only the activation it reached");
		IsActive(processor, node).Should().BeTrue();
	}

	[Fact]
	[Trait("Graph", "Activation")]
	public void A_message_reaching_a_node_that_is_still_deactivating_is_ignored()
	{
		var graph = new Graph();
		graph.VariableDefinitions.DefineVariable("duration", 1.0);

		// The timer's OnDeactivate starts it again from outside the graph's connections, before its subgraph is
		// disabled.
		TimerNode timer = CreateTimerNode("duration");
		var child = new TrackingStateNode();
		var startAgain = new StartsNodeOnceNode(timer);
		graph.AddNode(timer);
		graph.AddNode(child);
		graph.AddNode(startAgain);
		graph.AddConnection(new Connection(
			graph.EntryNode.OutputPorts[EntryNode.OutputPort],
			timer.InputPorts[TimerNode.InputPort]));
		graph.AddConnection(new Connection(
			timer.OutputPorts[TimerNode.OnDeactivatePort],
			startAgain.InputPorts[ActionNode.InputPort]));
		graph.AddConnection(new Connection(
			timer.OutputPorts[TimerNode.SubgraphPort],
			child.InputPorts[TrackingStateNode.InputPort]));

		var processor = new GraphProcessor(graph);
		processor.StartGraph();
		processor.FixedUpdateGraph(1.0);

		child.DeactivateCount.Should().Be(1);
		processor.GraphContext.IsActive.Should().BeFalse("the timer ended along with its subgraph");
	}

	[Fact]
	[Trait("Graph", "Activation")]
	public void A_message_set_off_by_a_node_cleaning_up_after_itself_is_ignored()
	{
		var graph = new Graph();
		var node = new StartsItselfOnDeactivateNode();
		graph.AddNode(node);
		graph.AddConnection(new Connection(
			graph.EntryNode.OutputPorts[EntryNode.OutputPort],
			node.InputPorts[StartsItselfOnDeactivateNode.InputPort]));

		var processor = new GraphProcessor(graph);
		processor.StartGraph();
		node.InputPorts[StartsItselfOnDeactivateNode.AbortPort].ReceiveMessage(processor.GraphContext);

		node.ActivateCount.Should().Be(1);
		processor.GraphContext.IsActive.Should().BeFalse("the node had not finished deactivating");
	}

	[Fact]
	[Trait("Graph", "Activation")]
	public void An_abort_reaching_a_node_that_never_started_is_ignored()
	{
		var graph = new Graph();
		var keepAlive = new TrackingStateNode();
		var node = new TrackingStateNode();
		var onAbort = new TrackingActionNode();
		graph.AddNode(keepAlive);
		graph.AddNode(node);
		graph.AddNode(onAbort);
		graph.AddConnection(new Connection(
			graph.EntryNode.OutputPorts[EntryNode.OutputPort],
			keepAlive.InputPorts[TrackingStateNode.InputPort]));
		graph.AddConnection(new Connection(
			node.OutputPorts[TrackingStateNode.OnAbortPort],
			onAbort.InputPorts[ActionNode.InputPort]));

		var processor = new GraphProcessor(graph);
		processor.StartGraph();
		node.InputPorts[TrackingStateNode.AbortPort].ReceiveMessage(processor.GraphContext);

		onAbort.ExecutionCount.Should().Be(0, "a node that is not running has nothing to abort");
	}

	[Fact]
	[Trait("Graph", "Activation")]
	public void An_abort_reaching_a_node_ending_by_itself_is_ignored()
	{
		var graph = new Graph();
		var keepAlive = new TrackingStateNode();
		var node = new EndsOnDemandNode();
		var abort = new AbortsNodeOnceNode(node);
		var onAbort = new TrackingActionNode();
		graph.AddNode(keepAlive);
		graph.AddNode(node);
		graph.AddNode(abort);
		graph.AddNode(onAbort);
		graph.AddConnection(new Connection(
			graph.EntryNode.OutputPorts[EntryNode.OutputPort],
			keepAlive.InputPorts[TrackingStateNode.InputPort]));
		graph.AddConnection(new Connection(
			graph.EntryNode.OutputPorts[EntryNode.OutputPort],
			node.InputPorts[EndsOnDemandNode.InputPort]));
		graph.AddConnection(new Connection(
			node.OutputPorts[EndsOnDemandNode.OnDeactivatePort],
			abort.InputPorts[ActionNode.InputPort]));
		graph.AddConnection(new Connection(
			node.OutputPorts[EndsOnDemandNode.OnAbortPort],
			onAbort.InputPorts[ActionNode.InputPort]));

		var processor = new GraphProcessor(graph);
		processor.StartGraph();
		node.End(processor.GraphContext);

		node.EndedAborted.Should().BeFalse("the node ended by itself before the abort reached it");
		onAbort.ExecutionCount.Should().Be(0);
	}

	[Fact]
	[Trait("Graph", "Activation")]
	public void A_node_whose_cleanup_threw_can_start_again()
	{
		var graph = new Graph();
		var keepAlive = new TrackingStateNode();
		var node = new ThrowsOnDeactivateOnceNode();
		graph.AddNode(keepAlive);
		graph.AddNode(node);
		graph.AddConnection(new Connection(
			graph.EntryNode.OutputPorts[EntryNode.OutputPort],
			keepAlive.InputPorts[TrackingStateNode.InputPort]));
		graph.AddConnection(new Connection(
			graph.EntryNode.OutputPorts[EntryNode.OutputPort],
			node.InputPorts[ThrowsOnDeactivateOnceNode.InputPort]));

		var processor = new GraphProcessor(graph);
		processor.StartGraph();

		processor.GraphContext
			.Invoking(x => node.InputPorts[ThrowsOnDeactivateOnceNode.AbortPort].ReceiveMessage(x))
			.Should().Throw<InvalidOperationException>();
		node.InputPorts[ThrowsOnDeactivateOnceNode.InputPort].ReceiveMessage(processor.GraphContext);

		node.ActivateCount.Should().Be(2);
		IsActive(processor, node).Should().BeTrue();
	}

	[Fact]
	[Trait("Graph", "Activation")]
	public void A_node_whose_subgraph_throws_as_it_ends_still_ends()
	{
		var graph = new Graph();
		var keepAlive = new TrackingStateNode();
		var grandparent = new TrackingStateNode();
		var parent = new TrackingStateNode();
		var child = new ThrowsOnDeactivateOnceNode();
		graph.AddNode(keepAlive);
		graph.AddNode(grandparent);
		graph.AddNode(parent);
		graph.AddNode(child);
		graph.AddConnection(new Connection(
			graph.EntryNode.OutputPorts[EntryNode.OutputPort],
			keepAlive.InputPorts[TrackingStateNode.InputPort]));
		graph.AddConnection(new Connection(
			graph.EntryNode.OutputPorts[EntryNode.OutputPort],
			grandparent.InputPorts[TrackingStateNode.InputPort]));
		graph.AddConnection(new Connection(
			grandparent.OutputPorts[TrackingStateNode.SubgraphPort],
			parent.InputPorts[TrackingStateNode.InputPort]));
		graph.AddConnection(new Connection(
			parent.OutputPorts[TrackingStateNode.SubgraphPort],
			child.InputPorts[ThrowsOnDeactivateOnceNode.InputPort]));

		var processor = new GraphProcessor(graph);
		processor.StartGraph();

		processor.GraphContext
			.Invoking(x => grandparent.InputPorts[TrackingStateNode.AbortPort].ReceiveMessage(x))
			.Should().Throw<InvalidOperationException>();

		parent.DeactivateCount.Should().Be(1, "its deactivation finishes despite the failure below it");
		grandparent.DeactivateCount.Should().Be(1, "its deactivation finishes despite the failure below it");

		grandparent.InputPorts[TrackingStateNode.InputPort].ReceiveMessage(processor.GraphContext);

		grandparent.ActivateCount.Should().Be(2);
	}

	[Fact]
	[Trait("Graph", "Activation")]
	public void A_graph_started_from_inside_its_stop_starts_once_the_stop_completes()
	{
		var graph = new Graph();
		graph.VariableDefinitions.DefineVariable("run", 1);
		var node = new StartsGraphOnDeactivateNode(variables => variables.SetVar("run", 2));
		graph.AddNode(node);
		graph.AddConnection(new Connection(
			graph.EntryNode.OutputPorts[EntryNode.OutputPort],
			node.InputPorts[StartsGraphOnDeactivateNode.InputPort]));

		var processor = new GraphProcessor(graph);
		int completions = 0;
		bool activeOnCompletion = true;
		processor.OnGraphCompleted = () =>
		{
			completions++;
			activeOnCompletion = processor.GraphContext.IsActive;
		};

		node.Processor = processor;
		processor.StartGraph();
		processor.StopGraph();

		completions.Should().Be(1, "only the stopped run completed");
		activeOnCompletion.Should().BeFalse("the new run starts after the stop completes");
		node.ActivateCount.Should().Be(2);
		processor.GraphContext.GraphVariables.TryGetVar("run", out int run).Should().BeTrue();
		run.Should().Be(2);
	}

	[Fact]
	[Trait("Graph", "Activation")]
	public void A_graph_started_from_inside_its_stop_and_again_as_it_completes_starts_once()
	{
		var graph = new Graph();
		graph.VariableDefinitions.DefineVariable("run", 1);
		var node = new StartsGraphOnDeactivateNode(variables => variables.SetVar("run", 2));
		graph.AddNode(node);
		graph.AddConnection(new Connection(
			graph.EntryNode.OutputPorts[EntryNode.OutputPort],
			node.InputPorts[StartsGraphOnDeactivateNode.InputPort]));

		var processor = new GraphProcessor(graph);
		int completions = 0;
		processor.OnGraphCompleted = () =>
		{
			if (++completions == 1)
			{
				processor.StartGraph(variables => variables.SetVar("run", 3));
			}
		};

		node.Processor = processor;
		processor.StartGraph();
		processor.StopGraph();

		completions.Should().Be(1);
		node.ActivateCount.Should().Be(2);
		processor.GraphContext.IsActive.Should().BeTrue();
		processor.GraphContext.GraphVariables.TryGetVar("run", out int run).Should().BeTrue();
		run.Should().Be(3, "the start made as the stop completed is the one the graph runs");
	}

	[Fact]
	[Trait("Graph", "Activation")]
	public void A_graph_whose_stop_threw_can_start_again()
	{
		var graph = new Graph();
		var node = new ThrowsOnDeactivateOnceNode();
		graph.AddNode(node);
		graph.AddConnection(new Connection(
			graph.EntryNode.OutputPorts[EntryNode.OutputPort],
			node.InputPorts[ThrowsOnDeactivateOnceNode.InputPort]));

		var processor = new GraphProcessor(graph);
		processor.StartGraph();

		processor.Invoking(x => x.StopGraph()).Should().Throw<InvalidOperationException>();
		processor.StartGraph();

		node.ActivateCount.Should().Be(2);
		processor.GraphContext.IsActive.Should().BeTrue();
	}

	[Fact]
	[Trait("Graph", "Activation")]
	public void A_stop_whose_teardown_throws_still_ends_every_node_and_the_run()
	{
		var graph = new Graph();
		var parent = new TrackingStateNode();
		var child = new ThrowsOnDeactivateOnceNode();
		var sibling = new TrackingStateNode();
		var unreached = new ThrowsOnDeactivateOnceNode();
		graph.AddNode(parent);
		graph.AddNode(child);
		graph.AddNode(sibling);
		graph.AddNode(unreached);
		graph.AddConnection(new Connection(
			graph.EntryNode.OutputPorts[EntryNode.OutputPort],
			parent.InputPorts[TrackingStateNode.InputPort]));
		graph.AddConnection(new Connection(
			parent.OutputPorts[TrackingStateNode.SubgraphPort],
			child.InputPorts[ThrowsOnDeactivateOnceNode.InputPort]));
		graph.AddConnection(new Connection(
			graph.EntryNode.OutputPorts[EntryNode.OutputPort],
			sibling.InputPorts[TrackingStateNode.InputPort]));

		var processor = new GraphProcessor(graph);
		int completions = 0;
		processor.OnGraphCompleted = () => completions++;
		processor.StartGraph();
		unreached.InputPorts[ThrowsOnDeactivateOnceNode.InputPort].ReceiveMessage(processor.GraphContext);

		// The child throws as the stop disables the parent's subgraph, before the stop reaches the sibling, and the
		// node nothing leads to throws as it is ended after the walk.
		processor.Invoking(x => x.StopGraph()).Should().Throw<InvalidOperationException>();

		parent.DeactivateCount.Should().Be(1, "the parent finishes the deactivation its child interrupted");
		sibling.DeactivateCount.Should().Be(1, "the stop goes on past the node that threw");
		completions.Should().Be(1, "the stop completes before the failure is reported");

		processor.StartGraph();

		sibling.ActivateCount.Should().Be(2, "the next run starts afresh rather than retriggering the last one");
	}

	[Fact]
	[Trait("Graph", "Activation")]
	public void A_start_asked_for_during_a_stop_that_throws_still_follows_it()
	{
		var graph = new Graph();
		graph.VariableDefinitions.DefineVariable("run", 1);
		var thrower = new ThrowsOnDeactivateOnceNode();
		var starter = new StartsGraphOnDeactivateNode(variables => variables.SetVar("run", 2));
		graph.AddNode(thrower);
		graph.AddNode(starter);
		graph.AddConnection(new Connection(
			graph.EntryNode.OutputPorts[EntryNode.OutputPort],
			thrower.InputPorts[ThrowsOnDeactivateOnceNode.InputPort]));
		graph.AddConnection(new Connection(
			graph.EntryNode.OutputPorts[EntryNode.OutputPort],
			starter.InputPorts[StartsGraphOnDeactivateNode.InputPort]));

		var processor = new GraphProcessor(graph);
		starter.Processor = processor;
		processor.StartGraph();

		processor.Invoking(x => x.StopGraph()).Should().Throw<InvalidOperationException>();

		thrower.ActivateCount.Should().Be(2);
		processor.GraphContext.IsActive.Should().BeTrue();
		processor.GraphContext.GraphVariables.TryGetVar("run", out int run).Should().BeTrue();
		run.Should().Be(2);
	}

	[Theory]
	[Trait("Graph", "Activation")]
	[InlineData("itself")]
	[InlineData("abort")]
	[InlineData("message")]
	public void A_graph_whose_last_node_throws_as_it_ends_still_completes(string endedBy)
	{
		var graph = new Graph();
		var node = new ThrowsOnDeactivateOnceNode(endsOnUpdate: endedBy == "itself");
		var relay = new TrackingActionNode();
		graph.AddNode(node);
		graph.AddNode(relay);
		graph.AddConnection(new Connection(
			graph.EntryNode.OutputPorts[EntryNode.OutputPort],
			node.InputPorts[ThrowsOnDeactivateOnceNode.InputPort]));
		graph.AddConnection(new Connection(
			relay.OutputPorts[ActionNode.OutputPort],
			node.InputPorts[ThrowsOnDeactivateOnceNode.AbortPort]));

		var processor = new GraphProcessor(graph);
		int completions = 0;
		processor.StartGraph();

		// The completion handler fails as well, after the node's cleanup did.
		processor.OnGraphCompleted = () =>
		{
			completions++;
			throw new NotSupportedException("The completion handler failed.");
		};

		processor.Invoking(x => EndLastNode(x, node, relay, endedBy))
			.Should().Throw<InvalidOperationException>("the node's cleanup failed first");

		completions.Should().Be(1, "the node that threw has still ended, and nothing else is running");
	}

	[Theory]
	[Trait("Graph", "Activation")]
	[InlineData("completion")]
	[InlineData("restart")]
	public void A_stop_reports_its_first_failure_and_still_starts_what_was_asked_for(string laterFailure)
	{
		var graph = new Graph();
		graph.VariableDefinitions.DefineVariable("run", 1);
		var thrower = new ThrowsOnDeactivateOnceNode();
		var starter = new StartsGraphOnDeactivateNode(variables => variables.SetVar("run", 2));
		var restartThrower = new ThrowsOnExecutionNode(throwOnExecution: laterFailure == "restart" ? 2 : 0);
		graph.AddNode(thrower);
		graph.AddNode(starter);
		graph.AddNode(restartThrower);
		graph.AddConnection(new Connection(
			graph.EntryNode.OutputPorts[EntryNode.OutputPort],
			thrower.InputPorts[ThrowsOnDeactivateOnceNode.InputPort]));
		graph.AddConnection(new Connection(
			graph.EntryNode.OutputPorts[EntryNode.OutputPort],
			starter.InputPorts[StartsGraphOnDeactivateNode.InputPort]));
		graph.AddConnection(new Connection(
			graph.EntryNode.OutputPorts[EntryNode.OutputPort],
			restartThrower.InputPorts[ActionNode.InputPort]));

		var processor = new GraphProcessor(graph);
		bool completionThrew = laterFailure != "completion";
		processor.OnGraphCompleted = () =>
		{
			if (!completionThrew)
			{
				completionThrew = true;
				throw new NotSupportedException("The completion handler failed.");
			}
		};

		starter.Processor = processor;
		processor.StartGraph();

		// The teardown fails first, and the completion handler or the run started after it fails later.
		processor.Invoking(x => x.StopGraph()).Should().Throw<InvalidOperationException>();

		processor.GraphContext.GraphVariables.TryGetVar("run", out int run).Should().BeTrue();
		run.Should().Be(2, "the start asked for during the stop followed it");
	}

	[Theory]
	[Trait("Graph", "Activation")]
	[InlineData("activate")]
	[InlineData("update")]
	[InlineData("fixed")]
	[InlineData("emit")]
	[InlineData("abort")]
	public void A_node_whose_code_threw_still_reuses_its_context(string throwsFrom)
	{
		var graph = new Graph();
		var keepAlive = new TrackingStateNode();
		var node = new ThrowsOnceFromNode(throwsFrom);
		var thrower = new ThrowsOnExecutionNode();
		graph.AddNode(keepAlive);
		graph.AddNode(node);
		graph.AddNode(thrower);
		graph.AddConnection(new Connection(
			graph.EntryNode.OutputPorts[EntryNode.OutputPort],
			keepAlive.InputPorts[TrackingStateNode.InputPort]));
		graph.AddConnection(new Connection(
			node.OutputPorts[throwsFrom == "abort" ? ThrowsOnceFromNode.OnAbortPort : ThrowsOnceFromNode.OnReportPort],
			thrower.InputPorts[ActionNode.InputPort]));

		var processor = new GraphProcessor(graph);
		processor.StartGraph();

		if (throwsFrom != "activate")
		{
			node.InputPorts[ThrowsOnceFromNode.InputPort].ReceiveMessage(processor.GraphContext);
		}

		processor.Invoking(x => ThrowOnceFrom(x, node, throwsFrom)).Should().Throw<NotSupportedException>();
		StateNodeContext context = processor.GraphContext.GetNodeContext<StateNodeContext>(node.NodeID);

		// Any throw but the abort's left the node running, so it is ended before it is started again.
		node.InputPorts[ThrowsOnceFromNode.AbortPort].ReceiveMessage(processor.GraphContext);
		node.InputPorts[ThrowsOnceFromNode.InputPort].ReceiveMessage(processor.GraphContext);

		processor.GraphContext.GetNodeContext<StateNodeContext>(node.NodeID).Should().BeSameAs(
			context,
			"the code that threw is no longer running for the activation that ended");
	}

	[Fact]
	[Trait("Graph", "Activation")]
	public void A_node_whose_activation_threw_drops_what_it_deferred_and_works_as_usual()
	{
		var graph = new Graph();
		var keepAlive = new TrackingStateNode();
		var node = new FailsToActivateOnceNode();
		var onReport = new TrackingActionNode();
		graph.AddNode(keepAlive);
		graph.AddNode(node);
		graph.AddNode(onReport);
		graph.AddConnection(new Connection(
			graph.EntryNode.OutputPorts[EntryNode.OutputPort],
			keepAlive.InputPorts[TrackingStateNode.InputPort]));
		graph.AddConnection(new Connection(
			node.OutputPorts[FailsToActivateOnceNode.OnReportPort],
			onReport.InputPorts[ActionNode.InputPort]));

		var processor = new GraphProcessor(graph);
		processor.StartGraph();

		// The first activation defers a report and its own ending, then throws.
		processor.GraphContext
			.Invoking(x => node.InputPorts[FailsToActivateOnceNode.InputPort].ReceiveMessage(x))
			.Should().Throw<NotSupportedException>();

		node.Report(processor.GraphContext);
		onReport.ExecutionCount.Should().Be(1, "the node emits as usual once the failed activation is over");

		node.End(processor.GraphContext);
		IsActive(processor, node).Should().BeFalse("the node ends itself as usual");

		node.InputPorts[FailsToActivateOnceNode.InputPort].ReceiveMessage(processor.GraphContext);

		onReport.ExecutionCount.Should().Be(1, "what the failed activation deferred went with it");
		IsActive(processor, node).Should().BeTrue("the ending the failed activation asked for went with it");
	}

	[Fact]
	[Trait("Graph", "Activation")]
	public void An_abort_whose_handler_threw_still_ends_the_node()
	{
		var graph = new Graph();
		var keepAlive = new TrackingStateNode();
		var node = new TrackingStateNode();
		var thrower = new ThrowsOnExecutionNode();
		graph.AddNode(keepAlive);
		graph.AddNode(node);
		graph.AddNode(thrower);
		graph.AddConnection(new Connection(
			graph.EntryNode.OutputPorts[EntryNode.OutputPort],
			keepAlive.InputPorts[TrackingStateNode.InputPort]));
		graph.AddConnection(new Connection(
			graph.EntryNode.OutputPorts[EntryNode.OutputPort],
			node.InputPorts[TrackingStateNode.InputPort]));
		graph.AddConnection(new Connection(
			node.OutputPorts[TrackingStateNode.OnAbortPort],
			thrower.InputPorts[ActionNode.InputPort]));

		var processor = new GraphProcessor(graph);
		processor.StartGraph();

		processor.GraphContext
			.Invoking(x => node.InputPorts[TrackingStateNode.AbortPort].ReceiveMessage(x))
			.Should().Throw<NotSupportedException>();

		StateNodeContext context = processor.GraphContext.GetNodeContext<StateNodeContext>(node.NodeID);
		context.Active.Should().BeFalse("the abort ends the node even though its handler threw");
		context.WasAborted.Should().BeTrue();
	}

	[Fact]
	[Trait("Graph", "Activation")]
	public void A_node_that_ends_itself_past_a_throw_still_reports_how_it_ended()
	{
		var graph = new Graph();
		graph.VariableDefinitions.DefineVariable("duration", 1.0);
		var keepAlive = new TrackingStateNode();
		TimerNode timer = CreateTimerNode("duration");
		var thrower = new ThrowsOnExecutionNode();
		var onTimerEnd = new TrackingActionNode();
		graph.AddNode(keepAlive);
		graph.AddNode(timer);
		graph.AddNode(thrower);
		graph.AddNode(onTimerEnd);
		graph.AddConnection(new Connection(
			graph.EntryNode.OutputPorts[EntryNode.OutputPort],
			keepAlive.InputPorts[TrackingStateNode.InputPort]));
		graph.AddConnection(new Connection(
			graph.EntryNode.OutputPorts[EntryNode.OutputPort],
			timer.InputPorts[TimerNode.InputPort]));
		graph.AddConnection(new Connection(
			timer.OutputPorts[TimerNode.OnDeactivatePort],
			thrower.InputPorts[ActionNode.InputPort]));
		graph.AddConnection(new Connection(
			timer.OutputPorts[TimerNode.OnTimerEndPort],
			onTimerEnd.InputPorts[ActionNode.InputPort]));

		var processor = new GraphProcessor(graph);
		processor.StartGraph();

		// The timer runs out, and what its OnDeactivate reaches fails as it ends.
		processor.Invoking(x => x.FixedUpdateGraph(1.0)).Should().Throw<NotSupportedException>();

		IsActive(processor, timer).Should().BeFalse();
		onTimerEnd.ExecutionCount.Should().Be(1, "the timer has still run out, and what waits on that goes on");
	}

	[Theory]
	[Trait("Graph", "Activation")]
	[InlineData("sibling")]
	[InlineData("handler")]
	public void A_node_ended_past_a_throw_leaves_nothing_running_under_it(string throwsFrom)
	{
		var graph = new Graph();
		var keepAlive = new TrackingStateNode();
		var parent = new TrackingStateNode();
		var child = new TrackingStateNode();
		graph.AddNode(keepAlive);
		graph.AddNode(parent);
		graph.AddConnection(new Connection(
			graph.EntryNode.OutputPorts[EntryNode.OutputPort],
			keepAlive.InputPorts[TrackingStateNode.InputPort]));
		graph.AddConnection(new Connection(
			graph.EntryNode.OutputPorts[EntryNode.OutputPort],
			parent.InputPorts[TrackingStateNode.InputPort]));

		// Either a child before the other one fails as it cleans up, or what the parent's own OnDeactivate reaches
		// does.
		if (throwsFrom == "sibling")
		{
			var sibling = new ThrowsOnDeactivateOnceNode();
			graph.AddNode(sibling);
			graph.AddConnection(new Connection(
				parent.OutputPorts[TrackingStateNode.SubgraphPort],
				sibling.InputPorts[ThrowsOnDeactivateOnceNode.InputPort]));
		}
		else
		{
			var thrower = new ThrowsOnExecutionNode();
			graph.AddNode(thrower);
			graph.AddConnection(new Connection(
				parent.OutputPorts[TrackingStateNode.OnDeactivatePort],
				thrower.InputPorts[ActionNode.InputPort]));
		}

		graph.AddNode(child);
		graph.AddConnection(new Connection(
			parent.OutputPorts[TrackingStateNode.SubgraphPort],
			child.InputPorts[TrackingStateNode.InputPort]));

		var processor = new GraphProcessor(graph);
		processor.StartGraph();

		processor.GraphContext
			.Invoking(x => parent.InputPorts[TrackingStateNode.AbortPort].ReceiveMessage(x))
			.Should().Throw<Exception>();

		IsActive(processor, parent).Should().BeFalse();
		IsActive(processor, child).Should().BeFalse("nothing is left running under a node that has ended");
	}

	[Theory]
	[Trait("Graph", "Activation")]
	[InlineData("parent")]
	[InlineData("abort")]
	public void A_deactivation_whose_handler_and_cleanup_both_throw_reports_the_handler_failure(string endedBy)
	{
		var graph = new Graph();
		var keepAlive = new TrackingStateNode();
		var parent = new TrackingStateNode();
		var node = new ThrowsOnDeactivateOnceNode();
		var thrower = new ThrowsOnExecutionNode();
		graph.AddNode(keepAlive);
		graph.AddNode(parent);
		graph.AddNode(node);
		graph.AddNode(thrower);
		graph.AddConnection(new Connection(
			graph.EntryNode.OutputPorts[EntryNode.OutputPort],
			keepAlive.InputPorts[TrackingStateNode.InputPort]));
		graph.AddConnection(new Connection(
			graph.EntryNode.OutputPorts[EntryNode.OutputPort],
			parent.InputPorts[TrackingStateNode.InputPort]));
		graph.AddConnection(new Connection(
			parent.OutputPorts[TrackingStateNode.SubgraphPort],
			node.InputPorts[ThrowsOnDeactivateOnceNode.InputPort]));
		graph.AddConnection(new Connection(
			node.OutputPorts[ThrowsOnDeactivateOnceNode.OnDeactivatePort],
			thrower.InputPorts[ActionNode.InputPort]));

		var processor = new GraphProcessor(graph);
		processor.StartGraph();

		// The node ends with its parent or on its own; what its OnDeactivate reaches fails, and then its cleanup does.
		Node ended = endedBy == "parent" ? parent : node;
		processor.GraphContext
			.Invoking(x => ended.InputPorts[TrackingStateNode.AbortPort].ReceiveMessage(x))
			.Should().Throw<NotSupportedException>("the handler failed first");

		IsActive(processor, node).Should().BeFalse();
	}

	[Theory]
	[Trait("Graph", "Activation")]
	[InlineData(false)]
	[InlineData(true)]
	public void A_graph_started_over_from_an_action_waits_for_the_action_to_return(bool condition)
	{
		var graph = new Graph();
		graph.VariableDefinitions.DefineVariable("value", 1);
		var action = new StopsThenWritesOnceNode();
		var test = new StopsThenWritesOnceConditionNode();
		Node node = condition ? test : action;
		graph.AddNode(node);
		graph.AddConnection(new Connection(
			graph.EntryNode.OutputPorts[EntryNode.OutputPort],
			node.InputPorts[0]));

		var processor = new GraphProcessor(graph);
		action.Processor = processor;
		test.Action.Processor = processor;

		// The action ends the graph, which is started over from its completion, and then writes a variable.
		RestartOnFirstCompletion(processor);
		processor.StartGraph();

		processor.GraphContext.GraphVariables.TryGetVar("value", out int value).Should().BeTrue();
		value.Should().Be(1, "what the action wrote after ending the graph belongs to the run it ended");
	}

	[Fact]
	[Trait("Graph", "Activation")]
	public void A_graph_start_waiting_for_node_code_follows_a_completion_that_threw()
	{
		var graph = new Graph();
		GraphProcessor? processor = null;
		CallbackStateNode? node = null;
		bool done = false;

		// Started over from the update of its only node, which then ends, once, before the update returns.
		node = new CallbackStateNode(() =>
		{
			if (!done)
			{
				done = true;
				processor!.StartGraph();
				node!.InputPorts[CallbackStateNode.AbortPort].ReceiveMessage(processor.GraphContext);
			}
		});

		graph.AddNode(node);
		graph.AddConnection(new Connection(
			graph.EntryNode.OutputPorts[EntryNode.OutputPort],
			node.InputPorts[CallbackStateNode.InputPort]));

		processor = new GraphProcessor(graph);
		processor.StartGraph();

		// The graph completes as the update returns, and its completion handler fails.
		processor.OnGraphCompleted = () => throw new NotSupportedException("The completion handler failed.");
		processor.Invoking(x => x.UpdateGraph(1.0)).Should().Throw<NotSupportedException>();

		processor.GraphContext.IsActive.Should().BeTrue("the start that was waiting still followed");
	}

	[Fact]
	[Trait("Graph", "Activation")]
	public void A_deactivation_whose_graph_starts_over_leaves_the_new_run_running()
	{
		var graph = new Graph();
		graph.VariableDefinitions.DefineVariable("duration", 1.0);

		// The timer's ending reaches an Exit before its subgraph is disabled.
		TimerNode timer = CreateTimerNode("duration");
		var child = new TrackingStateNode();
		var exit = new ExitNode();
		graph.AddNode(timer);
		graph.AddNode(child);
		graph.AddNode(exit);
		graph.AddConnection(new Connection(
			graph.EntryNode.OutputPorts[EntryNode.OutputPort],
			timer.InputPorts[TimerNode.InputPort]));
		graph.AddConnection(new Connection(
			timer.OutputPorts[TimerNode.OnDeactivatePort],
			exit.InputPorts[ExitNode.InputPort]));
		graph.AddConnection(new Connection(
			timer.OutputPorts[TimerNode.SubgraphPort],
			child.InputPorts[TrackingStateNode.InputPort]));

		var processor = new GraphProcessor(graph);
		RestartOnFirstCompletion(processor);
		processor.StartGraph();
		processor.FixedUpdateGraph(1.0);

		child.ActivateCount.Should().Be(2);
		child.DeactivateCount.Should().Be(1, "the stop ended the first run's child, and nothing ends the new one's");
	}

	[Fact]
	[Trait("Graph", "Activation")]
	public void An_abort_whose_graph_starts_over_leaves_the_new_run_running()
	{
		var graph = new Graph();
		graph.VariableDefinitions.DefineVariable("abortDelay", 1.0);

		// The node's OnAbort reaches an Exit before the node itself is deactivated.
		var node = new TrackingStateNode();
		TimerNode abortTimer = CreateTimerNode("abortDelay");
		var exit = new ExitNode();
		graph.AddNode(node);
		graph.AddNode(abortTimer);
		graph.AddNode(exit);
		graph.AddConnection(new Connection(
			graph.EntryNode.OutputPorts[EntryNode.OutputPort],
			node.InputPorts[TrackingStateNode.InputPort]));
		graph.AddConnection(new Connection(
			graph.EntryNode.OutputPorts[EntryNode.OutputPort],
			abortTimer.InputPorts[TimerNode.InputPort]));
		graph.AddConnection(new Connection(
			abortTimer.OutputPorts[TimerNode.OnTimerEndPort],
			node.InputPorts[TrackingStateNode.AbortPort]));
		graph.AddConnection(new Connection(
			node.OutputPorts[TrackingStateNode.OnAbortPort],
			exit.InputPorts[ExitNode.InputPort]));

		var processor = new GraphProcessor(graph);
		RestartOnFirstCompletion(processor);
		processor.StartGraph();
		processor.FixedUpdateGraph(1.0);

		node.ActivateCount.Should().Be(2);
		node.DeactivateCount.Should().Be(1, "the stop ended the first run's node, and nothing ends the new one's");
	}

	[Fact]
	[Trait("Graph", "Activation")]
	public void A_subgraph_whose_disabling_starts_the_graph_over_leaves_the_new_run_running()
	{
		var graph = new Graph();
		graph.VariableDefinitions.DefineVariable("duration", 1.0);

		// Disabling the timer's subgraph reaches a node that exits as it is disabled, and each of the two before it
		// has a sibling still to disable.
		TimerNode timer = CreateTimerNode("duration");
		var parent = new TrackingStateNode();
		var parentSibling = new TrackingStateNode();
		var exiting = new TrackingStateNode();
		var exitingSibling = new TrackingStateNode();
		var exit = new ExitNode();
		graph.AddNode(timer);
		graph.AddNode(parent);
		graph.AddNode(parentSibling);
		graph.AddNode(exiting);
		graph.AddNode(exitingSibling);
		graph.AddNode(exit);
		graph.AddConnection(new Connection(
			graph.EntryNode.OutputPorts[EntryNode.OutputPort],
			timer.InputPorts[TimerNode.InputPort]));
		graph.AddConnection(new Connection(
			timer.OutputPorts[TimerNode.SubgraphPort],
			parent.InputPorts[TrackingStateNode.InputPort]));
		graph.AddConnection(new Connection(
			timer.OutputPorts[TimerNode.SubgraphPort],
			parentSibling.InputPorts[TrackingStateNode.InputPort]));
		graph.AddConnection(new Connection(
			parent.OutputPorts[TrackingStateNode.SubgraphPort],
			exiting.InputPorts[TrackingStateNode.InputPort]));
		graph.AddConnection(new Connection(
			parent.OutputPorts[TrackingStateNode.SubgraphPort],
			exitingSibling.InputPorts[TrackingStateNode.InputPort]));
		graph.AddConnection(new Connection(
			exiting.OutputPorts[TrackingStateNode.OnDeactivatePort],
			exit.InputPorts[ExitNode.InputPort]));

		var processor = new GraphProcessor(graph);
		RestartOnFirstCompletion(processor);
		processor.StartGraph();
		processor.FixedUpdateGraph(1.0);

		IsActive(processor, parentSibling).Should().BeTrue("the first run's disabling ends none of the next run's");
		IsActive(processor, exitingSibling).Should().BeTrue("the first run's disabling ends none of the next run's");
	}

	[Fact]
	[Trait("Graph", "Activation")]
	public void A_node_whose_disabling_starts_the_graph_over_leaves_its_new_subgraph_running()
	{
		var graph = new Graph();
		graph.VariableDefinitions.DefineVariable("duration", 1.0);

		// The timer's subgraph node exits as it is disabled, before its own subgraph is.
		TimerNode timer = CreateTimerNode("duration");
		var node = new TrackingStateNode();
		var child = new TrackingStateNode();
		var exit = new ExitNode();
		graph.AddNode(timer);
		graph.AddNode(node);
		graph.AddNode(child);
		graph.AddNode(exit);
		graph.AddConnection(new Connection(
			graph.EntryNode.OutputPorts[EntryNode.OutputPort],
			timer.InputPorts[TimerNode.InputPort]));
		graph.AddConnection(new Connection(
			timer.OutputPorts[TimerNode.SubgraphPort],
			node.InputPorts[TrackingStateNode.InputPort]));
		graph.AddConnection(new Connection(
			node.OutputPorts[TrackingStateNode.OnDeactivatePort],
			exit.InputPorts[ExitNode.InputPort]));
		graph.AddConnection(new Connection(
			node.OutputPorts[TrackingStateNode.SubgraphPort],
			child.InputPorts[TrackingStateNode.InputPort]));

		var processor = new GraphProcessor(graph);
		RestartOnFirstCompletion(processor);
		processor.StartGraph();
		processor.FixedUpdateGraph(1.0);

		IsActive(processor, child).Should().BeTrue("the first run's disabling ends none of the next run's");
	}

	[Fact]
	[Trait("Graph", "Activation")]
	public void A_node_started_by_one_being_disabled_emits_nothing_once_it_stops_the_graph()
	{
		var graph = new Graph();
		graph.VariableDefinitions.DefineVariable("duration", 1.0);

		// The timer's subgraph node starts the stopping one as it is disabled.
		TimerNode timer = CreateTimerNode("duration");
		var disabled = new TrackingStateNode();
		var node = new StopsGraphNode(onActivate: true);
		var onActivate = new TrackingActionNode();
		graph.AddNode(timer);
		graph.AddNode(disabled);
		graph.AddNode(node);
		graph.AddNode(onActivate);
		graph.AddConnection(new Connection(
			graph.EntryNode.OutputPorts[EntryNode.OutputPort],
			timer.InputPorts[TimerNode.InputPort]));
		graph.AddConnection(new Connection(
			timer.OutputPorts[TimerNode.SubgraphPort],
			disabled.InputPorts[TrackingStateNode.InputPort]));
		graph.AddConnection(new Connection(
			disabled.OutputPorts[TrackingStateNode.OnDeactivatePort],
			node.InputPorts[StopsGraphNode.InputPort]));
		graph.AddConnection(new Connection(
			node.OutputPorts[StopsGraphNode.OnActivatePort],
			onActivate.InputPorts[ActionNode.InputPort]));

		var processor = new GraphProcessor(graph);
		node.Processor = processor;
		processor.StartGraph();
		processor.FixedUpdateGraph(1.0);

		onActivate.ExecutionCount.Should().Be(0, "the graph stopped before the node finished activating");
	}

	[Fact]
	[Trait("Graph", "Activation")]
	public void A_node_started_from_outside_the_graph_emits_nothing_once_it_stops_the_graph()
	{
		var graph = new Graph();
		var keepAlive = new TrackingStateNode();
		var node = new StopsGraphNode(onActivate: true);
		var onActivate = new TrackingActionNode();
		graph.AddNode(keepAlive);
		graph.AddNode(node);
		graph.AddNode(onActivate);
		graph.AddConnection(new Connection(
			graph.EntryNode.OutputPorts[EntryNode.OutputPort],
			keepAlive.InputPorts[TrackingStateNode.InputPort]));
		graph.AddConnection(new Connection(
			node.OutputPorts[StopsGraphNode.OnActivatePort],
			onActivate.InputPorts[ActionNode.InputPort]));

		var processor = new GraphProcessor(graph);
		node.Processor = processor;
		processor.StartGraph();

		// Nothing in the graph leads to the node, so the stop never reaches it, and the run ending is all it has left
		// to go by.
		node.InputPorts[StopsGraphNode.InputPort].ReceiveMessage(processor.GraphContext);

		onActivate.ExecutionCount.Should().Be(0, "the graph stopped before the node finished activating");
	}

	[Fact]
	[Trait("Graph", "Activation")]
	public void A_node_started_from_outside_the_graph_ends_when_the_graph_stops()
	{
		var graph = new Graph();
		var keepAlive = new TrackingStateNode();
		var node = new TrackingStateNode();
		graph.AddNode(keepAlive);
		graph.AddNode(node);
		graph.AddConnection(new Connection(
			graph.EntryNode.OutputPorts[EntryNode.OutputPort],
			keepAlive.InputPorts[TrackingStateNode.InputPort]));

		var processor = new GraphProcessor(graph);
		processor.StartGraph();

		// Nothing in the graph leads to the node, so the stop has no way to reach it.
		node.InputPorts[TrackingStateNode.InputPort].ReceiveMessage(processor.GraphContext);
		processor.StopGraph();

		node.DeactivateCount.Should().Be(1);
	}

	[Fact]
	[Trait("Graph", "Activation")]
	public void A_message_reaching_a_node_while_the_graph_stops_starts_nothing()
	{
		var graph = new Graph();
		var keepAlive = new TrackingStateNode();
		var ending = new TrackingStateNode();
		var started = new TrackingStateNode();
		var start = new StartsNodeOnceNode(started);
		graph.AddNode(keepAlive);
		graph.AddNode(ending);
		graph.AddNode(started);
		graph.AddNode(start);
		graph.AddConnection(new Connection(
			graph.EntryNode.OutputPorts[EntryNode.OutputPort],
			keepAlive.InputPorts[TrackingStateNode.InputPort]));
		graph.AddConnection(new Connection(
			ending.OutputPorts[TrackingStateNode.OnDeactivatePort],
			start.InputPorts[ActionNode.InputPort]));

		var processor = new GraphProcessor(graph);
		processor.StartGraph();

		// Nothing in the graph leads to either node, so the stop ends the first by itself, which starts the second as
		// it ends.
		ending.InputPorts[TrackingStateNode.InputPort].ReceiveMessage(processor.GraphContext);
		processor.StopGraph();

		ending.DeactivateCount.Should().Be(1);
		started.ActivateCount.Should().Be(0, "nothing starts in a graph that is stopping");
	}

	[Fact]
	[Trait("Graph", "Activation")]
	public void An_abort_reached_from_OnActivate_leaves_the_subgraph_unstarted()
	{
		var graph = new Graph();
		var parent = new TrackingStateNode();
		var child = new TrackingStateNode();
		graph.AddNode(parent);
		graph.AddNode(child);
		graph.AddConnection(new Connection(
			graph.EntryNode.OutputPorts[EntryNode.OutputPort],
			parent.InputPorts[TrackingStateNode.InputPort]));
		graph.AddConnection(new Connection(
			parent.OutputPorts[TrackingStateNode.OnActivatePort],
			parent.InputPorts[TrackingStateNode.AbortPort]));
		graph.AddConnection(new Connection(
			parent.OutputPorts[TrackingStateNode.SubgraphPort],
			child.InputPorts[TrackingStateNode.InputPort]));

		var processor = new GraphProcessor(graph);
		processor.StartGraph();

		parent.DeactivateCount.Should().Be(1);
		child.ActivateCount.Should().Be(0, "a subgraph started under an aborted node would have nothing to end it");
		processor.GraphContext.IsActive.Should().BeFalse();
	}

	[Fact]
	[Trait("Graph", "Activation")]
	public void An_abort_reached_from_OnActivate_replaces_the_ending_the_activation_deferred()
	{
		var graph = new Graph();
		var node = new EndsOnActivateNode();
		var keepAlive = new TrackingStateNode();
		TrackingActionNode onEnded = ConnectAbortedEndingNode(graph, node);
		graph.AddNode(keepAlive);
		graph.AddConnection(new Connection(
			graph.EntryNode.OutputPorts[EntryNode.OutputPort],
			keepAlive.InputPorts[TrackingStateNode.InputPort]));

		var processor = new GraphProcessor(graph);
		processor.StartGraph();

		onEnded.ExecutionCount.Should().Be(0, "the node was aborted, so it did not end on its own");
	}

	[Fact]
	[Trait("Graph", "Activation")]
	public void An_abort_that_completes_the_graph_during_activation_drops_the_deferred_ending()
	{
		var graph = new Graph();
		var node = new EndsOnActivateNode();
		TrackingActionNode onEnded = ConnectAbortedEndingNode(graph, node);

		var processor = new GraphProcessor(graph);

		processor.Invoking(x => x.StartGraph()).Should().NotThrow(
			"the abort discarded the node's context along with the rest of the graph");
		onEnded.ExecutionCount.Should().Be(0);
	}

	private static bool IsActive(GraphProcessor processor, Node node)
	{
		return processor.GraphContext.GetNodeContext<StateNodeContext>(node.NodeID).Active;
	}

	private static void ThrowOnceFrom(GraphProcessor processor, ThrowsOnceFromNode node, string throwsFrom)
	{
		switch (throwsFrom)
		{
			case "activate":
				node.InputPorts[ThrowsOnceFromNode.InputPort].ReceiveMessage(processor.GraphContext);
				break;

			case "update":
				processor.UpdateGraph(1.0);
				break;

			case "fixed":
				processor.FixedUpdateGraph(1.0);
				break;

			case "emit":
				node.Report(processor.GraphContext);
				break;

			default:
				node.InputPorts[ThrowsOnceFromNode.AbortPort].ReceiveMessage(processor.GraphContext);
				break;
		}
	}

	private static void EndLastNode(GraphProcessor processor, Node node, Node relay, string endedBy)
	{
		switch (endedBy)
		{
			case "itself":
				processor.UpdateGraph(1.0);
				break;

			case "abort":
				node.InputPorts[StateNode<StateNodeContext>.AbortPort].ReceiveMessage(processor.GraphContext);
				break;

			default:
				relay.InputPorts[ActionNode.InputPort].ReceiveMessage(processor.GraphContext);
				break;
		}
	}

	private static TrackingActionNode ConnectOnActivateTracker(Graph graph, StopsGraphNode node)
	{
		var onActivate = new TrackingActionNode();
		graph.AddNode(node);
		graph.AddNode(onActivate);
		graph.AddConnection(new Connection(
			graph.EntryNode.OutputPorts[EntryNode.OutputPort],
			node.InputPorts[StopsGraphNode.InputPort]));
		graph.AddConnection(new Connection(
			node.OutputPorts[StopsGraphNode.OnActivatePort],
			onActivate.InputPorts[ActionNode.InputPort]));

		return onActivate;
	}

	// The node asks to end during its activation, which is deferred until the activation completes, and its own
	// OnActivate port aborts it before then.
	private static TrackingActionNode ConnectAbortedEndingNode(Graph graph, EndsOnActivateNode node)
	{
		var onEnded = new TrackingActionNode();
		graph.AddNode(node);
		graph.AddNode(onEnded);
		graph.AddConnection(new Connection(
			graph.EntryNode.OutputPorts[EntryNode.OutputPort],
			node.InputPorts[EndsOnActivateNode.InputPort]));
		graph.AddConnection(new Connection(
			node.OutputPorts[EndsOnActivateNode.OnActivatePort],
			node.InputPorts[EndsOnActivateNode.AbortPort]));
		graph.AddConnection(new Connection(
			node.OutputPorts[EndsOnActivateNode.OnEndedPort],
			onEnded.InputPorts[ActionNode.InputPort]));

		return onEnded;
	}

	// Stops the graph from its own activation or restart, as an effect it applies might by cancelling the ability the
	// graph runs for.
	private sealed class StopsGraphNode(bool onActivate) : StateNode<StateNodeContext>(restartOnRetrigger: true)
	{
		public GraphProcessor? Processor { get; set; }

		protected override void OnActivate(GraphContext graphContext)
		{
			if (onActivate)
			{
				Processor!.StopGraph();
			}
		}

		protected override void OnDeactivate(GraphContext graphContext)
		{
		}

		protected override void OnRestart(GraphContext graphContext)
		{
			Processor!.StopGraph();
		}
	}

	// Emits and asks to end from its activation, both of which wait for the activation to complete, and stops the graph
	// before it does. It does so once, as the ability it cancels is then gone.
	private sealed class DefersThenStopsGraphNode : StateNode<StateNodeContext>
	{
		public const byte OnEmittedPort = 4;

		public const byte OnEndedPort = 5;

		public GraphProcessor? Processor { get; set; }

		public int ActivatedCount { get; private set; }

		protected override void DefinePorts(List<InputPort> inputPorts, List<OutputPort> outputPorts)
		{
			base.DefinePorts(inputPorts, outputPorts);
			outputPorts.Add(CreatePort<EventPort>(OnEmittedPort, "OnEmitted"));
			outputPorts.Add(CreatePort<EventPort>(OnEndedPort, "OnEnded"));
		}

		protected override void OnActivate(GraphContext graphContext)
		{
			GraphProcessor? processor = Processor;

			if (processor is null)
			{
				return;
			}

			Processor = null;
			EmitMessage(graphContext, OnEmittedPort);
			DeactivateNodeAndEmitMessage(graphContext, OnEndedPort);
			processor.StopGraph();
		}

		protected override void OnActivated(GraphContext graphContext)
		{
			ActivatedCount++;
		}

		protected override void OnDeactivate(GraphContext graphContext)
		{
		}
	}

	// Emits from its activation, which waits for the activation to complete, then is aborted and started again before
	// it does, as an effect it applies might through an event that both aborts and retriggers it. It does so once.
	private sealed class StartsAgainNode : StateNode<StateNodeContext>
	{
		public const byte OnEmittedPort = 4;

		private bool _startedAgain;

		public int ActivatedCount { get; private set; }

		protected override void DefinePorts(List<InputPort> inputPorts, List<OutputPort> outputPorts)
		{
			base.DefinePorts(inputPorts, outputPorts);
			outputPorts.Add(CreatePort<EventPort>(OnEmittedPort, "OnEmitted"));
		}

		protected override void OnActivate(GraphContext graphContext)
		{
			EmitMessage(graphContext, OnEmittedPort);

			if (_startedAgain)
			{
				return;
			}

			_startedAgain = true;
			InputPorts[AbortPort].ReceiveMessage(graphContext);
			InputPorts[InputPort].ReceiveMessage(graphContext);
		}

		protected override void OnActivated(GraphContext graphContext)
		{
			ActivatedCount++;
		}

		protected override void OnDeactivate(GraphContext graphContext)
		{
		}
	}

	// Is aborted and started again from its own update, once, as an event the update sets off might, then has whatever
	// it is told done, and reports the update after that only if the activation it ran for is still going.
	private sealed class StartsAgainOnUpdateNode : StateNode<StateNodeContext>
	{
		public const byte OnUpdatedPort = 4;

		private bool _startedAgain;

		public Action<GraphContext>? AfterStartingAgain { get; set; }

		protected override void DefinePorts(List<InputPort> inputPorts, List<OutputPort> outputPorts)
		{
			base.DefinePorts(inputPorts, outputPorts);
			outputPorts.Add(CreatePort<EventPort>(OnUpdatedPort, "OnUpdated"));
		}

		protected override void OnActivate(GraphContext graphContext)
		{
		}

		protected override void OnDeactivate(GraphContext graphContext)
		{
		}

		protected override void OnUpdate(double deltaTime, GraphContext graphContext)
		{
			StartAgainThenReport(graphContext);
		}

		protected override void OnFixedUpdate(double deltaTime, GraphContext graphContext)
		{
			StartAgainThenReport(graphContext);
		}

		private void StartAgainThenReport(GraphContext graphContext)
		{
			if (_startedAgain)
			{
				return;
			}

			_startedAgain = true;
			StateNodeContext nodeContext = graphContext.GetNodeContext<StateNodeContext>(NodeID);
			InputPorts[AbortPort].ReceiveMessage(graphContext);
			InputPorts[InputPort].ReceiveMessage(graphContext);
			AfterStartingAgain?.Invoke(graphContext);

			if (nodeContext.Active)
			{
				EmitMessage(graphContext, OnUpdatedPort);
			}
		}
	}

	private sealed class ReportsTwiceNode : StateNode<StateNodeContext>
	{
		public const byte OnFirstPort = 4;

		public const byte OnSecondPort = 5;

		public void Report(GraphContext graphContext)
		{
			EmitMessage(graphContext, OnFirstPort, OnSecondPort);
		}

		protected override void DefinePorts(List<InputPort> inputPorts, List<OutputPort> outputPorts)
		{
			base.DefinePorts(inputPorts, outputPorts);
			outputPorts.Add(CreatePort<EventPort>(OnFirstPort, "OnFirst"));
			outputPorts.Add(CreatePort<EventPort>(OnSecondPort, "OnSecond"));
		}

		protected override void OnActivate(GraphContext graphContext)
		{
		}

		protected override void OnDeactivate(GraphContext graphContext)
		{
		}
	}

	// Ends when told to, as a timer running out does, and records whether its ending was an abort.
	private sealed class EndsOnDemandNode : StateNode<StateNodeContext>
	{
		public bool EndedAborted { get; private set; }

		public void End(GraphContext graphContext)
		{
			DeactivateNode(graphContext);
		}

		protected override void OnActivate(GraphContext graphContext)
		{
		}

		protected override void OnDeactivate(GraphContext graphContext)
		{
			EndedAborted = graphContext.GetNodeContext<StateNodeContext>(NodeID).WasAborted;
		}
	}

	// Throws once from the step it is told, as a node with a bug in it might, and reports from outside the graph's own
	// calls when asked, as an event handler does.
	private sealed class ThrowsOnceFromNode(string throwsFrom) : StateNode<StateNodeContext>
	{
		public const byte OnReportPort = 4;

		private bool _threw;

		public void Report(GraphContext graphContext)
		{
			EmitMessage(graphContext, OnReportPort);
		}

		protected override void DefinePorts(List<InputPort> inputPorts, List<OutputPort> outputPorts)
		{
			base.DefinePorts(inputPorts, outputPorts);
			outputPorts.Add(CreatePort<EventPort>(OnReportPort, "OnReport"));
		}

		protected override void OnActivate(GraphContext graphContext)
		{
			ThrowOnceFrom("activate");
		}

		protected override void OnDeactivate(GraphContext graphContext)
		{
		}

		protected override void OnUpdate(double deltaTime, GraphContext graphContext)
		{
			ThrowOnceFrom("update");
		}

		protected override void OnFixedUpdate(double deltaTime, GraphContext graphContext)
		{
			ThrowOnceFrom("fixed");
		}

#pragma warning disable S3218 // Inner class members should not shadow outer class "static" or type members
		private void ThrowOnceFrom(string step)
#pragma warning restore S3218 // Inner class members should not shadow outer class "static" or type members
		{
			if (step == throwsFrom && !_threw)
			{
				_threw = true;
				throw new NotSupportedException("The node failed.");
			}
		}
	}

	// Asks to report and to end from its first activation, which then throws, as a node with a bug in it might, and
	// reports or ends when told to afterwards.
	private sealed class FailsToActivateOnceNode : StateNode<StateNodeContext>
	{
		public const byte OnReportPort = 4;

		private bool _failed;

		public void Report(GraphContext graphContext)
		{
			EmitMessage(graphContext, OnReportPort);
		}

		public void End(GraphContext graphContext)
		{
			DeactivateNodeAndEmitMessage(graphContext);
		}

		protected override void DefinePorts(List<InputPort> inputPorts, List<OutputPort> outputPorts)
		{
			base.DefinePorts(inputPorts, outputPorts);
			outputPorts.Add(CreatePort<EventPort>(OnReportPort, "OnReport"));
		}

		protected override void OnActivate(GraphContext graphContext)
		{
			if (_failed)
			{
				return;
			}

			_failed = true;
			EmitMessage(graphContext, OnReportPort);
			DeactivateNodeAndEmitMessage(graphContext);
			throw new NotSupportedException("The activation failed.");
		}

		protected override void OnDeactivate(GraphContext graphContext)
		{
		}
	}

	// Throws on the execution it is told, as a handler with a bug in it might.
	private sealed class ThrowsOnExecutionNode(int throwOnExecution = 1) : ActionNode
	{
		private int _executions;

		protected override void Execute(GraphContext graphContext)
		{
			if (++_executions == throwOnExecution)
			{
				throw new NotSupportedException("The handler failed.");
			}
		}
	}

	// Starts its graph again as it is deactivated, once, as an ability activated by what its cleanup sets off might.
	private sealed class StartsGraphOnDeactivateNode(Action<Variables> variableOverrides)
		: StateNode<StateNodeContext>
	{
		public GraphProcessor? Processor { get; set; }

		public int ActivateCount { get; private set; }

		protected override void OnActivate(GraphContext graphContext)
		{
			ActivateCount++;
		}

		protected override void OnDeactivate(GraphContext graphContext)
		{
			GraphProcessor? processor = Processor;
			Processor = null;
			processor?.StartGraph(variableOverrides);
		}
	}

	// Throws from its first cleanup, as a node with a bug in it might, and can end itself on update as a timer does.
	private sealed class ThrowsOnDeactivateOnceNode(bool endsOnUpdate = false) : StateNode<StateNodeContext>
	{
		private bool _threw;

		public int ActivateCount { get; private set; }

		protected override void OnActivate(GraphContext graphContext)
		{
			ActivateCount++;
		}

		protected override void OnDeactivate(GraphContext graphContext)
		{
			if (!_threw)
			{
				_threw = true;
				throw new InvalidOperationException("The cleanup failed.");
			}
		}

		protected override void OnUpdate(double deltaTime, GraphContext graphContext)
		{
			if (endsOnUpdate)
			{
				DeactivateNodeAndEmitMessage(graphContext);
			}
		}
	}

	// Sends its own input a message as it cleans up, once, as an event that releasing what it holds might.
	private sealed class StartsItselfOnDeactivateNode : StateNode<StateNodeContext>
	{
		private bool _sent;

		public int ActivateCount { get; private set; }

		protected override void OnActivate(GraphContext graphContext)
		{
			ActivateCount++;
		}

		protected override void OnDeactivate(GraphContext graphContext)
		{
			if (!_sent)
			{
				_sent = true;
				InputPorts[InputPort].ReceiveMessage(graphContext);
			}
		}
	}

	private sealed class EndsOnActivateNode : StateNode<StateNodeContext>
	{
		public const byte OnEndedPort = 4;

		protected override void DefinePorts(List<InputPort> inputPorts, List<OutputPort> outputPorts)
		{
			base.DefinePorts(inputPorts, outputPorts);
			outputPorts.Add(CreatePort<EventPort>(OnEndedPort, "OnEnded"));
		}

		protected override void OnActivate(GraphContext graphContext)
		{
			DeactivateNodeAndEmitMessage(graphContext, OnEndedPort);
		}

		protected override void OnDeactivate(GraphContext graphContext)
		{
		}
	}

	// Sends its target's input a message from outside the graph's connections, once, as an event set off by the
	// target's own deactivation might.
	private sealed class StartsNodeOnceNode(Node target) : ActionNode
	{
		private bool _sent;

		protected override void Execute(GraphContext graphContext)
		{
			if (!_sent)
			{
				_sent = true;
				target.InputPorts[0].ReceiveMessage(graphContext);
			}
		}
	}

	// Aborts its target and starts it again from outside the graph's connections, once, as an event that does both
	// might.
	private sealed class EndsAndStartsNodeOnceNode(Node target) : ActionNode
	{
		private bool _sent;

		protected override void Execute(GraphContext graphContext)
		{
			if (!_sent)
			{
				_sent = true;
				target.InputPorts[StateNode<StateNodeContext>.AbortPort].ReceiveMessage(graphContext);
				target.InputPorts[StateNode<StateNodeContext>.InputPort].ReceiveMessage(graphContext);
			}
		}
	}

	// Ends the graph and then writes a variable, once, as a custom action that cancels the ability it runs for and
	// carries on might.
	private sealed class StopsThenWritesOnceNode : ActionNode
	{
		private bool _done;

		public GraphProcessor? Processor { get; set; }

		public void StopThenWrite(GraphContext graphContext)
		{
			if (_done)
			{
				return;
			}

			_done = true;
			Processor!.StopGraph();
			graphContext.GraphVariables.SetVar("value", 2);
		}

		protected override void Execute(GraphContext graphContext)
		{
			StopThenWrite(graphContext);
		}
	}

	// The same from a condition's test.
	private sealed class StopsThenWritesOnceConditionNode : ConditionNode
	{
		public StopsThenWritesOnceNode Action { get; } = new();

		protected override bool Test(GraphContext graphContext)
		{
			Action.StopThenWrite(graphContext);
			return true;
		}
	}

	// Aborts its target from outside the graph's connections, once, as an event set off by the target's own ending
	// might.
	private sealed class AbortsNodeOnceNode(Node target) : ActionNode
	{
		private bool _sent;

		protected override void Execute(GraphContext graphContext)
		{
			if (!_sent)
			{
				_sent = true;
				target.InputPorts[StateNode<StateNodeContext>.AbortPort].ReceiveMessage(graphContext);
			}
		}
	}
}
