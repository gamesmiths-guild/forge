// Copyright © Gamesmiths Guild.

using Gamesmiths.Forge.Core;
using Gamesmiths.Forge.Statescript.Ports;

namespace Gamesmiths.Forge.Statescript.Nodes.State;

/// <summary>
/// A state node that remains active for a configured duration, then deactivates. The duration is read from a bound
/// input property, allowing it to be a fixed variable value, driven by an entity attribute, or any other
/// <see cref="Properties.IPropertyResolver"/> that produces a <see langword="double"/>.
/// </summary>
/// <remarks>
/// <para>The duration input must resolve to a <see langword="double"/> value representing seconds.</para>
/// <para>The node accumulates elapsed time in its <see cref="TimerNodeContext"/> one fixed step at a time, during
/// <see cref="StateNode{T}.OnFixedUpdate"/> calls, so it ends on the same step on every machine. When the elapsed time
/// reaches or exceeds the duration, the node deactivates itself.</para>
/// <para>A retrigger while the timer runs is ignored, or with <paramref name="restartOnRetrigger"/> the elapsed time
/// starts again from zero, so the timer runs a full duration from the retrigger.</para>
/// </remarks>
/// <param name="restartOnRetrigger">Whether a retrigger restarts the timer instead of being ignored.</param>
public class TimerNode(bool restartOnRetrigger = false) : StateNode<TimerNodeContext>(restartOnRetrigger)
{
	/// <summary>
	/// Input property index for the timer duration.
	/// </summary>
	public const byte DurationInput = 0;

	/// <summary>
	/// Output port index for the natural timer-end event.
	/// </summary>
	public const byte OnTimerEndPort = 4;

	/// <inheritdoc/>
	public override string Description => "Remains active for a configured duration, emits OnTimerEnd when the timer " +
		"finishes naturally, then deactivates.";

	/// <inheritdoc/>
	protected override void DefinePorts(List<InputPort> inputPorts, List<OutputPort> outputPorts)
	{
		base.DefinePorts(inputPorts, outputPorts);
		outputPorts.Add(CreatePort<EventPort>(OnTimerEndPort, "OnTimerEnd"));
	}

	/// <inheritdoc/>
	protected override void DefineParameters(List<InputProperty> inputProperties, List<OutputVariable> outputVariables)
	{
		inputProperties.Add(new InputProperty("Duration", typeof(double)));
	}

	/// <inheritdoc/>
	protected override void OnActivate(GraphContext graphContext)
	{
		TimerNodeContext nodeContext = graphContext.GetNodeContext<TimerNodeContext>(NodeID);
		nodeContext.ElapsedTime = 0;
	}

	/// <inheritdoc/>
	protected override void OnDeactivate(GraphContext graphContext)
	{
	}

	/// <inheritdoc/>
	protected override void OnRestart(GraphContext graphContext)
	{
		OnActivate(graphContext);
	}

	/// <inheritdoc/>
	protected override void OnFixedUpdate(double deltaTime, GraphContext graphContext)
	{
		TimerNodeContext nodeContext = graphContext.GetNodeContext<TimerNodeContext>(NodeID);

		nodeContext.ElapsedTime += deltaTime;

		if (!graphContext.TryResolve(InputProperties[DurationInput].BoundName, out double duration))
		{
			return;
		}

		if (SteppedTime.HasPassed(nodeContext.ElapsedTime, duration))
		{
			DeactivateNodeAndEmitMessage(graphContext, OnTimerEndPort);
		}
	}
}
