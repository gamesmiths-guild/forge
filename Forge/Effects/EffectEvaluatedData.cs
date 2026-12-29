// Copyright © Gamesmiths Guild.

using System.Diagnostics.CodeAnalysis;
using Gamesmiths.Forge.Attributes;
using Gamesmiths.Forge.Core;
using Gamesmiths.Forge.Effects.Calculator;
using Gamesmiths.Forge.Effects.Duration;
using Gamesmiths.Forge.Effects.Magnitudes;
using Gamesmiths.Forge.Effects.Modifiers;
using Gamesmiths.Forge.Effects.Periodic;
using Gamesmiths.Forge.Effects.Stacking;
using Gamesmiths.Forge.Networking.Replication;
using Gamesmiths.Forge.Tags;

namespace Gamesmiths.Forge.Effects;

/// <summary>
/// Represents the precomputed data for a effect that has been applied.
/// </summary>
/// <remarks>
/// Optimizes performance by avoiding repeated complex calculations and serves as data for event arguments.
/// </remarks>
public sealed class EffectEvaluatedData
{
	private const string InvalidPeriodicDataException = "Evaluated period must be greater than zero. A non-positive" +
		" value would cause the effect to loop indefinitely.";

	/// <summary>
	/// Gets the effect for this evaluated data.
	/// </summary>
	public Effect Effect { get; private set; }

	/// <summary>
	/// Gets the target used for the evaluation of this effect.
	/// </summary>
	public IForgeEntity Target { get; }

	/// <summary>
	/// Gets the stack count of the effect at the moment of the evaluation.
	/// </summary>
	public int Stack { get; private set; }

	/// <summary>
	/// Gets the level of the effect at the moment of the evaluation.
	/// </summary>
	public int Level { get; private set; }

	/// <summary>
	/// Gets the duration of the effect at the moment of the evaluation.
	/// </summary>
	public float Duration { get; private set; }

	/// <summary>
	/// Gets the period of the effect at the moment of the evaluation.
	/// </summary>
	public float Period { get; private set; }

	/// <summary>
	/// Gets the evaluated data for the modifiers of the effect.
	/// </summary>
	public ModifierEvaluatedData[] ModifiersEvaluatedData { get; private set; }

	/// <summary>
	/// Gets an array of the attributes to be captured by an active effect.
	/// </summary>
	/// <remarks>
	/// Unlike <see cref="ModifiersEvaluatedData"/> this is deliberately not recomputed by a re-evaluation: it is the
	/// subscription list, and the active effect's handlers are attached to exactly these instances. It only changes
	/// when the target's attribute set membership does, through <see cref="RefreshAttributesToCapture"/>.
	/// </remarks>
	public EntityAttribute[] AttributesToCapture { get; private set; }

	/// <summary>
	/// Gets an array of custom cue parameters.
	/// </summary>
	public Dictionary<StringKey, object>? CustomCueParameters { get; private set; }

	/// <summary>
	/// Gets the context data the effect was applied with, without its type, or <see langword="null"/> when it was
	/// applied without any. <see cref="TryGetContextData{TData}(out TData)"/> reads it typed.
	/// </summary>
	public object? UntypedContextData => ApplicationContext?.UntypedData;

	/// <summary>
	/// Gets the number of regular (non-custom-execution) modifiers in <see cref="ModifiersEvaluatedData"/>.
	/// </summary>
	internal int ModifierCount { get; private set; }

	internal EffectApplicationContext? ApplicationContext { get; private set; }

	internal Dictionary<AttributeSnapshotKey, int> SnapshotAttributes { get; private set; } = [];

	internal Dictionary<Tag, float> SnapshotSetByCallers { get; private set; } = [];

