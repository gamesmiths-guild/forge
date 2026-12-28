// Copyright © Gamesmiths Guild.

using System.Runtime.ExceptionServices;
using Gamesmiths.Forge.Abilities;
using Gamesmiths.Forge.Core;
using Gamesmiths.Forge.Statescript.Ports;

namespace Gamesmiths.Forge.Statescript;

/// <summary>
/// Base class for all Nodes in the Statescript system.
/// </summary>
public abstract class Node
{
	/// <summary>
	/// Defines the input and output ports for this node by adding them to the provided lists.
	/// </summary>
	/// <remarks>
	/// Subclasses must override this method to declare their ports. The base class handles finalization.
	/// </remarks>
	/// <param name="inputPorts">The list to add input ports to.</param>
	/// <param name="outputPorts">The list to add output ports to.</param>
	protected abstract void DefinePorts(List<InputPort> inputPorts, List<OutputPort> outputPorts);

	/// <summary>
	/// Gets a description of the node type, which is used in editor tooltips and documentation.
	/// </summary>
	public virtual string Description => $"{GetType().Name.Replace("Node", string.Empty)} node.";

	/// <summary>
	/// Gets what this node's work means to a networked game. <see cref="NodeNetworkKind.Simulation"/> unless the node
	/// type says otherwise.
	/// </summary>
	public virtual NodeNetworkKind NetworkKind => NodeNetworkKind.Simulation;

	/// <summary>
	/// Gets or sets the region the node's graph puts it in, which changes where it runs in a networked game. Set it
	/// while building the graph, before the graph first runs.
	/// </summary>
	public NodeRegion Region { get; set; }

	/// <summary>
	/// Gets or sets the unique identifier for this node.
	/// </summary>
	public Guid NodeID { get; set; }

	/// <summary>
	/// Gets the node's position in its graph: 0 for the entry node, then 1, 2, 3... in the order the nodes were added.
	/// Assigned when the graph starts.
	/// </summary>
	/// <remarks>
	/// Updates walk active state nodes in this order. It depends only on how the graph was built, so every machine that
	/// builds the same graph walks it the same way, whatever order its nodes happened to activate in.
	/// </remarks>
	public int Index { get; internal set; }

	/// <summary>
	/// Gets the input ports of this node.
	/// </summary>
	public InputPort[] InputPorts { get; }

	/// <summary>
	/// Gets the output ports of this node.
	/// </summary>
	public OutputPort[] OutputPorts { get; }

	/// <summary>
	/// Gets the input property declarations for this node. Each entry describes a named value the node reads at
	/// runtime. Use <see cref="BindInput"/> to assign the actual variable or property name.
	/// </summary>
	public InputProperty[] InputProperties { get; }

	/// <summary>
	/// Gets the output variable declarations for this node. Each entry describes a named variable the node writes at
	/// runtime. Use <see cref="BindOutput"/> to assign the actual variable name.
	/// </summary>
	public OutputVariable[] OutputVariables { get; }

	/// <summary>
	/// Gets the subgraph output ports of this node. This is a cached subset of <see cref="OutputPorts"/> containing
	/// only <see cref="SubgraphPort"/> instances, built once during construction to avoid runtime type checks.
	/// </summary>
	internal SubgraphPort[] SubgraphPorts { get; }

	internal virtual bool IsStateNode => false;

	/// <summary>
	/// Initializes a new instance of the <see cref="Node"/> class.
	/// </summary>
	protected Node()
	{
		NodeID = Guid.NewGuid();

		var inputPorts = new List<InputPort>();
		var outputPorts = new List<OutputPort>();

#pragma warning disable S1699 // Constructors should only call non-overridable methods
		DefinePorts(inputPorts, outputPorts);
#pragma warning restore S1699 // Constructors should only call non-overridable methods

		foreach (InputPort inputPort in inputPorts)
		{
			inputPort.SetOwnerNode(this);
		}

		InputPorts = [.. inputPorts];
		OutputPorts = [.. outputPorts];
		SubgraphPorts = [.. OutputPorts.OfType<SubgraphPort>()];

		var inputProperties = new List<InputProperty>();
		var outputVariables = new List<OutputVariable>();

#pragma warning disable S1699 // Constructors should only call non-overridable methods
		DefineParameters(inputProperties, outputVariables);
#pragma warning restore S1699 // Constructors should only call non-overridable methods

		InputProperties = [.. inputProperties];
		OutputVariables = [.. outputVariables];
	}

