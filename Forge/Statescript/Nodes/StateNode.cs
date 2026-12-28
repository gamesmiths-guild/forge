// Copyright © Gamesmiths Guild.

using System.Runtime.ExceptionServices;
using Gamesmiths.Forge.Core;
using Gamesmiths.Forge.Statescript.Ports;

namespace Gamesmiths.Forge.Statescript.Nodes;

/// <summary>
/// Node representing a state in the graph. It has input ports for activation and abortion, output ports for activation,
/// deactivation, and abortion events, as well as a subgraph output port.
/// </summary>
/// <remarks>
/// A message that reaches the input while the node is already active - a retrigger - is ignored, unless the node was
/// built to restart (<see cref="RestartOnRetrigger"/>), in which case it starts over through <see cref="OnRestart"/>.
/// One that reaches it while the node is still starting, being aborted or deactivating, or while its graph is stopping,
/// is ignored either way. An abort that reaches a node that is not running is ignored too.
/// </remarks>
/// <typeparam name="T">The type of the state node context.</typeparam>
/// <param name="restartOnRetrigger">Whether a retrigger restarts the node through <see cref="OnRestart"/> instead of
/// being ignored. Only a node that overrides <see cref="OnRestart"/> passes this on.</param>
public abstract class StateNode<T>(bool restartOnRetrigger = false) : Node
	where T : StateNodeContext, new()
{
	/// <summary>
	/// Port index for the input port.
	/// </summary>
#pragma warning disable RCS1158 // Static member in generic type should use a type parameter
	public const byte InputPort = 0;

	/// <summary>
	/// Port index for the abort port.
	/// </summary>
	public const byte AbortPort = 1;

	/// <summary>
	/// Port index for the on activate port.
	/// </summary>
	public const byte OnActivatePort = 0;

	/// <summary>
	/// Port index for the on deactivate port.
	/// </summary>
	public const byte OnDeactivatePort = 1;

	/// <summary>
	/// Port index for the on abort port.
	/// </summary>
	public const byte OnAbortPort = 2;

	/// <summary>
	/// Port index for the subgraph port.
	/// </summary>
	public const byte SubgraphPort = 3;
#pragma warning restore RCS1158 // Static member in generic type should use a type parameter

	/// <summary>
	/// Called when the node is activated.
	/// </summary>
	/// <param name="graphContext">The graph's context.</param>
	protected abstract void OnActivate(GraphContext graphContext);

	/// <summary>
	/// Called when the node is deactivated.
	/// </summary>
	/// <param name="graphContext">The graph's context.</param>
	protected abstract void OnDeactivate(GraphContext graphContext);

	/// <inheritdoc/>
	public override string Description => $"A {GetType().Name.Replace("Node", string.Empty)} state node.";

	/// <summary>
	/// Gets a value indicating whether a retrigger - a message reaching the input while the node is already active -
	/// restarts the node through <see cref="OnRestart"/>. When <see langword="false"/>, the default, a retrigger is
	/// ignored.
	/// </summary>
	public bool RestartOnRetrigger { get; } = restartOnRetrigger;

	internal override bool IsStateNode => true;

	/// <summary>
	/// Updates this state node with the given delta time. Only processes the update if the node is currently active,
	/// and did not start or restart during this update.
	/// </summary>
	/// <param name="deltaTime">The time elapsed since the last update, in seconds.</param>
	/// <param name="graphContext">The graph's context.</param>
#pragma warning disable SA1202 // Elements should be ordered by access
	internal override void Update(double deltaTime, GraphContext graphContext)
#pragma warning restore SA1202 // Elements should be ordered by access
	{
		StateNodeContext? nodeContext = ContextToUpdate(graphContext);

		if (nodeContext is not null)
		{
			EntityAbilities? unpredicted = EnterFrame(graphContext, nodeContext);
			ExceptionDispatchInfo? failure = null;

			try
			{
				OnUpdate(deltaTime, graphContext);
			}
			catch (Exception exception)
			{
				failure = ExceptionDispatchInfo.Capture(exception);
			}

			ExceptionDispatchInfo? exit = ExitFrame(graphContext, nodeContext, unpredicted);
			(failure ?? exit)?.Throw();
		}
	}

	/// <summary>
	/// Updates this state node on the host's fixed step. Only processes the update if the node is currently active,
	/// and did not start or restart during this step.
	/// </summary>
	/// <param name="deltaTime">The length of the fixed step, in seconds.</param>
	/// <param name="graphContext">The graph's context.</param>
	internal override void FixedUpdate(double deltaTime, GraphContext graphContext)
	{
		StateNodeContext? nodeContext = ContextToUpdate(graphContext);

		if (nodeContext is not null)
		{
			RunFixedUpdate(deltaTime, graphContext, nodeContext);
		}
	}

	/// <inheritdoc/>
	internal override void ActivateRemotely(GraphContext graphContext)
	{
		StateNodeContext nodeContext = graphContext.GetOrCreateNodeContext<T>(NodeID);

		if (nodeContext.Active || nodeContext.Deactivating)
		{
			return;
		}

		graphContext.InternalNodeActivationStatus[NodeID] = true;
		nodeContext.WasAborted = false;
		RunActivation(graphContext, nodeContext, restarting: false, NodeActivationReason.Replication);
	}

	/// <inheritdoc/>
	internal override void DeactivateRemotely(GraphContext graphContext)
	{
		if (IsNodeActive(graphContext))
		{
			Deactivate(graphContext)?.Throw();
		}
	}

	/// <inheritdoc/>
	internal override void CatchUp(double elapsed, GraphContext graphContext)
	{
		if (IsNodeActive(graphContext))
		{
			RunFixedUpdate(elapsed, graphContext, graphContext.GetNodeContext<StateNodeContext>(NodeID));
		}
	}

	/// <inheritdoc/>
	internal override bool TryGetActivation(GraphContext graphContext, out ulong activationId)
	{
		if (graphContext.HasNodeContext(NodeID)
			&& graphContext.GetNodeContext<StateNodeContext>(NodeID) is { Active: true } nodeContext)
		{
			activationId = nodeContext.ActivationId;
			return true;
		}

		activationId = 0;
		return false;
	}

	/// <inheritdoc/>
	internal override object? StartPresentation(GraphContext graphContext)
	{
		return OnPresentationActivated(graphContext);
	}

	/// <inheritdoc/>
	internal override void EndPresentation(object? presentation)
	{
		OnPresentationDeactivated(presentation);
	}

	/// <inheritdoc/>
	internal override bool RestorePresentation(GraphContext graphContext, object? presentation)
	{
		return OnPresentationRestored(graphContext, presentation);
	}

	/// <inheritdoc/>
	internal override void DetachForRestore(GraphContext graphContext)
	{
		OnRestoreDetach(graphContext);
	}

	/// <inheritdoc/>
	internal override void AttachForRestore(GraphContext graphContext)
	{
		OnRestoreAttach(graphContext);
	}

	/// <inheritdoc/>
	internal override IEnumerable<int> GetReachableOutputPorts(byte inputPortIndex)
	{
		if (inputPortIndex == InputPort)
		{
			// InputPort fires OnActivatePort and SubgraphPort directly, and may fire OnDeactivatePort and custom
			// EventPorts via deferred deactivation.
			yield return OnActivatePort;
			yield return OnDeactivatePort;
			yield return SubgraphPort;

			for (int i = SubgraphPort + 1; i < OutputPorts.Length; i++)
			{
				yield return i;
			}
		}
		else if (inputPortIndex == AbortPort)
		{
			// AbortPort fires OnAbortPort directly, then DeactivateNode fires OnDeactivatePort and all SubgraphPorts
			// via BeforeDisable.
			yield return OnDeactivatePort;
			yield return OnAbortPort;

			for (int i = 0; i < SubgraphPorts.Length; i++)
			{
				yield return SubgraphPorts[i].Index;
			}
		}
	}

	/// <inheritdoc/>
	internal override IEnumerable<int> GetMessagePortsOnDisable()
	{
		// BeforeDisable fires OnDeactivatePort.EmitMessage() as a regular message.
		yield return OnDeactivatePort;
	}

	/// <summary>
	/// Called every update tick while the node is active. Override this method to implement per-frame or per-tick logic
	/// such as timers, animations, or continuous state evaluation.
	/// </summary>
	/// <param name="deltaTime">The time elapsed since the last update, in seconds.</param>
	/// <param name="graphContext">The graph's context.</param>
	protected virtual void OnUpdate(double deltaTime, GraphContext graphContext)
	{
	}

	/// <summary>
	/// Called on every fixed step while the node is active. Override this instead of <see cref="OnUpdate"/> for logic
	/// that has to advance at a rate agreed in advance rather than at whatever rate the machine renders: moving a
	/// body, steering a character, asking the physics world a question, or anything a networked peer has to be able to
	/// reproduce step for step.
	/// </summary>
	/// <remarks>
	/// <para>Both hooks exist because the two rates are different and neither substitutes for the other. The frame
	/// rate is whatever the machine manages and can drift far above or below the fixed rate, so a body driven from
	/// <see cref="OnUpdate"/> is pushed a different amount per second on a fast machine than on a slow one, and a
	/// physics query asked from there is asked several times about a world that has not changed, or not at all in the
	/// step where it did.</para>
	/// <para>The name says <em>fixed</em> rather than <em>physics</em> because the interval is the guarantee and
	/// physics is only the most common reason to want one: a dedicated server with physics switched off still runs
	/// this rail, and a networked simulation drives it from its own clock rather than from the engine's.</para>
	/// <para>A host that never drives the fixed step simply never calls this, and a node that overrides it stops
	/// running rather than running at the wrong rate - which is the honest failure, since silently falling back to
	/// the frame would reintroduce exactly what overriding this avoids. Timers, animations and anything counting
	/// wall-clock time belong in <see cref="OnUpdate"/>, whose delta is the one the player experiences.</para>
	/// </remarks>
	/// <param name="deltaTime">The length of the fixed step, in seconds.</param>
	/// <param name="graphContext">The graph's context.</param>
	protected virtual void OnFixedUpdate(double deltaTime, GraphContext graphContext)
	{
	}

	/// <summary>
	/// Called once the node has finished activating or restarting, after <see cref="OnActivate"/> or
	/// <see cref="OnRestart"/>, after <see cref="OnActivatePort"/> and <see cref="SubgraphPort"/> have been emitted,
	/// and after any messages deferred during activation have been flushed. Not called when the node deactivated
	/// itself while activating.
	/// </summary>
	/// <remarks>
	/// <para>Use this instead of <see cref="OnActivate"/> for work that must emit messages <b>interleaved</b> with
	/// other state changes on the activation frame — a loop that writes an iteration variable before each emission,
	/// for example. Messages emitted from <see cref="OnActivate"/> are deferred and flushed as a batch afterwards, so
	/// any per-emission state written alongside them would already hold its final value by the time they fire.</para>
	/// <para>The node is guaranteed to be active when this is called, but anything reached from here can deactivate it
	/// or stop the graph. Implementations that emit more than once must re-check between emissions that the context
	/// they hold is still <see cref="StateNodeContext.Active"/>.</para>
	/// </remarks>
	/// <param name="graphContext">The graph's context.</param>
	protected virtual void OnActivated(GraphContext graphContext)
	{
	}

	/// <summary>
	/// Called in place of <see cref="OnActivate"/> when a retrigger reaches the node while it is active and it was
	/// built to restart (<see cref="RestartOnRetrigger"/>). Override it to start the node over; the default does
	/// nothing.
	/// </summary>
	/// <remarks>
	/// <para>No deactivation runs first: the node stays active throughout, so an override releases whatever the running
	/// activation holds - an applied effect, a spawned instance - before acquiring it again, or it is left behind.
	/// Releasing can reach the rest of the graph and end the node or stop the graph, so an override checks that the
	/// context it released from is still <see cref="StateNodeContext.Active"/> before acquiring again. A node whose
	/// activation only resets its own counters can simply call <see cref="OnActivate"/>.</para>
	/// <para>The rest of the restart runs like an activation: <see cref="OnActivatePort"/> and
	/// <see cref="SubgraphPort"/> emit again, messages emitted from here are deferred until they have, and
	/// <see cref="OnActivated"/> runs once it is complete. Like an activation, it is first updated on the next pass,
	/// so no time from before the retrigger counts toward the new run. The subgraph is retriggered rather than torn
	/// down, so each node in it follows its own <see cref="RestartOnRetrigger"/>; a node whose subgraph depends on what
	/// the restart replaces disables that subgraph here first, so it comes back fresh.</para>
	/// <para>A node that overrides this takes a <c>restartOnRetrigger</c> constructor parameter and passes it to the
	/// base constructor, which is how an editor knows to offer the choice.</para>
	/// </remarks>
	/// <param name="graphContext">The graph's context.</param>
	protected virtual void OnRestart(GraphContext graphContext)
	{
	}

	/// <summary>
	/// The presentation half of a <see cref="NodeNetworkKind.Presentation"/> node: starts showing the running
	/// activation - plays the animation, starts the sound, writes the visual property. Called from the presentation
	/// pass (<see cref="GraphProcessor.Present"/>), which the host runs once at the end of each frame.
	/// </summary>
	/// <remarks>
	/// <para>The pass presents net change only. An activation that started and ended between two passes is never
	/// presented, and one that is still running is presented once, however many passes it lasts. A restart, or an end
	/// followed by a new activation, is a different activation: the pass ends the old presentation through
	/// <see cref="OnPresentationDeactivated"/> before it presents the new one.</para>
	/// <para>The node is active when this runs, but reads only what its simulation half kept in its context. Inputs are
	/// resolved in <see cref="OnActivate"/> or <see cref="OnRestart"/> and kept there, not here: a resolver can draw
	/// from <see cref="GraphContext.Random"/>, the deterministic gameplay random, and a draw made only on peers that
	/// present puts their rolls out of step with the rest; an input can also change before the pass runs. It must not
	/// change gameplay or the graph - emit, write variables, apply effects - because peers that do not present, such as
	/// a dedicated server, would not do it. That belongs in <see cref="OnActivate"/>, and anything that ends the node,
	/// like the length of what it plays, is counted in <see cref="OnFixedUpdate"/>.</para>
	/// </remarks>
	/// <param name="graphContext">The graph's context.</param>
	/// <returns>What <see cref="OnPresentationDeactivated"/> needs to end this presentation, such as the player that
	/// was started; <see langword="null"/> when there is nothing to end.</returns>
	protected virtual object? OnPresentationActivated(GraphContext graphContext)
	{
		return null;
	}

	/// <summary>
	/// Ends what <see cref="OnPresentationActivated"/> started, in the first presentation pass after the presented
	/// activation ended, restarted, or its graph stopped, or right after it started when starting ended it.
	/// </summary>
	/// <remarks>
	/// The node may be running a new activation by then, or its graph may be gone along with the node's context, so
	/// this gets only what <see cref="OnPresentationActivated"/> returned, or <see langword="null"/> when it threw.
	/// </remarks>
	/// <param name="presentation">What <see cref="OnPresentationActivated"/> returned, or <see langword="null"/> when
	/// it threw.</param>
	protected virtual void OnPresentationDeactivated(object? presentation)
	{
	}

	/// <summary>
	/// Brings what <see cref="OnPresentationActivated"/> started in line with the activation after a restore that kept
	/// it running, in the first presentation pass after the restore: seeks an animation to the pose the activation is
	/// now at, or a sound to where it now plays. The default has nothing to bring in line.
	/// </summary>
	/// <remarks>
	/// <para>A restore can put a running activation back to an earlier or later point of itself, as scrubbing a
	/// timeline does, and the pass presents net change only: the activation is still the one presented, so it isn't
	/// started again. What the activation counts in its context, such as the time it has played, is the restored
	/// count. A restore that ends the activation or replaces it with another ends the presentation and starts the new
	/// one instead, through <see cref="OnPresentationDeactivated"/> and <see cref="OnPresentationActivated"/>.</para>
	/// <para>A presentation that can't catch up yet, such as a sound while the game is paused, returns
	/// <see langword="false"/>, and is asked again at each pass until it returns <see langword="true"/> or its
	/// activation ends.</para>
	/// <para>The same rules as <see cref="OnPresentationActivated"/> apply: read only what the simulation half kept in
	/// the context, and change no gameplay or graph state. A restore that leaves the activation where the presentation
	/// already shows it, as replaying ticks to the same point does, should change nothing.</para>
	/// </remarks>
	/// <param name="graphContext">The graph's context.</param>
	/// <param name="presentation">What <see cref="OnPresentationActivated"/> returned.</param>
	/// <returns>Whether the presentation caught up with the activation.</returns>
	protected virtual bool OnPresentationRestored(GraphContext graphContext, object? presentation)
	{
		return true;
	}

	/// <summary>
	/// Called when <see cref="GraphProcessor.RestoreSnapshot"/> is about to replace this node's running activation, to
	/// let go of what it holds outside the graph: an event subscription, a property it overrides, a signal connection.
	/// The default does nothing.
	/// </summary>
	/// <remarks>
	/// <para>A restore runs no <see cref="OnDeactivate"/>. The activation isn't ending, it's being replaced by the one
	/// the snapshot holds, which may be the same one, so undo only what <see cref="OnRestoreAttach"/> redoes. Change no
	/// gameplay or graph state: emit nothing, write no variables, apply or remove no effects. What the node did to the
	/// world, such as an effect it applied, comes back with whatever restores the world.</para>
	/// <para>The node context is still the replaced activation's. Running nodes are detached newest activation first.
	/// </para>
	/// </remarks>
	/// <param name="graphContext">The graph's context.</param>
	protected virtual void OnRestoreDetach(GraphContext graphContext)
	{
	}

	/// <summary>
	/// Called when <see cref="GraphProcessor.RestoreSnapshot"/> has brought back a running activation of this node, to
	/// take hold again of what it holds outside the graph. The default does nothing.
	/// </summary>
	/// <remarks>
	/// <para>A restore runs no <see cref="OnActivate"/>. The activation isn't starting, it carries on from where the
	/// snapshot was taken, so work from what the node context recorded, such as the entity it subscribed to, rather
	/// than resolving inputs again: they may have changed since. Like <see cref="OnRestoreDetach"/>, it changes no
	/// gameplay and emits nothing.</para>
	/// <para>The node context is the restored copy. Running nodes are attached oldest activation first, the order they
	/// took hold in.</para>
	/// </remarks>
	/// <param name="graphContext">The graph's context.</param>
	protected virtual void OnRestoreAttach(GraphContext graphContext)
	{
	}

	/// <summary>
	/// Checks whether this node is active in the graph's current run.
	/// </summary>
	/// <remarks>
	/// Code that carries on after reaching outside the node - emitting a message, applying or removing an effect -
	/// checks the context it held from before instead, whose <see cref="StateNodeContext.Active"/> turns false once the
	/// node ends or its run does. What it reached can deactivate the node (an <see cref="AbortPort"/> message) or end
	/// the graph (an <see cref="ExitNode"/>), and once the graph has started over, this finds the new run's context.
	/// </remarks>
	/// <param name="graphContext">The graph's context.</param>
	/// <returns><see langword="true"/> if the node context still exists and the node is still active; otherwise,
	/// <see langword="false"/>.</returns>
	protected bool IsNodeActive(GraphContext graphContext)
	{
		return graphContext.HasNodeContext(NodeID)
			&& graphContext.GetNodeContext<StateNodeContext>(NodeID).Active;
	}

	/// <inheritdoc/>
	protected override void DefinePorts(List<InputPort> inputPorts, List<OutputPort> outputPorts)
	{
		inputPorts.Add(CreatePort<InputPort>(InputPort, "Input"));
		inputPorts.Add(CreatePort<InputPort>(AbortPort, "Abort"));
		outputPorts.Add(CreatePort<EventPort>(OnActivatePort, "OnActivate"));
		outputPorts.Add(CreatePort<EventPort>(OnDeactivatePort, "OnDeactivate"));
		outputPorts.Add(CreatePort<EventPort>(OnAbortPort, "OnAbort"));
		outputPorts.Add(CreatePort<SubgraphPort>(SubgraphPort, "Subgraph"));
	}

	/// <inheritdoc/>
	protected sealed override void HandleMessage(InputPort receiverPort, GraphContext graphContext)
	{
		if (receiverPort.Index == InputPort)
		{
			// Nothing starts in a graph that is stopping: the stop may already have passed the node, leaving it running
			// in a graph that is gone.
			if (graphContext.IsStopping)
			{
				return;
			}

			StateNodeContext nodeContext = graphContext.GetOrCreateNodeContext<T>(NodeID);

			// A retrigger. OnActivate expects to start from inactive, and running it again would lose whatever the
			// running activation holds, so it is ignored unless the node knows how to start over. One that reaches the
			// node while it is still starting is ignored either way, or the restart would run inside the activation it
			// starts over, and so is one that reaches it while it is being aborted, or the abort would tear the restart
			// down.
			if (nodeContext.Active)
			{
				if (RestartOnRetrigger && !nodeContext.Activating && !nodeContext.WasAborted)
				{
					RunActivation(graphContext, nodeContext, restarting: true, NodeActivationReason.Link);
				}

				return;
			}

			// Still deactivating. Starting over in the middle of that would leave the rest of the deactivation to tear
			// down the new activation instead of the old one.
			if (nodeContext.Deactivating)
			{
				return;
			}

			// Code is still running for the activation that ended - the node aborted and started again from inside it -
			// so the start waits for that code to return: what it has left to do, such as removing the cue it was
			// applying, is then done before the new activation begins rather than to it.
			if (nodeContext.RunningFrames > 0)
			{
				nodeContext.StartHeld = true;
				return;
			}

			nodeContext.WasAborted = false;
			RunActivation(graphContext, nodeContext, restarting: false, NodeActivationReason.Link);
		}
		else if (receiverPort.Index == AbortPort)
		{
			if (!graphContext.HasNodeContext(NodeID))
			{
				return;
			}

			StateNodeContext nodeContext = graphContext.GetNodeContext<StateNodeContext>(NodeID);

			// Only a running node is aborted: one that never started, has ended or is still ending has nothing to
			// abort. A start still waiting for the code of its last activation to return is aborted all the same.
			if (!nodeContext.Active)
			{
				nodeContext.StartHeld = false;
				return;
			}

			nodeContext.WasAborted = true;
			EntityAbilities? unpredicted = EnterFrame(graphContext, nodeContext);
			ExceptionDispatchInfo? failure = null;

			try
			{
				OutputPorts[OnAbortPort].EmitMessage(graphContext);
			}
			catch (Exception exception)
			{
				failure = ExceptionDispatchInfo.Capture(exception);
			}

			// OnAbort can end this node or the graph first. A handler that throws still lets the abort end the node
			// rather than leave it running as aborted, and a start sent to it from OnAbort waits for that.
			ExceptionDispatchInfo? deactivation = nodeContext.Active ? Deactivate(graphContext) : null;
			ExceptionDispatchInfo? exit = ExitFrame(graphContext, nodeContext, unpredicted);
			(failure ?? deactivation ?? exit)?.Throw();
		}
	}

	/// <inheritdoc/>
	protected override void EmitMessage(GraphContext graphContext, params int[] portIds)
	{
		StateNodeContext nodeContext = graphContext.GetNodeContext<StateNodeContext>(NodeID);

		if (nodeContext.Activating)
		{
			nodeContext.DeferredEmitMessageData.AddRange(portIds);

			return;
		}

		EntityAbilities? unpredicted = EnterFrame(graphContext, nodeContext);
		ExceptionDispatchInfo? failure = null;

		try
		{
			// A port whose message ends this node, or the graph, ends the ones after it too: a subgraph started after
			// that would run under a node that is already gone.
			for (int i = 0; i < portIds.Length && nodeContext.Active; i++)
			{
				OutputPorts[portIds[i]].EmitMessage(graphContext);
			}
		}
		catch (Exception exception)
		{
			failure = ExceptionDispatchInfo.Capture(exception);
		}

		ExceptionDispatchInfo? exit = ExitFrame(graphContext, nodeContext, unpredicted);
		(failure ?? exit)?.Throw();
	}

	/// <summary>
	/// Deactivates the node and emits messages through the specified event ports.
	/// </summary>
	/// <remarks>
	/// <para>If the node is currently in the process of activating, the deactivation and message emissions will be
	/// deferred until activation is complete. This prevents race conditions during the activation process.</para>
	/// <para>Use this method because it guarantees that the messages are fired in the right order.</para>
	/// <para>OutputPort[OnDeactivatePort] (OnDeactivate) will always be called upon node deactivation and should not be
	/// used here.</para>
	/// <para>The messages are emitted even when the deactivation throws, since the node has still ended, and the
	/// exception propagates once they have been.</para>
	/// <para>On a client's copy of the server's graph, a node the server runs ends only when the server says, so this
	/// does nothing there, outside a <see cref="NodeRegion.ClientOnly"/> region.</para>
	/// </remarks>
	/// <param name="graphContext">The graph's context.</param>
	/// <param name="eventPortIds">ID of ports you want to Emit a message to.</param>
	protected void DeactivateNodeAndEmitMessage(GraphContext graphContext, params int[] eventPortIds)
	{
		if (EndsOnlyRemotely(graphContext))
		{
			return;
		}

		StateNodeContext nodeContext = graphContext.GetNodeContext<StateNodeContext>(NodeID);

		if (nodeContext.Activating)
		{
			nodeContext.DeferredDeactivationEventPortIds = eventPortIds;
			return;
		}

		ulong run = graphContext.RunStamp;
		graphContext.FinalizationDeferralCount++;

		// A node whose cleanup throws has still ended, and still reports how, so what waits on that report goes on.
		ExceptionDispatchInfo? failure = Deactivate(graphContext);

		try
		{
			// A port whose message ends the graph ends the ones after it too.
			for (int i = 0; i < eventPortIds.Length && graphContext.RunStamp == run; i++)
			{
				Validation.Assert(
					eventPortIds[i] > OnAbortPort,
					"DeactivateNodeAndEmitMessage should be used only with custom ports.");
				Validation.Assert(
					OutputPorts[eventPortIds[i]] is EventPort,
					"Only EventPorts can be used for deactivation events.");
				OutputPorts[eventPortIds[i]].EmitMessage(graphContext);
			}
		}
		catch (Exception exception)
		{
			failure ??= ExceptionDispatchInfo.Capture(exception);
		}

		// A run that ended along the way took its count with it, and the next one keeps its own. One still going
		// completes once nothing is left running, even if an emission threw, whose exception then propagates rather
		// than the completion's.
		if (graphContext.RunStamp == run)
		{
			graphContext.FinalizationDeferralCount--;
			ExceptionDispatchInfo? completion = graphContext.FinalizeIfIdle();
			failure ??= completion;
		}

		failure?.Throw();
	}

	/// <summary>
	/// Deactivates the node without emitting any custom messages.
	/// </summary>
	/// <remarks>
	/// Like <see cref="DeactivateNodeAndEmitMessage"/>, it does nothing on a client's copy of the server's graph
	/// outside a <see cref="NodeRegion.ClientOnly"/> region.
	/// </remarks>
	/// <param name="graphContext">The graph's context.</param>
	protected void DeactivateNode(GraphContext graphContext)
	{
		if (EndsOnlyRemotely(graphContext))
		{
			return;
		}

		Deactivate(graphContext)?.Throw();
	}

	/// <inheritdoc/>
	protected sealed override void BeforeDisable(GraphContext graphContext)
	{
		if (!graphContext.HasNodeContext(NodeID))
		{
			return;
		}

		StateNodeContext nodeContext = graphContext.GetNodeContext<StateNodeContext>(NodeID);

		// A node that has ended has nothing to disable, but a start still waiting for the code of its last activation
		// to return is disabled with it.
		if (!nodeContext.Active)
		{
			nodeContext.StartHeld = false;
			return;
		}

		nodeContext.Active = false;
		nodeContext.Deactivating = true;

		base.BeforeDisable(graphContext);

		OutputPorts[OnDeactivatePort].EmitMessage(graphContext);
	}

	/// <inheritdoc/>
	protected sealed override void AfterDisable(GraphContext graphContext)
	{
		if (!graphContext.HasNodeContext(NodeID))
		{
			return;
		}

		StateNodeContext nodeContext = graphContext.GetNodeContext<StateNodeContext>(NodeID);

		if (nodeContext.Active)
		{
			return;
		}

		if (!graphContext.ActiveStateNodes.Remove(this))
		{
			return;
		}

		base.AfterDisable(graphContext);

		// A cleanup that throws has still ended the node: it can be started again rather than ignore every start for
		// the rest of the run, and a graph it was the last one running in completes.
		EntityAbilities? unpredicted = EnterFrame(graphContext, nodeContext);
		ExceptionDispatchInfo? failure = null;

		try
		{
			OnDeactivate(graphContext);
		}
		catch (Exception exception)
		{
			failure = ExceptionDispatchInfo.Capture(exception);
		}

		nodeContext.Deactivating = false;
		ExceptionDispatchInfo? exit = ExitFrame(graphContext, nodeContext, unpredicted);
		(failure ?? exit)?.Throw();
	}

	// Counts the code running for an activation on its node and on the graph, so that a start of either waits for that
	// code to return instead of having what it has left to do land on the new activation or run.
	private protected EntityAbilities? EnterFrame(GraphContext graphContext, StateNodeContext nodeContext)
	{
		nodeContext.RunningFrames++;
		graphContext.RunningFrames++;
		return EnterRegion(graphContext);
	}

	// Everything that waited for the code to return runs, even when some of it throws, and the first failure is handed
	// back for the caller to rethrow unless its own code failed first, so what threw first is what propagates.
	private protected ExceptionDispatchInfo? ExitFrame(
		GraphContext graphContext,
		StateNodeContext nodeContext,
		EntityAbilities? unpredicted)
	{
		ExitRegion(unpredicted);
		nodeContext.RunningFrames--;
		ExceptionDispatchInfo? restart = null;

		// The start that waited for this activation's code follows once it has returned, unless the node's context went
		// with its run in the meantime.
		if (nodeContext.RunningFrames == 0 && nodeContext.StartHeld)
		{
			nodeContext.StartHeld = false;

			if (graphContext.HasNodeContext(NodeID)
				&& graphContext.GetNodeContext<StateNodeContext>(NodeID) == nodeContext)
			{
				try
				{
					InputPorts[InputPort].ReceiveMessage(graphContext);
				}
				catch (Exception exception)
				{
					restart = ExceptionDispatchInfo.Capture(exception);
				}
			}
		}

		ExceptionDispatchInfo? leave = graphContext.LeaveFrame();
		return restart ?? leave;
	}

	// A node that starts during a pass, restarted or ended and started again by one updated before it, would otherwise
	// count that pass's delta - time from before it started - toward the new run. Waiting for the next pass starts its
	// clock where an activation between passes starts it.
	private StateNodeContext? ContextToUpdate(GraphContext graphContext)
	{
		if (!graphContext.HasNodeContext(NodeID))
		{
			return null;
		}

		StateNodeContext nodeContext = graphContext.GetNodeContext<StateNodeContext>(NodeID);

		return nodeContext.Active && nodeContext.ActivationStamp != graphContext.UpdateStamp ? nodeContext : null;
	}

	private bool EndsOnlyRemotely(GraphContext graphContext)
	{
		return graphContext.IsRemote && Region != NodeRegion.ClientOnly;
	}

	private void RunFixedUpdate(double deltaTime, GraphContext graphContext, StateNodeContext nodeContext)
	{
		EntityAbilities? unpredicted = EnterFrame(graphContext, nodeContext);
		ExceptionDispatchInfo? failure = null;

		try
		{
			OnFixedUpdate(deltaTime, graphContext);
		}
		catch (Exception exception)
		{
			failure = ExceptionDispatchInfo.Capture(exception);
		}

		ExceptionDispatchInfo? exit = ExitFrame(graphContext, nodeContext, unpredicted);
		(failure ?? exit)?.Throw();
	}

	private void RunActivation(
		GraphContext graphContext,
		StateNodeContext nodeContext,
		bool restarting,
		NodeActivationReason reason)
	{
		EntityAbilities? unpredicted = EnterFrame(graphContext, nodeContext);
		ExceptionDispatchInfo? failure = null;

		try
		{
			nodeContext.Activating = true;
			nodeContext.ActivationReason = reason;
			nodeContext.ActivationStamp = graphContext.UpdateStamp;
			nodeContext.ActivationId = ++graphContext.ActivationCount;
			nodeContext.HoldOrder = HoldSequence.Next();

			if (restarting)
			{
				OnRestart(graphContext);
			}
			else
			{
				ActivateNode(graphContext);
			}

			// The node's own work can end it or stop the whole graph - an effect cancelling the ability this graph
			// runs for - and so can whatever OnActivate reaches. Nothing is emitted for a node that is already gone: a
			// subgraph started under one would run with nothing left to disable it.
			if (nodeContext.Active)
			{
				OutputPorts[OnActivatePort].EmitMessage(graphContext);
			}

			if (nodeContext.Active)
			{
				OutputPorts[SubgraphPort].EmitMessage(graphContext);
			}

			nodeContext.Activating = false;

			HandleDeferredEmitMessages(graphContext, nodeContext);
			HandleDeferredDeactivationMessages(graphContext, nodeContext);

			if (nodeContext.Active)
			{
				OnActivated(graphContext);
			}
		}
		catch (Exception exception)
		{
			// An activation that throws is over all the same: the node emits and ends as usual from then on, and what
			// the activation deferred goes with it rather than being left for the next one.
			nodeContext.Activating = false;
			nodeContext.DeferredEmitMessageData.Clear();
			nodeContext.DeferredDeactivationEventPortIds = null;
			failure = ExceptionDispatchInfo.Capture(exception);
		}

		ExceptionDispatchInfo? exit = ExitFrame(graphContext, nodeContext, unpredicted);
		(failure ?? exit)?.Throw();
	}

	private void ActivateNode(GraphContext graphContext)
	{
		StateNodeContext nodeContext = graphContext.GetNodeContext<StateNodeContext>(NodeID);
		nodeContext.Active = true;
		graphContext.ActiveStateNodes.Add(this);
		OnActivate(graphContext);
	}

	// A deactivation that throws anywhere still disables the node's whole subgraph, so nothing is left running under
	// it, and lets the node finish deactivating rather than leave it part way through and ignoring every start. What
	// threw first is handed back.
	private ExceptionDispatchInfo? Deactivate(GraphContext graphContext)
	{
		ulong run = graphContext.RunStamp;
		ExceptionDispatchInfo? failure = null;

		try
		{
			BeforeDisable(graphContext);
		}
		catch (Exception exception)
		{
			failure = ExceptionDispatchInfo.Capture(exception);
		}

		// OnDeactivate can end the graph, which deactivates everything this would have, and a graph started over from
		// there has nodes of its own.
		for (int i = 0; i < SubgraphPorts.Length && graphContext.RunStamp == run; i++)
		{
			try
			{
				SubgraphPorts[i].EmitDisableSubgraphMessage(graphContext);
			}
			catch (Exception exception)
			{
				failure ??= ExceptionDispatchInfo.Capture(exception);
			}
		}

		try
		{
			AfterDisable(graphContext);
		}
		catch (Exception exception)
		{
			failure ??= ExceptionDispatchInfo.Capture(exception);
		}

		return failure;
	}

	// What was deferred belongs to the activation, so a node aborted or a graph stopped along the way drops the rest: a
	// node that has already ended must not keep emitting, or report a second ending, or reach for a discarded context.
	private void HandleDeferredEmitMessages(GraphContext graphContext, StateNodeContext nodeContext)
	{
		List<int> deferred = nodeContext.DeferredEmitMessageData;

		for (int i = 0; i < deferred.Count && nodeContext.Active; i++)
		{
			OutputPorts[deferred[i]].EmitMessage(graphContext);
		}

		deferred.Clear();
	}

	private void HandleDeferredDeactivationMessages(GraphContext graphContext, StateNodeContext nodeContext)
	{
		int[]? eventPortIds = nodeContext.DeferredDeactivationEventPortIds;
		nodeContext.DeferredDeactivationEventPortIds = null;

		if (eventPortIds is not null && nodeContext.Active)
		{
			DeactivateNodeAndEmitMessage(graphContext, eventPortIds);
		}
	}
}