	/// <summary>
	/// Initializes a new instance of the <see cref="EffectEvaluatedData"/> class.
	/// </summary>
	/// <param name="effect">The target effect of this evaluated data.</param>
	/// <param name="target">The target of this evaluated data.</param>
	/// <param name="stack">The stack for this evaluated data.</param>
	/// <param name="level">The level for this evaluated data.</param>
	/// <param name="applicationContext">Optional custom context data for this effect application.</param>
	public EffectEvaluatedData(
		Effect effect,
		IForgeEntity target,
		int stack = 1,
		int? level = null,
		EffectApplicationContext? applicationContext = null)
	{
		Effect = effect;
		Target = target;
		Stack = stack;
		Level = level ?? effect.Level;
		ApplicationContext = applicationContext;

		if (effect.TakenIn is ServerEffect server)
		{
			KeepSetByCallers(server.KeptSetByCallers);
			KeepAttributes(server.KeptAttributes, []);
		}

		Duration = EvaluateDuration(effect.EffectData.DurationData);
		Period = EvaluatePeriod(effect.EffectData.PeriodicData);
		ModifiersEvaluatedData = EvaluateModifiers();

		CustomCueParameters = EvaluateCustomCueParameters();

		if (effect.EffectData.DurationData.DurationType == DurationType.Instant)
		{
			AttributesToCapture = [];
			return;
		}

		AttributesToCapture = EvaluateAttributesToCapture();
	}

	// What a client's mirror of an active effect holds: what the server evaluated. Nothing evaluates here, since what
	// an evaluation reads may not be on this machine, and a mirror's period only follows its level.
	internal EffectEvaluatedData(
		Effect effect,
		IForgeEntity target,
		int stack,
		int level,
		float duration,
		EffectApplicationContext? applicationContext)
	{
		Effect = effect;
		Target = target;
		ApplicationContext = applicationContext;
		ModifiersEvaluatedData = [];
		AttributesToCapture = [];
		SetMirrored(stack, level, duration);
	}

	/// <summary>
	/// Gets the application context data as a specific type, if available.
	/// </summary>
	/// <typeparam name="TData">The expected data type.</typeparam>
	/// <param name="data">The extracted data, if successful.</param>
	/// <returns><see langword="true"/> if the context contains data of the expected type.</returns>
	public bool TryGetContextData<TData>([NotNullWhen(true)] out TData? data)
	{
		if (ApplicationContext is EffectApplicationContext<TData> typedContext)
		{
			data = typedContext.Data;
			Validation.Assert(
				data is not null,
				"EffectApplicationContext data should never be null for a successfully typed context.");
			return true;
		}

		data = default;
		return false;
	}

	// Whether the values have the very same one for the tag.
	internal static bool Has(Dictionary<Tag, float> values, KeyValuePair<Tag, float> setByCaller)
	{
		return values.TryGetValue(setByCaller.Key, out float value)
			&& BitConverter.SingleToInt32Bits(value) == BitConverter.SingleToInt32Bits(setByCaller.Value);
	}

	// The attributes an effect takes a snapshot of, as the server and its clients number them.
	internal static AttributeCaptureDefinition[] SnapshotCaptures(EffectData effectData)
	{
		IEnumerable<ModifierMagnitude> magnitudes = effectData.Modifiers.Select(x => x.Magnitude);

		if (effectData.DurationData.DurationMagnitude is ModifierMagnitude duration)
		{
			magnitudes = magnitudes.Prepend(duration);
		}

		return
		[
			.. magnitudes.SelectMany(Captures)
				.Concat(effectData.CustomExecutions.SelectMany(x => x.AttributesToCapture))
				.Where(x => x.Snapshot)
				.Distinct(),
		];

		static IEnumerable<AttributeCaptureDefinition> Captures(ModifierMagnitude magnitude)
		{
			if (magnitude.AttributeBasedFloat is AttributeBasedFloat attributeBased)
			{
				return [attributeBased.BackingAttribute];
			}

			return magnitude.CustomCalculationBasedFloat?.MagnitudeCalculatorClass.AttributesToCapture ?? [];
		}
	}

