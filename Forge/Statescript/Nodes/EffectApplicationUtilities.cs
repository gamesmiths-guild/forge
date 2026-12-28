// Copyright © Gamesmiths Guild.

using System.Runtime.ExceptionServices;
using Gamesmiths.Forge.Core;
using Gamesmiths.Forge.Effects;
using Gamesmiths.Forge.Tags;

namespace Gamesmiths.Forge.Statescript.Nodes;

internal static class EffectApplicationUtilities
{
	// An effect a handler throws for as it lands lands all the same, and so do the ones after it: the handles of all
	// are kept, and the first exception is handed back.
	public static ExceptionDispatchInfo? ApplyEffects(
		GraphContext graphContext,
		StringKey effectInputName,
		StringKey entityInputName,
		ICollection<ActiveEffectHandle>? activeHandles = null,
		StringKey contextDataInputName = default,
		StateNodeContext? nodeContext = null)
	{
		if (!TryResolveEffects(graphContext, effectInputName, out IReadOnlyList<Effect> effects)
			|| !TryResolveEntities(graphContext, entityInputName, out IReadOnlyList<IForgeEntity?> entities))
		{
			return null;
		}

		// Resolved for every target before any effect applies, so what one target's effects change does not reach the
		// contexts of the others.
		EffectApplicationContext?[]? applicationContexts =
			ResolveContextData(graphContext, contextDataInputName, entities);
		ulong run = graphContext.RunStamp;
		ExceptionDispatchInfo? failure = null;

		for (int entityIndex = 0; entityIndex < entities.Count; entityIndex++)
		{
			if (entities[entityIndex] is not { } entity)
			{
				continue;
			}

			for (int effectIndex = 0; effectIndex < effects.Count; effectIndex++)
			{
				// An effect can end the graph as it applies - cancelling the ability it runs for - or the state node
				// applying it, and the rest are then not applied for a graph or a node that is gone.
				if (graphContext.RunStamp != run || nodeContext?.Active == false)
				{
					return failure;
				}

				// The context is null when no context-data input is bound; ApplyEffectInternal handles both cases.
				ActiveEffectHandle? handle = entity.EffectsManager.ApplyEffectInternal(
					effects[effectIndex],
					applicationContexts?[entityIndex],
					out _,
					ref failure);

				if (handle is not null && activeHandles is not null)
				{
					activeHandles.Add(handle);
				}
			}
		}

		return failure;
	}

	/// <summary>
	/// Writes the active effect handles produced by an application to the node's bound output variable, choosing a
	/// scalar or array write based on the bound variable's shape. Instant applications produce no handle, so the array
	/// form is compact (only real handles) and the scalar form is <see langword="null"/> when no handle was produced.
	/// </summary>
	/// <param name="graphContext">The graph execution context.</param>
	/// <param name="output">The node's handle output variable.</param>
	/// <param name="handles">The handles collected during application.</param>
	public static void WriteHandleOutput(
		GraphContext graphContext,
		OutputVariable output,
		IReadOnlyList<ActiveEffectHandle> handles)
	{
		if (output.BoundName == StringKey.Empty)
		{
			return;
		}

		Variables? variables = output.Scope == VariableScope.Shared
			? graphContext.SharedVariables
			: graphContext.GraphVariables;

		if (variables is null)
		{
			return;
		}

		if (variables.TryGetObjectArrayElementType(output.BoundName, out Type? elementType))
		{
			object?[] values = new object?[handles.Count];
			for (int i = 0; i < handles.Count; i++)
			{
				values[i] = handles[i];
			}

			variables.DefineObjectArrayVariable(output.BoundName, elementType, values);
			return;
		}

		if (variables.TryGetObjectVariableType(output.BoundName, out _))
		{
			variables.SetObject(output.BoundName, handles.Count > 0 ? handles[0] : null);
		}
	}

	// A removal that throws still lets the rest be removed, rather than leave them applied with nothing left tracking
	// them. What threw first is handed back.
	public static void RemoveEffects(IList<ActiveEffectHandle> activeHandles, ref ExceptionDispatchInfo? failure)
	{
		for (int i = 0; i < activeHandles.Count; i++)
		{
			ActiveEffectHandle handle = activeHandles[i];

			if (!handle.IsValid || handle.ActiveEffect is null)
			{
				continue;
			}

			try
			{
				handle.ActiveEffect.EffectEvaluatedData.Target.EffectsManager.RemoveEffect(handle);
			}
			catch (Exception exception)
			{
				failure ??= ExceptionDispatchInfo.Capture(exception);
			}
		}

		activeHandles.Clear();
	}

	public static bool RetainActiveEffects(IList<ActiveEffectHandle> activeHandles)
	{
		for (int i = activeHandles.Count - 1; i >= 0; i--)
		{
			if (!activeHandles[i].IsValid)
			{
				activeHandles.RemoveAt(i);
			}
		}

		return activeHandles.Count > 0;
	}

