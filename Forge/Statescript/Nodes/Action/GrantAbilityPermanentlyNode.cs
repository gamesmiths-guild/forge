// Copyright © Gamesmiths Guild.

using System.Runtime.ExceptionServices;
using Gamesmiths.Forge.Abilities;
using Gamesmiths.Forge.Core;
using Gamesmiths.Forge.Effects;

namespace Gamesmiths.Forge.Statescript.Nodes.Action;

/// <summary>
/// Permanently grants an ability to an entity.
/// </summary>
/// <remarks>
/// <para>Permanent grants cannot be inhibited and the effects system never removes them, so use them for unlock-style
/// progression. They are undone only by an explicit revocation — the TryRevokeAbility node, or
/// <see cref="EntityAbilities.RevokeAbility"/>. For grants tied to a graph state's lifetime, use the GrantAbility
/// state node instead; for data-driven grants, use effects with a grant-ability component.</para>
/// <para>The ability-data input must resolve to an <see cref="AbilityData"/>. The entity input selects who receives
/// the grant, defaulting to the ability context's owner when unbound. The level input defaults to the ability
/// context's level, or <c>1</c> without a context.</para>
/// <para>The granted <see cref="AbilityHandle"/> is written to the node's output variable.</para>
/// </remarks>
/// <param name="levelOverridePolicy">When the ability is already granted, which level relationships override the
/// existing level.</param>
public class GrantAbilityPermanentlyNode(LevelComparison levelOverridePolicy = LevelComparison.None) : ActionNode
{
	/// <summary>
	/// Input property index for the ability data to grant.
	/// </summary>
	public const byte AbilityDataInput = 0;

	/// <summary>
	/// Input property index for the entity to grant the ability on.
	/// </summary>
	public const byte EntityInput = 1;

	/// <summary>
	/// Input property index for the ability level.
	/// </summary>
	public const byte LevelInput = 2;

	/// <summary>
	/// Input property index for the optional granting source entity.
	/// </summary>
	public const byte SourceInput = 3;

	/// <summary>
	/// Output variable index for the granted ability handle.
	/// </summary>
	public const byte AbilityOutput = 0;

	private readonly LevelComparison _levelOverridePolicy = levelOverridePolicy;

	/// <inheritdoc/>
	public override string Description =>
		"Permanently grants an ability to an entity (removed only by an explicit revocation).";

	/// <inheritdoc/>
	protected override void DefineParameters(List<InputProperty> inputProperties, List<OutputVariable> outputVariables)
	{
		inputProperties.Add(new InputProperty("Ability Data", typeof(AbilityData)));
		inputProperties.Add(new InputProperty("Entity", typeof(IForgeEntity)));
		inputProperties.Add(new InputProperty("Level", typeof(int)));
		inputProperties.Add(new InputProperty("Source", typeof(IForgeEntity), IsOptional: true));
		outputVariables.Add(new OutputVariable("Ability", typeof(AbilityHandle)));
	}

	/// <inheritdoc/>
	protected override void Execute(GraphContext graphContext)
	{
		if (!AbilityNodeUtilities.TryResolveAbilityData(
			graphContext,
			InputProperties[AbilityDataInput].BoundName,
			out AbilityData abilityData))
		{
			return;
		}

		IForgeEntity? entity = AbilityNodeUtilities.ResolveEntityOrOwner(
			graphContext,
			InputProperties[EntityInput].BoundName);

		if (entity is null)
		{
			return;
		}

		int level = AbilityNodeUtilities.ResolveLevelOrContext(graphContext, InputProperties[LevelInput].BoundName);
		EffectOwnership grantedBy = AbilityNodeUtilities.ResolveGrantSource(
			graphContext,
			InputProperties[SourceInput].BoundName);

		ulong run = graphContext.RunStamp;
		ExceptionDispatchInfo? failure = null;
		AbilityHandle handle = entity.Abilities.GrantPermanently(
			abilityData,
			level,
			_levelOverridePolicy,
			grantedBy,
			ref failure);

		// What hears of the grant can end the graph, and one started over from there has outputs of its own.
		if (graphContext.RunStamp == run)
		{
			AbilityNodeUtilities.WriteHandleOutput(graphContext, OutputVariables[AbilityOutput], handle);
		}

		failure?.Throw();
	}
}