	// The level is the application's own, which its effect's can differ from: it stays unless another is given. Another
	// owner's effect takes snapshots of its own.
	internal void ReEvaluate(Effect effect, int stack = 1, int? level = null)
	{
		if (effect != Effect)
		{
			SnapshotAttributes = [];
			SnapshotSetByCallers = [];
		}

		Effect = effect;
		Stack = stack;
		Level = level ?? Level;
		ModifiersEvaluatedData = [];

		Duration = EvaluateDuration(effect.EffectData.DurationData);
		Period = EvaluatePeriod(effect.EffectData.PeriodicData);
		ModifiersEvaluatedData = EvaluateModifiers();

		CustomCueParameters = EvaluateCustomCueParameters();
	}

	// Keeps the values the server's application does: the given ones, and its effect's for the others. Returns whether
	// that changed any.
	internal bool KeepSetByCallers(KeyValuePair<Tag, float>[] kept)
	{
		var values = new Dictionary<Tag, float>(kept);

		foreach (KeyValuePair<Tag, float> current in SnapshotSetByCallers)
		{
			if (Effect.DataTag.TryGetValue(current.Key, out float value))
			{
				values.TryAdd(current.Key, value);
			}
		}

		bool changed = values.Count != SnapshotSetByCallers.Count
			|| values.Any(x => !Has(SnapshotSetByCallers, x));
		SnapshotSetByCallers = values;
		return changed;
	}

	// Keeps the attributes' values the server's application does, and no other of the captures the server tells of.
	// Returns whether that changed any.
	internal bool KeepAttributes(
		KeyValuePair<AttributeSnapshotKey, int>[] kept,
		AttributeCaptureDefinition[] captures)
	{
		bool changed = false;

		foreach (AttributeSnapshotKey key in SnapshotAttributes.Keys)
		{
			if (captures.Contains(key.Capture) && !kept.Any(x => x.Key.Equals(key)))
			{
				SnapshotAttributes.Remove(key);
				changed = true;
			}
		}

		foreach (KeyValuePair<AttributeSnapshotKey, int> value in kept)
		{
			changed |= !SnapshotAttributes.TryGetValue(value.Key, out int current) || current != value.Value;
			SnapshotAttributes[value.Key] = value.Value;
		}

		return changed;
	}

	// Has what the server's was applied with, which can be nothing. Returns whether that changed any.
	internal bool KeepContext(EffectApplicationContext? kept)
	{
		if (kept?.GetType() == ApplicationContext?.GetType()
			&& Equals(kept?.UntypedData, ApplicationContext?.UntypedData))
		{
			return false;
		}

		ApplicationContext = kept;
		return true;
	}

	// Whether the application kept what the attribute was, so it needs no entity to read it from.
	internal bool HasKept(AttributeCaptureDefinition capture)
	{
		return capture.Snapshot
			&& SnapshotAttributes.Keys.Any(x => x.Attribute == capture.Attribute && x.Source == capture.Source);
	}

	// Has what's evaluated from here on read the level the effect went to.
	internal void FollowLevel(int level)
	{
		Level = level;
	}

	internal void SetMirrored(int stack, int level, float duration)
	{
		Stack = stack;
		Level = level;
		Duration = duration;
		Period = Effect.EffectData.PeriodicData?.Period.GetValue(level) ?? 1;
	}

	internal void RefreshCustomCueParameters()
	{
		CustomCueParameters = EvaluateCustomCueParameters();
	}

	// A copy for an entity snapshot, with snapshot caches of its own. The arrays are shared, since an evaluation
	// replaces them rather than changing them.
	internal EffectEvaluatedData Copy()
	{
		var copy = (EffectEvaluatedData)MemberwiseClone();
		copy.SnapshotAttributes = new Dictionary<AttributeSnapshotKey, int>(SnapshotAttributes);
		copy.SnapshotSetByCallers = new Dictionary<Tag, float>(SnapshotSetByCallers);
		return copy;
	}