	/// <summary>
	/// Resolves a handle input that accepts either a single <see cref="ActiveEffectHandle"/> or an array of handles.
	/// </summary>
	/// <param name="graphContext">The graph execution context.</param>
	/// <param name="handleInputName">The bound name of the handle input property.</param>
	/// <param name="handles">The resolved handles.</param>
	/// <returns><see langword="true"/> when at least one handle was resolved.</returns>
	public static bool TryResolveHandles(
		GraphContext graphContext,
		StringKey handleInputName,
		out IReadOnlyList<ActiveEffectHandle> handles)
	{
		if (graphContext.TryResolveObjectArray(
			handleInputName,
			typeof(ActiveEffectHandle),
			out object?[]? resolvedHandleArray))
		{
			var resolvedHandles = new List<ActiveEffectHandle>(resolvedHandleArray.Length);

			for (int i = 0; i < resolvedHandleArray.Length; i++)
			{
				if (resolvedHandleArray[i] is ActiveEffectHandle handle)
				{
					resolvedHandles.Add(handle);
				}
			}

			handles = resolvedHandles;
			return resolvedHandles.Count > 0;
		}

		if (graphContext.TryResolveObject(handleInputName, typeof(ActiveEffectHandle), out object? resolvedHandle)
			&& resolvedHandle is ActiveEffectHandle singleHandle)
		{
			handles = [singleHandle];
			return true;
		}

		handles = [];
		return false;
	}

	/// <summary>
	/// Resolves a tag input that accepts either a single <see cref="Tag"/> or an array of tags.
	/// </summary>
	/// <param name="graphContext">The graph execution context.</param>
	/// <param name="tagInputName">The bound name of the tag input property.</param>
	/// <param name="tags">The resolved tags.</param>
	/// <returns><see langword="true"/> when at least one tag was resolved.</returns>
	public static bool TryResolveTags(
		GraphContext graphContext,
		StringKey tagInputName,
		out IReadOnlyList<Tag> tags)
	{
		if (graphContext.TryResolveObjectArray(tagInputName, typeof(Tag), out object?[]? resolvedTagArray))
		{
			var resolvedTags = new List<Tag>(resolvedTagArray.Length);

			for (int i = 0; i < resolvedTagArray.Length; i++)
			{
				if (resolvedTagArray[i] is Tag tag)
				{
					resolvedTags.Add(tag);
				}
			}

			tags = resolvedTags;
			return resolvedTags.Count > 0;
		}

		if (graphContext.TryResolveObject(tagInputName, typeof(Tag), out object? resolvedTag)
			&& resolvedTag is Tag singleTag)
		{
			tags = [singleTag];
			return true;
		}

		tags = [];
		return false;
	}

	/// <summary>
	/// Resolves an effect input that accepts either a single <see cref="Effect"/> or an array of effects.
	/// </summary>
	/// <param name="graphContext">The graph execution context.</param>
	/// <param name="effectInputName">The bound name of the effect input property.</param>
	/// <param name="effects">The resolved effects.</param>
	/// <returns><see langword="true"/> when at least one effect was resolved.</returns>
	public static bool TryResolveEffects(
		GraphContext graphContext,
		StringKey effectInputName,
		out IReadOnlyList<Effect> effects)
	{
		if (graphContext.TryResolveObjectArray(effectInputName, typeof(Effect), out object?[]? resolvedEffectArray))
		{
			var resolvedEffects = new List<Effect>(resolvedEffectArray.Length);

			for (int i = 0; i < resolvedEffectArray.Length; i++)
			{
				if (resolvedEffectArray[i] is Effect effect)
				{
					resolvedEffects.Add(effect);
				}
			}

			effects = resolvedEffects;
			return resolvedEffects.Count > 0;
		}

		if (graphContext.TryResolveObject(effectInputName, typeof(Effect), out object? resolvedEffect)
			&& resolvedEffect is Effect singleEffect)
		{
			effects = [singleEffect];
			return true;
		}

		effects = [];
		return false;
	}

	private static EffectApplicationContext?[]? ResolveContextData(
		GraphContext graphContext,
		StringKey contextDataInputName,
		IReadOnlyList<IForgeEntity?> entities)
	{
		if (contextDataInputName == StringKey.Empty)
		{
			return null;
		}

		var contexts = new EffectApplicationContext?[entities.Count];

		for (int i = 0; i < contexts.Length; i++)
		{
			if (entities[i] is not { } entity)
			{
				continue;
			}

			graphContext.PushElement(new ElementFrame(entity, typeof(IForgeEntity), i));

			try
			{
				graphContext.TryResolveObject(
					contextDataInputName,
					typeof(EffectApplicationContext),
					out object? resolved);
				contexts[i] = resolved as EffectApplicationContext;
			}
			finally
			{
				graphContext.PopElement();
			}
		}

		return contexts;
	}

	private static bool TryResolveEntities(
		GraphContext graphContext,
		StringKey entityInputName,
		out IReadOnlyList<IForgeEntity?> entities)
	{
		if (graphContext.TryResolveObjectArray(
			entityInputName,
			typeof(IForgeEntity),
			out object?[]? resolvedEntityArray))
		{
			// An empty entry keeps its place, so the element index of the targets after it matches the source array.
			entities = Array.ConvertAll(resolvedEntityArray, entity => entity as IForgeEntity);
			return entities.Count > 0;
		}

		if (graphContext.TryResolveObject(entityInputName, typeof(IForgeEntity), out object? resolvedEntity)
			&& resolvedEntity is IForgeEntity singleEntity)
		{
			entities = [singleEntity];
			return true;
		}

		entities = [];
		return false;
	}
}