	/// <summary>
	/// Binds an input property to a variable or property name. At runtime, the node will resolve this name through
	/// <see cref="GraphContext.TryResolve{T}"/> or <see cref="GraphContext.TryResolveVariant"/>.
	/// </summary>
	/// <param name="index">The zero-based index of the input property to bind (as declared in
	/// <see cref="DefineParameters"/>).</param>
	/// <param name="propertyName">The name of the graph variable or property to bind to.</param>
	/// <exception cref="ArgumentOutOfRangeException">Thrown if <paramref name="index"/> is out of range.</exception>
	/// <exception cref="ArgumentException"><paramref name="propertyName"/> is empty or default.</exception>
#pragma warning disable SA1202 // Elements should be ordered by access
	public void BindInput(byte index, StringKey propertyName)
#pragma warning restore SA1202 // Elements should be ordered by access
	{
		if (propertyName == StringKey.Empty)
		{
			throw new ArgumentException("Property name must not be empty or default.", nameof(propertyName));
		}

		if (index >= InputProperties.Length)
		{
			throw new ArgumentOutOfRangeException(
				nameof(index),
				$"Input index {index} is out of range. This node has {InputProperties.Length} input(s).");
		}

		InputProperties[index] = InputProperties[index] with { BoundName = propertyName };
	}

	/// <summary>
	/// Binds an output variable to a variable name with an explicit scope override. Use this overload when the target
	/// variable bag (graph vs shared) should be configurable at bind time rather than fixed by the node's schema.
	/// </summary>
	/// <param name="index">The zero-based index of the output variable to bind.</param>
	/// <param name="variableName">The name of the variable to bind to.</param>
	/// <param name="scope">Which <see cref="Variables"/> bag this output should write to.</param>
	/// <exception cref="ArgumentOutOfRangeException">Thrown if <paramref name="index"/> is out of range.</exception>
	/// <exception cref="ArgumentException"><paramref name="variableName"/> is empty or default.</exception>
	public void BindOutput(byte index, StringKey variableName, VariableScope scope = VariableScope.Graph)
	{
		if (variableName == StringKey.Empty)
		{
			throw new ArgumentException("Variable name must not be empty or default.", nameof(variableName));
		}

		if (index >= OutputVariables.Length)
		{
			throw new ArgumentOutOfRangeException(
				nameof(index),
				$"Output index {index} is out of range. This node has {OutputVariables.Length} output(s).");
		}

		OutputVariables[index] = OutputVariables[index] with { BoundName = variableName, Scope = scope };
	}

	internal void OnMessageReceived(
		InputPort receiverPort,
		GraphContext graphContext)
	{
		graphContext.InternalNodeActivationStatus[NodeID] = true;
		EntityAbilities? unpredicted = EnterRegion(graphContext);

		try
		{
			HandleMessage(receiverPort, graphContext);
		}
		finally
		{
			ExitRegion(unpredicted);
		}
	}