	// Puts the evaluation a copy holds back into this object, which the effect's cues are applied for and handlers know
	// the effect by.
	internal void RestoreSnapshot(EffectEvaluatedData snapshot)
	{
		Effect = snapshot.Effect;
		Stack = snapshot.Stack;
		Level = snapshot.Level;
		Duration = snapshot.Duration;
		Period = snapshot.Period;
		ModifiersEvaluatedData = snapshot.ModifiersEvaluatedData;
		AttributesToCapture = snapshot.AttributesToCapture;
		CustomCueParameters = snapshot.CustomCueParameters;
		ModifierCount = snapshot.ModifierCount;
		SnapshotAttributes = new Dictionary<AttributeSnapshotKey, int>(snapshot.SnapshotAttributes);
		SnapshotSetByCallers = new Dictionary<Tag, float>(snapshot.SnapshotSetByCallers);
		ApplicationContext = snapshot.ApplicationContext;
	}

	// Goes on with another effect that has the same level, values and ownership, so nothing changes.
	internal void HandTo(Effect effect)
	{
		Effect = effect;
	}

	internal HashSet<AttributeCaptureSource> CollectLiveCaptureSources()
	{
		var sources = new HashSet<AttributeCaptureSource>();

		if (Effect.EffectData.DurationData.DurationType == DurationType.Instant)
		{
			return sources;
		}

		foreach (ModifierMagnitude modifierMagnitude in Effect.EffectData.Modifiers.Select(x => x.Magnitude))
		{
			CollectLiveCaptureSources(modifierMagnitude, sources);
		}

		if (Effect.EffectData.DurationData.DurationType == DurationType.HasDuration
			&& Effect.EffectData.DurationData.DurationMagnitude.HasValue)
		{
			CollectLiveCaptureSources(Effect.EffectData.DurationData.DurationMagnitude.Value, sources);
		}

		foreach (CustomExecution execution in Effect.EffectData.CustomExecutions)
		{
			foreach (AttributeCaptureDefinition attributeCaptureDefinition in execution.AttributesToCapture)
			{
				if (!attributeCaptureDefinition.Snapshot)
				{
					sources.Add(attributeCaptureDefinition.Source);
				}
			}
		}

		return sources;
	}

	internal void RefreshAttributesToCapture()
	{
		AttributesToCapture = Effect.EffectData.DurationData.DurationType == DurationType.Instant
			? []
			: EvaluateAttributesToCapture();
	}

	internal float EvaluateDuration(DurationData durationData)
	{
		if (!durationData.DurationMagnitude.HasValue)
		{
			return 0;
		}

		return durationData.DurationMagnitude.Value.GetMagnitude(Effect, Target, Level, this);
	}

	private static void CollectLiveCaptureSources(
		ModifierMagnitude modifierMagnitude,
		HashSet<AttributeCaptureSource> sources)
	{
		if (modifierMagnitude.MagnitudeCalculationType == MagnitudeCalculationType.AttributeBased
			&& modifierMagnitude.AttributeBasedFloat.HasValue
			&& !modifierMagnitude.AttributeBasedFloat.Value.BackingAttribute.Snapshot)
		{
			sources.Add(modifierMagnitude.AttributeBasedFloat.Value.BackingAttribute.Source);
			return;
		}

		if (modifierMagnitude.MagnitudeCalculationType != MagnitudeCalculationType.CustomCalculatorClass
			|| !modifierMagnitude.CustomCalculationBasedFloat.HasValue)
		{
			return;
		}

		foreach (AttributeCaptureDefinition attributeCaptureDefinition in
			modifierMagnitude.CustomCalculationBasedFloat.Value.MagnitudeCalculatorClass.AttributesToCapture)
		{
			if (!attributeCaptureDefinition.Snapshot)
			{
				sources.Add(attributeCaptureDefinition.Source);
			}
		}
	}

	private float EvaluatePeriod(PeriodicData? periodicData)
	{
		if (!periodicData.HasValue)
		{
			return 1;
		}

		float evaluatedDuration = periodicData.Value.Period.GetValue(Level);

		if (evaluatedDuration <= 0)
		{
			throw new ArgumentOutOfRangeException(nameof(periodicData), InvalidPeriodicDataException);
		}

		return evaluatedDuration;
	}

