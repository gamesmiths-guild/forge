// Copyright © Gamesmiths Guild.

using System.Runtime.ExceptionServices;
using Gamesmiths.Forge.Statescript.Ports;

namespace Gamesmiths.Forge.Statescript.Nodes;

/// <summary>
/// Node representing an action in the graph. It has a single input port that triggers the execution of the action and a
/// single output port that emits a message after the action is executed.
/// </summary>
public abstract class ActionNode : Node
{
	/// <summary>
	/// Port index for the input port.
	/// </summary>
	public const byte InputPort = 0;

	/// <summary>
	/// Port index for the output port.
	/// </summary>
	public const byte OutputPort = 0;

	/// <summary>
	/// Executes the action associated with this node. This method is called when the input port receives a message.
	/// </summary>
	/// <param name="graphContext">The current graph context.</param>
	protected abstract void Execute(GraphContext graphContext);

	/// <inheritdoc/>
	public override string Description => $"A {GetType().Name.Replace("Node", string.Empty)} action node.";

	/// <inheritdoc/>
#pragma warning disable SA1202 // Elements should be ordered by access
	internal override IEnumerable<int> GetReachableOutputPorts(byte inputPortIndex)
#pragma warning restore SA1202 // Elements should be ordered by access
	{
		yield return OutputPort;
	}

	/// <inheritdoc/>
	protected override void DefinePorts(List<InputPort> inputPorts, List<OutputPort> outputPorts)
	{
		inputPorts.Add(CreatePort<InputPort>(InputPort, "Input"));
		outputPorts.Add(CreatePort<EventPort>(OutputPort, "Output"));
	}

	/// <inheritdoc/>
	protected override void HandleMessage(InputPort receiverPort, GraphContext graphContext)
	{
		ulong run = graphContext.RunStamp;
		ExceptionDispatchInfo? failure = null;

		// Counted as running, so a graph the action ends and starts over waits for it to return rather than have what
		// it does next land on the new run.
		graphContext.RunningFrames++;
		bool outer = graphContext.EnterAction(this);

		try
		{
			// What an authority action does only the server decides: a client's run goes on as if it had happened.
			if (NetworkKind != NodeNetworkKind.Authority || !graphContext.IsOnClient)
			{
				Execute(graphContext);
				graphContext.NotifyActionExecuted(this);
			}
		}
		catch (Exception exception)
		{
			failure = ExceptionDispatchInfo.Capture(exception);
		}

		graphContext.ExitAction(outer);
		ExceptionDispatchInfo? leave = graphContext.LeaveFrame();
		(failure ?? leave)?.Throw();

		// An action can end the graph - cancelling the ability it runs for - and then leads nowhere.
		if (graphContext.RunStamp == run)
		{
			OutputPorts[OutputPort].EmitMessage(graphContext);
		}
	}
}