	internal void OnSubgraphDisabledMessageReceived(GraphContext graphContext)
	{
		if (!graphContext.InternalNodeActivationStatus.TryAdd(NodeID, false))
		{
			if (!graphContext.InternalNodeActivationStatus[NodeID])
			{
				return;
			}

			graphContext.InternalNodeActivationStatus[NodeID] = false;
		}

		ulong run = graphContext.RunStamp;
		EntityAbilities? unpredicted = EnterRegion(graphContext);
		ExceptionDispatchInfo? failure = null;

		// A disabling that throws anywhere still disables everything below this node, so nothing is left running under
		// it, and lets this node finish its own instead of leaving it half done. What threw first propagates after.
		try
		{
			BeforeDisable(graphContext);
		}
		catch (Exception exception)
		{
			failure = ExceptionDispatchInfo.Capture(exception);
		}

		// A state node's OnDeactivate can end the graph, and the rest of this disabling belongs to the run that ended:
		// a graph started over from there has nodes of its own.
		for (int i = 0; i < OutputPorts.Length && graphContext.RunStamp == run; i++)
		{
			try
			{
				OutputPorts[i].InternalEmitDisableSubgraphMessage(graphContext);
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

		ExitRegion(unpredicted);
		failure?.Throw();
	}

	/// <summary>
	/// Returns the indices of output ports that may emit a message when the specified input port receives a message.
	/// Used at graph construction time for static loop detection.
	/// </summary>
	/// <remarks>
	/// <para>The default implementation returns all output ports for any input, which is a safe over-approximation.
	/// Subclasses should override this to provide precise mappings for accurate cycle detection.</para>
	/// </remarks>
	/// <param name="inputPortIndex">The index of the input port that received the message.</param>
	/// <returns>An enumerable of output port indices that may fire in response.</returns>
	internal virtual IEnumerable<int> GetReachableOutputPorts(byte inputPortIndex)
	{
		for (int i = 0; i < OutputPorts.Length; i++)
		{
			yield return i;
		}
	}

	/// <summary>
	/// Returns the output ports that emit <b>regular messages</b> (not disable-subgraph messages) when this node
	/// receives a disable-subgraph signal. Used at graph construction time for static loop detection.
	/// </summary>
	/// <remarks>
	/// <para>When a node receives a disable-subgraph signal, two things happen: (1) some output ports may emit regular
	/// messages (e.g., <c>OnDeactivatePort</c> on a <see cref="Nodes.StateNode{T}"/>), and (2) all output ports
	/// propagate the disable-subgraph signal downstream. This method returns only category (1): the ports that emit
	/// regular messages, which can trigger <see cref="HandleMessage"/> on downstream nodes.</para>
	/// <para>The default implementation returns empty (no regular messages emitted during disable), which is correct
	/// for <see cref="Nodes.ActionNode"/> and <see cref="Nodes.ConditionNode"/>.</para>
	/// </remarks>
	/// <returns>An enumerable of output port indices that emit regular messages during disable.</returns>
	internal virtual IEnumerable<int> GetMessagePortsOnDisable()
	{
		return [];
	}

	/// <summary>
	/// Updates this node with the given delta time. The default implementation does nothing.
	/// Override in subclasses that need per-frame or per-tick logic (e.g., <see cref="Nodes.StateNode{T}"/>).
	/// </summary>
	/// <param name="deltaTime">The time elapsed since the last update, in seconds.</param>
	/// <param name="graphContext">The graph context.</param>
	internal virtual void Update(double deltaTime, GraphContext graphContext)
	{
	}

	/// <summary>
	/// Updates this node on the host's fixed step. The default implementation does nothing.
	/// </summary>
	/// <remarks>
	/// Separate from <see cref="Update"/> because the two run at different rates and answer different questions: the
	/// frame rate is whatever the machine manages, while the fixed rate is agreed in advance and is the only rate at
	/// which repeating the same work twice gives the same answer twice. Physics is the usual reason a host has a fixed
	/// step; a networked simulation, where every peer must reproduce the same steps, is the other.
	/// </remarks>
	/// <param name="deltaTime">The length of the fixed step, in seconds.</param>
	/// <param name="graphContext">The graph context.</param>
	internal virtual void FixedUpdate(double deltaTime, GraphContext graphContext)
	{
	}

	// Starts the node on a client's copy of the server's graph, because the server said so rather than because a
	// message arrived. Only state nodes run that way.
	internal virtual void ActivateRemotely(GraphContext graphContext)
	{
	}

	internal virtual void DeactivateRemotely(GraphContext graphContext)
	{
	}

	// Advances an activation a client heard of late by the time it had already run on the server.
	internal virtual void CatchUp(double elapsed, GraphContext graphContext)
	{
	}

	/// <summary>
	/// Gets the activation this node is running in the given context. The default implementation runs none.
	/// </summary>
	/// <param name="graphContext">The graph context.</param>
	/// <param name="activationId">The running activation, unique within the context.</param>
	/// <returns><see langword="true"/> if the node is active in the context.</returns>
	internal virtual bool TryGetActivation(GraphContext graphContext, out ulong activationId)
	{
		activationId = 0;
		return false;
	}

	/// <summary>
	/// Starts presenting the node's running activation. The default implementation presents nothing.
	/// </summary>
	/// <param name="graphContext">The graph context.</param>
	/// <returns>What the presentation needs to end, handed back to <see cref="EndPresentation"/>.</returns>
	internal virtual object? StartPresentation(GraphContext graphContext)
	{
		return null;
	}

	/// <summary>
	/// Ends a presentation <see cref="StartPresentation"/> started. The default implementation does nothing.
	/// </summary>
	/// <param name="presentation">What <see cref="StartPresentation"/> returned.</param>
	internal virtual void EndPresentation(object? presentation)
	{
	}

	/// <summary>
	/// Brings a presentation <see cref="StartPresentation"/> started in line with the activation a restore kept
	/// running. The default implementation has nothing to bring in line.
	/// </summary>
	/// <param name="graphContext">The graph's context.</param>
	/// <param name="presentation">What <see cref="StartPresentation"/> returned.</param>
	/// <returns>Whether the presentation caught up; one that didn't is asked again at the next pass.</returns>
	internal virtual bool RestorePresentation(GraphContext graphContext, object? presentation)
	{
		return true;
	}

	/// <summary>
	/// Lets go of what the node's running activation holds outside the graph, before a restore replaces it. The default
	/// implementation holds nothing.
	/// </summary>
	/// <param name="graphContext">The graph context.</param>
	internal virtual void DetachForRestore(GraphContext graphContext)
	{
	}

	/// <summary>
	/// Takes hold again of what a running activation brought back by a restore holds outside the graph. The default
	/// implementation holds nothing.
	/// </summary>
	/// <param name="graphContext">The graph context.</param>
	internal virtual void AttachForRestore(GraphContext graphContext)
	{
	}

	/// <summary>
	/// Creates a port of the specified type with the given index.
	/// </summary>
	/// <typeparam name="T">The type of port to create.</typeparam>
	/// <param name="index">The index of the port.</param>
	/// <param name="label">The editor-facing label for the port.</param>
	/// <returns>The created port.</returns>
	protected static T CreatePort<T>(byte index, string label = "")
		where T : Port, new()
	{
		return new T
		{
			Index = index,
			Label = label ?? string.Empty,
		};
	}

	/// <summary>
	/// Defines the input properties and output variables for this node. Subclasses override this method to declare
	/// their parameter schema: the labels and expected types. The actual variable/property names are bound later via
	/// <see cref="BindInput"/> and <see cref="BindOutput"/>.
	/// </summary>
	/// <remarks>
	/// <para>The default implementation declares no parameters, which is correct for nodes like
	/// <see cref="Nodes.EntryNode"/> and <see cref="Nodes.ExitNode"/> that have no data dependencies.</para>
	/// <para>This method is invoked from the base <see cref="Node"/> constructor, before any derived constructor body
	/// runs. If the parameter schema depends on constructor arguments, capture them through field or
	/// primary-constructor initializers (which execute before the base constructor). Assignments inside a constructor
	/// body happen too late and this method would observe default field values.</para>
	/// </remarks>
	/// <param name="inputProperties">The list to add input property declarations to.</param>
	/// <param name="outputVariables">The list to add output variable declarations to.</param>
	protected virtual void DefineParameters(List<InputProperty> inputProperties, List<OutputVariable> outputVariables)
	{
		// Intentionally left blank.
	}

	/// <summary>
	/// Emits a message from the specified output ports.
	/// </summary>
	/// <param name="graphContext">The graph context.</param>
	/// <param name="portIds">The IDs of the output ports to emit the message from.</param>
	protected virtual void EmitMessage(GraphContext graphContext, params int[] portIds)
	{
		ulong run = graphContext.RunStamp;

		// A port whose message ends the graph ends the ones after it too.
		for (int i = 0; i < portIds.Length && graphContext.RunStamp == run; i++)
		{
			OutputPorts[portIds[i]].EmitMessage(graphContext);
		}
	}

	/// <summary>
	/// Handles an incoming message on the specified input port.
	/// </summary>
	/// <param name="receiverPort">The input port that received the message.</param>
	/// <param name="graphContext">The graph context.</param>
	protected virtual void HandleMessage(InputPort receiverPort, GraphContext graphContext)
	{
	}

	/// <summary>
	/// Called before the node is disabled.
	/// </summary>
	/// <param name="graphContext">The graph context.</param>
	protected virtual void BeforeDisable(GraphContext graphContext)
	{
	}

	/// <summary>
	/// Called after the node is disabled.
	/// </summary>
	/// <param name="graphContext">The graph context.</param>
	protected virtual void AfterDisable(GraphContext graphContext)
	{
	}

	private protected static void ExitRegion(EntityAbilities? entered)
	{
		if (entered is not null)
		{
			entered.UnpredictedDepth--;
		}
	}

	// While a node of a ServerOnly region runs, what it does to the graph's owner isn't the doing of the client
	// predicting it, which doesn't run the node: the server sends it. Hands back what the exit takes.
	private protected EntityAbilities? EnterRegion(GraphContext graphContext)
	{
		if (Region != NodeRegion.ServerOnly
			|| graphContext.ActivationContext is not AbilityBehaviorContext context
			|| !context.Owner.Abilities.TracksPrediction)
		{
			return null;
		}

		context.Owner.Abilities.UnpredictedDepth++;
		return context.Owner.Abilities;
	}
}