	private ModifierEvaluatedData[] EvaluateModifiers()
	{
		var modifiersEvaluatedData = new List<ModifierEvaluatedData>(Effect.EffectData.Modifiers.Length);

		foreach (Modifier modifier in Effect.EffectData.Modifiers)
		{
			// Ignore modifiers for attributes not present in the target.
			if (!Target.Attributes.ContainsAttribute(modifier.Attribute))
			{
				continue;
			}

			float baseMagnitude = modifier.Magnitude.GetMagnitude(Effect, Target, Level, this);
			float finalMagnitude = ApplyStackPolicy(baseMagnitude);

			modifiersEvaluatedData.Add(
				new ModifierEvaluatedData(
					Target.Attributes[modifier.Attribute],
					modifier.Operation,
					finalMagnitude,
					modifier.Channel,
					modifier.AggregationMode));
		}

		ModifierCount = modifiersEvaluatedData.Count;

		if (Effect.EffectData.CustomExecutions.Length == 0)
		{
			return [.. modifiersEvaluatedData];
		}

		// For effects that are executed (instant or periodic), custom executions are evaluated fresh at execution time
		// in Effect.Execute(). Only pre-evaluate them here for non-periodic duration effects that apply modifiers
		// directly.
		if (Effect.EffectData.DurationData.DurationType == DurationType.Instant
			|| Effect.EffectData.PeriodicData.HasValue)
		{
			return [.. modifiersEvaluatedData];
		}

		ModifiersEvaluatedData = [.. modifiersEvaluatedData];

		foreach (CustomExecution execution in Effect.EffectData.CustomExecutions)
		{
			if (CustomExecution.ExecutionHasInvalidAttributeCaptures(execution, Effect, Target, this))
			{
				continue;
			}

			modifiersEvaluatedData.AddRange(execution.EvaluateExecution(Effect, Target, this));
		}

		return [.. modifiersEvaluatedData];
	}

	private EntityAttribute[] EvaluateAttributesToCapture()
	{
		var attributesToCapture = new List<EntityAttribute>();

		foreach (ModifierMagnitude modifierMagnitude in Effect.EffectData.Modifiers.Select(x => x.Magnitude))
		{
			if (!IsModifierSnapshot(modifierMagnitude))
			{
				attributesToCapture.AddRange(CaptureModifierBackingAttribute(modifierMagnitude));
			}
		}

		if (Effect.EffectData.DurationData.DurationType == DurationType.HasDuration
			&& Effect.EffectData.DurationData.DurationMagnitude.HasValue)
		{
			attributesToCapture.AddRange(
				CaptureModifierBackingAttribute(Effect.EffectData.DurationData.DurationMagnitude.Value));
		}

		foreach (CustomExecution execution in Effect.EffectData.CustomExecutions)
		{
			foreach (AttributeCaptureDefinition attributeCaptureDefinition in execution.AttributesToCapture)
			{
				if (!attributeCaptureDefinition.Snapshot)
				{
					IForgeEntity? attributeSource =
						attributeCaptureDefinition.Source.Resolve(Target, Effect.Ownership);

					if (!attributeCaptureDefinition.TryGetAttribute(
							attributeSource,
							out EntityAttribute? attributeToCapture))
					{
						continue;
					}

					attributesToCapture.Add(attributeToCapture);
				}
			}
		}

		return [.. attributesToCapture];
	}

	private float ApplyStackPolicy(float baseMagnitude)
	{
		int stackMultiplier = Stack;
		if (Effect.EffectData.StackingData.HasValue &&
			Effect.EffectData.StackingData.Value.MagnitudePolicy == StackMagnitudePolicy.DontStack)
		{
			stackMultiplier = 1;
		}

		return baseMagnitude * stackMultiplier;
	}

