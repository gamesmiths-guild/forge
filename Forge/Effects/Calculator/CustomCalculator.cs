// Copyright © Gamesmiths Guild.

using Gamesmiths.Forge.Attributes;
using Gamesmiths.Forge.Core;
using Gamesmiths.Forge.Effects.Magnitudes;
using Gamesmiths.Forge.Effects.Modifiers;

namespace Gamesmiths.Forge.Effects.Calculator;

/// <summary>
/// Abstract class for implementing custom logic for calculating attribute modifiers.
/// </summary>
public abstract class CustomCalculator
{
	/// <summary>
	/// Gets a list of the relevant attributes to be captured and used by this calculator.
	/// </summary>
	public List<AttributeCaptureDefinition> AttributesToCapture { get; } = [];

	/// <summary>
	/// Gets a dictionary of custom cue parameters.
	/// </summary>
	public Dictionary<StringKey, object> CustomCueParameters { get; } = [];

	/// <summary>
	/// Captures the current value of a given <see cref="AttributeCaptureDefinition"/>.
	/// </summary>
	/// <param name="capturedAttribute">Definition for the attribute to be captured.</param>
	/// <param name="effect">The effect which makes use of this custom calculator.</param>
	/// <param name="target">The target of the effect.</param>
	/// <param name="effectEvaluatedData">The evaluated data for the effect.</param>
	/// <param name="calculationType">Which type of calculation to use to capture the magnitude.</param>
	/// <param name="finalChannel">In case <paramref name="calculationType"/> ==
	/// <see cref="AttributeCalculationType.MagnitudeEvaluatedUpToChannel"/> a final channel for the calculation
	/// must be provided.</param>
	/// <returns>The current total value of the captured attribute.</returns>
	protected static int CaptureAttributeMagnitude(
		AttributeCaptureDefinition capturedAttribute,
		Effect effect,
		IForgeEntity? target,
		EffectEvaluatedData? effectEvaluatedData,
		AttributeCalculationType calculationType = AttributeCalculationType.CurrentValue,
		int finalChannel = 0)
	{
		int capturedValue = effect.ReadAttribute(
			capturedAttribute,
			calculationType,
			finalChannel,
			target,
			effectEvaluatedData);

		return capturedValue + GetPendingModifierContribution(
			capturedAttribute.Attribute,
			capturedValue,
			capturedAttribute.Source.Resolve(target, effect.Ownership),
			effectEvaluatedData);
	}

	private static int GetPendingModifierContribution(
		StringKey attribute,
		int currentValue,
		IForgeEntity? captureTarget,
		EffectEvaluatedData? effectEvaluatedData)
	{
		if (captureTarget?.Attributes.ContainsAttribute(attribute) != true
			|| effectEvaluatedData?.ModifiersEvaluatedData is null)
		{
			return 0;
		}

		Dictionary<int, PendingChannelModifiers>? pendingFlatBonusByChannel = null;
		Dictionary<int, PendingChannelModifiers>? pendingPercentBonusByChannel = null;
		Dictionary<int, AttributeOverride>? pendingOverrideByChannel = null;

		foreach (ModifierEvaluatedData modifier in effectEvaluatedData.ModifiersEvaluatedData)
		{
			if (modifier.Attribute.Key != attribute)
			{
				continue;
			}

			switch (modifier.ModifierOperation)
			{
				case ModifierOperation.FlatBonus:
					pendingFlatBonusByChannel ??= [];
					pendingFlatBonusByChannel.TryGetValue(modifier.Channel, out PendingChannelModifiers flatValue);
					pendingFlatBonusByChannel[modifier.Channel] =
						flatValue.Add((int)modifier.Magnitude, modifier.AggregationMode);
					break;

				case ModifierOperation.PercentBonus:
					pendingPercentBonusByChannel ??= [];
					pendingPercentBonusByChannel.TryGetValue(
						modifier.Channel,
						out PendingChannelModifiers percentValue);
					pendingPercentBonusByChannel[modifier.Channel] =
						percentValue.Add(Math.Round(modifier.Magnitude, 6), modifier.AggregationMode);
					break;

				case ModifierOperation.Override:
					pendingOverrideByChannel ??= [];
					pendingOverrideByChannel[modifier.Channel] = modifier.AttributeOverride!.Value;
					break;
			}
		}

		if (pendingFlatBonusByChannel is null &&
			pendingPercentBonusByChannel is null &&
			pendingOverrideByChannel is null)
		{
			return 0;
		}

		EntityAttribute entityAttribute = captureTarget.Attributes[attribute];
		int newValue = (int)entityAttribute.CalculateValueWithPendingModifiers(
			pendingFlatBonusByChannel,
			pendingPercentBonusByChannel,
			pendingOverrideByChannel);

		return newValue - currentValue;
	}
}
