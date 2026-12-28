// Copyright © Gamesmiths Guild.

using System.Runtime.ExceptionServices;
using Gamesmiths.Forge.Core;
using Gamesmiths.Forge.Effects;
using Gamesmiths.Forge.Statescript.Ports;

namespace Gamesmiths.Forge.Statescript.Nodes.State;

/// <summary>
/// Applies one or more effects, stays active while any applied instance is still active, and removes still-active
/// instances on deactivation.
/// </summary>
/// <remarks>
/// <para>The effect input accepts either a single <see cref="Effect"/> or an array of effects.</para>
/// <para>The target input accepts either a single <see cref="IForgeEntity"/> or an array of entities.</para>
/// <para>Instant effects do not produce removable handles, so deactivation only removes effects that are still active.
/// </para>
/// <para>Because effects are resolved as instances, the same <see cref="Effect"/> can be reused across applications.
/// Level and ownership are configured on the resolved effect (see <c>EffectFromDataResolver</c>) rather than on the
/// node.</para>
/// <para>The optional context-data input supplies a custom <see cref="EffectApplicationContext"/> (typically built by
/// an <see cref="Providers.IEffectContextDataProvider"/>) that is passed through the effect pipeline. It is resolved
/// for each target, with that target as the current element, before any effect is applied. When the input is unbound,
/// effects are applied without context data.</para>
/// <para>A retrigger while the node is active is ignored, or with <paramref name="restartOnRetrigger"/> the node
/// removes the instances it applied and applies the effects again with its inputs re-resolved: a refresh that starts
/// durations and stacks over, firing the effects' removal and application cues on the way.</para>
/// </remarks>
/// <param name="restartOnRetrigger">Whether a retrigger re-applies the effects instead of being ignored.</param>
public class EffectNode(bool restartOnRetrigger = false) : StateNode<EffectNodeContext>(restartOnRetrigger)
{
	/// <summary>
	/// Input property index for the effect instance.
	/// </summary>
	public const byte EffectInput = 0;

	/// <summary>
	/// Input property index for the effect target.
	/// </summary>
	public const byte TargetInput = 1;

	/// <summary>
	/// Input property index for the optional effect application context data.
	/// </summary>
	public const byte ContextDataInput = 2;

	/// <summary>
	/// Output variable index for the applied effect handle(s).
	/// </summary>
	public const byte ActiveEffectOutput = 0;

	/// <summary>
	/// Output port index for the natural effect-end event.
	/// </summary>
	public const byte OnEffectEndPort = 4;

	/// <inheritdoc/>
	public override string Description =>
		"Applies effects, stays active while any applied effect remains active, emits OnEffectEnd when they all end " +
		"naturally, and removes still-active instances on deactivation.";

	/// <inheritdoc/>
	protected override void DefinePorts(List<InputPort> inputPorts, List<OutputPort> outputPorts)
	{
		base.DefinePorts(inputPorts, outputPorts);
		outputPorts.Add(CreatePort<EventPort>(OnEffectEndPort, "OnEffectEnd"));
	}

	/// <inheritdoc/>
	protected override void DefineParameters(List<InputProperty> inputProperties, List<OutputVariable> outputVariables)
	{
		inputProperties.Add(new InputProperty("Effect", typeof(Effect)));
		inputProperties.Add(new InputProperty("Target", typeof(IForgeEntity)));
		inputProperties.Add(new InputProperty("Context Data", typeof(EffectApplicationContext), IsOptional: true));
		outputVariables.Add(new OutputVariable("Active Effect", typeof(ActiveEffectHandle)));
	}

	/// <inheritdoc/>
	protected override void OnActivate(GraphContext graphContext)
	{
		ExceptionDispatchInfo? failure = null;
		ApplyEffects(graphContext, ref failure);
		failure?.Throw();
	}

	/// <inheritdoc/>
	protected override void OnDeactivate(GraphContext graphContext)
	{
		EffectNodeContext nodeContext = graphContext.GetNodeContext<EffectNodeContext>(NodeID);
		ExceptionDispatchInfo? failure = null;
		EffectApplicationUtilities.RemoveEffects(nodeContext.ActiveEffectHandles, ref failure);
		failure?.Throw();
	}

	/// <inheritdoc/>
	protected override void OnRestart(GraphContext graphContext)
	{
		EffectNodeContext nodeContext = graphContext.GetNodeContext<EffectNodeContext>(NodeID);

		// Removed before applying again: a stacking effect applied first would stack onto the running instance, and the
		// removal would then take the new application down with it. Losing an effect can also end this node or the
		// graph - it can cancel the ability the graph runs for - and the deactivation that follows must find nothing
		// left to remove a second time.
		List<ActiveEffectHandle> applied = [.. nodeContext.ActiveEffectHandles];
		nodeContext.ActiveEffectHandles.Clear();
		ExceptionDispatchInfo? failure = null;
		EffectApplicationUtilities.RemoveEffects(applied, ref failure);

		if (nodeContext.Active)
		{
			try
			{
				ApplyEffects(graphContext, ref failure);
			}
			catch (Exception exception)
			{
				failure ??= ExceptionDispatchInfo.Capture(exception);
			}
		}

		failure?.Throw();
	}

	/// <inheritdoc/>
	protected override void OnFixedUpdate(double deltaTime, GraphContext graphContext)
	{
		EffectNodeContext nodeContext = graphContext.GetNodeContext<EffectNodeContext>(NodeID);

		if (!EffectApplicationUtilities.RetainActiveEffects(nodeContext.ActiveEffectHandles))
		{
			DeactivateNodeAndEmitMessage(graphContext, OnEffectEndPort);
		}
	}

	private void ApplyEffects(GraphContext graphContext, ref ExceptionDispatchInfo? failure)
	{
		EffectNodeContext nodeContext = graphContext.GetNodeContext<EffectNodeContext>(NodeID);
		nodeContext.ActiveEffectHandles.Clear();

		ExceptionDispatchInfo? applying = EffectApplicationUtilities.ApplyEffects(
			graphContext,
			InputProperties[EffectInput].BoundName,
			InputProperties[TargetInput].BoundName,
			nodeContext.ActiveEffectHandles,
			InputProperties[ContextDataInput].BoundName,
			nodeContext);
		failure ??= applying;

		// An effect can end this node or the graph as it applies, and the deactivation that removes what the node
		// holds has then already run, before it held the effect.
		if (!nodeContext.Active)
		{
			EffectApplicationUtilities.RemoveEffects(nodeContext.ActiveEffectHandles, ref failure);
			return;
		}

		EffectApplicationUtilities.WriteHandleOutput(
			graphContext,
			OutputVariables[ActiveEffectOutput],
			nodeContext.ActiveEffectHandles);

		if (!EffectApplicationUtilities.RetainActiveEffects(nodeContext.ActiveEffectHandles))
		{
			DeactivateNodeAndEmitMessage(graphContext, OnEffectEndPort);
		}
	}
}
