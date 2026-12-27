// Copyright © Gamesmiths Guild.

using Gamesmiths.Forge.Attributes;

namespace Gamesmiths.Forge.Effects.Magnitudes;

internal static class AttributeCalculationTypeExtensions
{
	// Where a calculation is in what ReadAll reads: the one per channel is last, once for each.
	internal static int IndexInAll(this AttributeCalculationType attributeCalculationType, int finalChannel)
	{
		return attributeCalculationType == AttributeCalculationType.MagnitudeEvaluatedUpToChannel
			? (int)attributeCalculationType + finalChannel
			: (int)attributeCalculationType;
	}

	// Reads every calculation of the attribute, over the values of a former read when they fit.
	internal static int[] ReadAll(EntityAttribute attribute, int[]? former)
	{
		int count = (int)AttributeCalculationType.MagnitudeEvaluatedUpToChannel + attribute.ChannelCount + 1;
		int[] values = former?.Length == count ? former : new int[count];

		for (int i = 0; i < values.Length; i++)
		{
			int channel = Math.Max(0, i - (int)AttributeCalculationType.MagnitudeEvaluatedUpToChannel);
			values[i] = ((AttributeCalculationType)(i - channel)).ResolveValue(attribute, channel);
		}

		return values;
	}

	internal static int ResolveValue(
		this AttributeCalculationType attributeCalculationType,
		EntityAttribute attribute,
		int finalChannel = 0)
	{
		return attributeCalculationType switch
		{
			AttributeCalculationType.CurrentValue => attribute.CurrentValue,
			AttributeCalculationType.BaseValue => attribute.BaseValue,
			AttributeCalculationType.Modifier => attribute.Modifier,
			AttributeCalculationType.Overflow => attribute.Overflow,
			AttributeCalculationType.ValidModifier => attribute.ValidModifier,
			AttributeCalculationType.Min => attribute.Min,
			AttributeCalculationType.Max => attribute.Max,
			AttributeCalculationType.MagnitudeEvaluatedUpToChannel =>
				(int)attribute.CalculateMagnitudeUpToChannel(finalChannel),
			_ => throw new ArgumentOutOfRangeException(
				nameof(attributeCalculationType),
				attributeCalculationType,
				$"Unsupported {nameof(AttributeCalculationType)} value."),
		};
	}
}
