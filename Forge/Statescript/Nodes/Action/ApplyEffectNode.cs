// Copyright © Gamesmiths Guild.

using System.Runtime.ExceptionServices;
using Gamesmiths.Forge.Core;
using Gamesmiths.Forge.Effects;

namespace Gamesmiths.Forge.Statescript.Nodes.Action;

/// <summary>
/// Applies one or more <see cref="Effect"/> instances to one or more entities.
/// </summary>
/// <remarks>
/// <para>The effect input accepts either a single <see cref="Effect"/> or an array of effects.</para>
/// <para>The target input accepts either a single <see cref="IForgeEntity"/> or an array of entities.</para>
/// <para>When either input resolves to an array, the node applies every effect to every target.</para>
/// <para>Because effects are resolved as instances, the same <see cref="Effect"/> can be reused across applications,
/// for example by storing it in a variable and re-reading it. Level and ownership are configured on the resolved effect
/// (see <c>EffectFromDataResolver</c>) rather than on the node.</para>
/// <para>The optional context-data input supplies a custom <see cref="EffectApplicationContext"/> (typically built by
/// an <see cref="Providers.IEffectContextDataProvider"/>) that is passed through the effect pipeline. It is resolved
/// for each target, with that target as the current element, before any effect is applied. When the input is unbound,
/// effects are applied without context data.</para>
/// </remarks>
public class ApplyEffectNode : ActionNode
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

	/// <inheritdoc/>
	public override string Description => "Applies effects to targets.";

	/// <inheritdoc/>
	protected override void DefineParameters(List<InputProperty> inputProperties, List<OutputVariable> outputVariables)
	{
		inputProperties.Add(new InputProperty("Effect", typeof(Effect)));
		inputProperties.Add(new InputProperty("Target", typeof(IForgeEntity)));
		inputProperties.Add(new InputProperty("Context Data", typeof(EffectApplicationContext), IsOptional: true));
		outputVariables.Add(new OutputVariable("Active Effect", typeof(ActiveEffectHandle)));
	}

	/// <inheritdoc/>
	protected override void Execute(GraphContext graphContext)
	{
		var handles = new List<ActiveEffectHandle>();
		ulong run = graphContext.RunStamp;

		ExceptionDispatchInfo? failure = EffectApplicationUtilities.ApplyEffects(
			graphContext,
			InputProperties[EffectInput].BoundName,
			InputProperties[TargetInput].BoundName,
			handles,
			InputProperties[ContextDataInput].BoundName);

		// An effect can end the graph as it applies, and one started over from there has outputs of its own.
		if (graphContext.RunStamp == run)
		{
			EffectApplicationUtilities.WriteHandleOutput(graphContext, OutputVariables[ActiveEffectOutput], handles);
		}

		failure?.Throw();
	}
}
