// Copyright © Gamesmiths Guild.

using Gamesmiths.Forge.Core;

namespace Gamesmiths.Forge.Effects.Magnitudes;

/// <summary>
/// An attribute based float is a magnitude value that's associates an attribute from an entity. It's used in the
/// general form of:
/// <code>
/// finalValue = (coefficient * (attributeMagnitude + preMultiply)) + postMultiply;
/// </code>
/// considering some other minor configurations.
/// <para>The captured attribute can also be a snapshot at the moment of creation or updated whenever the target
/// attribute updates its value.</para>
/// </summary>
/// <param name="BackingAttribute">Information about which and attribute should be captured and how.</param>
/// <param name="AttributeCalculationType">How the magnitude is going to be extracted from the given attribute.</param>
/// <param name="Coefficient">Value to be multiplied with the calculated magnitude.</param>
/// <param name="PreMultiplyAdditiveValue">Value to be added to the magnitude before multiplying the coefficient.
/// </param>
/// <param name="PostMultiplyAdditiveValue">Value to be added to the magnitude after multiplying the coefficient.
/// </param>
/// <param name="FinalChannel">In case <paramref name="AttributeCalculationType"/> ==
/// <see cref="AttributeCalculationType.MagnitudeEvaluatedUpToChannel"/> a final channel for the calculation
/// must be provided.</param>
/// <param name="LookupCurve">If provided, the final evaluated magnitude will be used as a lookup into this curve.
/// </param>
public readonly record struct AttributeBasedFloat(
	AttributeCaptureDefinition BackingAttribute,
	AttributeCalculationType AttributeCalculationType,
	ScalableFloat Coefficient,
	ScalableFloat PreMultiplyAdditiveValue,
	ScalableFloat PostMultiplyAdditiveValue,
	int FinalChannel = 0,
	ICurve? LookupCurve = null)
{
	internal readonly float CalculateMagnitude(
		Effect effect,
		IForgeEntity target,
		int level,
		EffectEvaluatedData? effectEvaluatedData)
	{
		float magnitude = effect.ReadAttribute(
			BackingAttribute,
			AttributeCalculationType,
			FinalChannel,
			target,
			effectEvaluatedData);

		float finalMagnitude = (Coefficient.GetValue(level) * (PreMultiplyAdditiveValue.GetValue(level) + magnitude))
			+ PostMultiplyAdditiveValue.GetValue(level);

		if (LookupCurve is not null)
		{
			finalMagnitude = LookupCurve.Evaluate(finalMagnitude);
		}

		return finalMagnitude;
	}
}