	private bool IsModifierSnapshot(ModifierMagnitude modifierMagnitude)
	{
		if (Effect.EffectData.DurationData.DurationType == DurationType.Instant)
		{
			return true;
		}

		if (modifierMagnitude.MagnitudeCalculationType == MagnitudeCalculationType.CustomCalculatorClass)
		{
			Validation.Assert(
				modifierMagnitude.CustomCalculationBasedFloat.HasValue,
				"CustomCalculationBasedFloat should always have a value at this point.");

			List<AttributeCaptureDefinition> attributesToCapture =
				modifierMagnitude.CustomCalculationBasedFloat.Value.MagnitudeCalculatorClass.AttributesToCapture;
			return attributesToCapture.TrueForAll(x => x.Snapshot);
		}

		if (modifierMagnitude.MagnitudeCalculationType != MagnitudeCalculationType.AttributeBased)
		{
			return true;
		}

		Validation.Assert(
			modifierMagnitude.AttributeBasedFloat.HasValue,
			"AttributeBasedFloat should always have a value at this point.");

		return modifierMagnitude.AttributeBasedFloat.Value.BackingAttribute.Snapshot;
	}

	private EntityAttribute[] CaptureModifierBackingAttribute(ModifierMagnitude modifierMagnitude)
	{
		if (Effect.EffectData.DurationData.DurationType == DurationType.Instant)
		{
			return [];
		}

		if (modifierMagnitude.MagnitudeCalculationType == MagnitudeCalculationType.AttributeBased)
		{
			Validation.Assert(
				modifierMagnitude.AttributeBasedFloat.HasValue,
				"AttributeBasedFloat should always have a value at this point.");

			if (TryGetBackingAttribute(
				modifierMagnitude.AttributeBasedFloat.Value.BackingAttribute,
				out EntityAttribute? backingAttribute))
			{
				return [backingAttribute];
			}

			return [];
		}

		if (modifierMagnitude.MagnitudeCalculationType == MagnitudeCalculationType.CustomCalculatorClass)
		{
			Validation.Assert(
				modifierMagnitude.CustomCalculationBasedFloat.HasValue,
				"CustomCalculationBasedFloat should always have a value at this point.");

			var attributeList = new List<EntityAttribute>();

			foreach (AttributeCaptureDefinition attributeSource in
				modifierMagnitude.CustomCalculationBasedFloat.Value.MagnitudeCalculatorClass.AttributesToCapture)
			{
				if (TryGetBackingAttribute(attributeSource, out EntityAttribute? backingAttribute))
				{
					attributeList.Add(backingAttribute);
				}
			}

			return [.. attributeList];
		}

		return [];
	}

	private bool TryGetBackingAttribute(
		AttributeCaptureDefinition attributeSource,
		[NotNullWhen(true)] out EntityAttribute? backingAttribute)
	{
		backingAttribute = null;

		if (attributeSource.Snapshot)
		{
			return false;
		}

		return attributeSource.TryGetAttribute(
			attributeSource.Source.Resolve(Target, Effect.Ownership),
			out backingAttribute);
	}

	private Dictionary<StringKey, object>? EvaluateCustomCueParameters()
	{
		var customParameters = new Dictionary<StringKey, object>();

		foreach (Modifier modifier in Effect.EffectData.Modifiers)
		{
			// Ignore modifiers for attributes not present in the target.
			if (!Target.Attributes.ContainsAttribute(modifier.Attribute))
			{
				continue;
			}

			if (modifier.Magnitude.MagnitudeCalculationType != MagnitudeCalculationType.CustomCalculatorClass)
			{
				continue;
			}

			Validation.Assert(
				modifier.Magnitude.CustomCalculationBasedFloat.HasValue,
				"If modifier is set to CustomCalculatorClass, this should never be null.");

			customParameters = customParameters.Union(
				modifier.Magnitude.CustomCalculationBasedFloat.Value.MagnitudeCalculatorClass.CustomCueParameters)
				.ToDictionary(x => x.Key, x => x.Value);
		}

		foreach (CustomExecution execution in Effect.EffectData.CustomExecutions)
		{
			if (CustomExecution.ExecutionHasInvalidAttributeCaptures(execution, Effect, Target, this))
			{
				continue;
			}

			customParameters = customParameters
				.Union(execution.CustomCueParameters)
				.ToDictionary(x => x.Key, x => x.Value);
		}

		return customParameters.Count == 0 ? null : customParameters;
	}
}
