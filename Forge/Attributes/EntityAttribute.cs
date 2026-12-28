// Copyright © Gamesmiths Guild.

using Gamesmiths.Forge.Core;
using Gamesmiths.Forge.Effects.Modifiers;

namespace Gamesmiths.Forge.Attributes;

/// <summary>
/// Represents a numeric property or characteristic of a gameplay object. Attributes can be used to model  a wide
/// variety of values such as health, strength, ammunition, resources, position, scale, bonuses, or any other measurable
/// aspect.
/// </summary>
public sealed class EntityAttribute
{
	private readonly ChannelData[] _channels;

	private readonly LinkedList<AttributeOverride> _attributeOverrides = [];

	// On the client predicting the entity: what the server's value has beyond what the entity's effects make it here,
	// as from an effect the client doesn't hear of.
	private long _serverDifference;

	/// <summary>
	/// Event triggered when this Attribute receives any changes in its <see cref="CurrentValue"/>.
	/// </summary>
	/// <remarks>
	/// <para>Some modifiers might not trigger this event in cases where the Attribute might be clamped by
	/// <see cref="Min"/> or <see cref="Max"/> values.</para>
	/// <para>And it may even trigger in case changes in the <see cref="Min"/> or <see cref="Max"/> values cause the
	/// <see cref="CurrentValue"/> to update.</para>
	/// </remarks>
	public event Action<EntityAttribute, int>? OnValueChanged;

	/// <summary>
	/// Gets the unique key identifying this attribute.
	/// </summary>
	public StringKey Key { get; internal set; }

	/// <summary>
	/// Gets the base value for this attribute.
	/// </summary>
	public int BaseValue { get; private set; }

	/// <summary>
	/// Gets the real total value for this attribute. It's always going to respect the <see cref="Min"/> and
	/// <see cref="Max"/> values regardless of the modifiers applied on it.
	/// </summary>
	public int CurrentValue { get; private set; }

	/// <summary>
	/// Gets the max value for this attribute.
	/// </summary>
	public int Max { get; private set; }

	/// <summary>
	/// Gets the min value for this attribute.
	/// </summary>
	public int Min { get; private set; }

	/// <summary>
	/// Gets the total modifier value kept so we can make Status Effect application concise.
	/// </summary>
	/// <remarks>
	/// Use <see cref="CurrentValue"/> to get the actual final value for the Attribute. This value could be clamped by
	/// <see cref="Min"/> and <see cref="Max"/> values.
	/// </remarks>
	public int Modifier { get; private set; }

	/// <summary>
	/// Gets the value overflown by the modifier bellow or above the <see cref="Min"/> and <see cref="Max"/> values.
	/// </summary>
	/// <remarks>
	/// Positive in case it's overflowing above <see cref="Max"/> and negative if it's overflowing bellow
	/// <see cref="Min"/>.
	/// </remarks>
	public int Overflow { get; private set; }

	/// <summary>
	/// Gets the adjusted modifier value that is not overflowing the <see cref="Min"/> and <see cref="Max"/> values.
	/// </summary>
	public int ValidModifier => Modifier - Overflow;

	/// <summary>
	/// Gets how many decimal places this attribute's stored integers stand for when they are shown to a player. Zero,
	/// the default, means the stored value is already the presented one.
	/// </summary>
	/// <remarks>
	/// <para>
	/// This is a <b>presentation-only</b> annotation: the simulation stores, modifies and compares raw integers no
	/// matter what it is set to. Declaring two decimal places on a speed attribute holding <c>475</c> does not make the
	/// attribute fractional — it records that <c>475</c> is meant to read as <c>4.75</c>, so UI, tooltips and logs stop
	/// having to know the convention.
	/// </para>
	/// <para>
	/// A modifier is written in the same raw units as the attribute, so a <c>FlatBonus</c> of <c>+50</c> on that speed
	/// attribute is a bonus of <c>0.5</c>. Percentage modifiers are unaffected by the scale.
	/// </para>
	/// </remarks>
	public int DecimalPlaces { get; }

	/// <summary>
	/// Gets the factor between a stored value and the value it presents as, which is 10 raised to
	/// <see cref="DecimalPlaces"/>. It is 1 when the attribute declares no decimal places.
	/// </summary>
	public int DisplayScale { get; }

	/// <summary>
	/// Gets <see cref="CurrentValue"/> converted to display units.
	/// </summary>
	/// <remarks>
	/// For presentation only. Never feed this back into the simulation: use <see cref="CurrentValue"/> there.
	/// </remarks>
	public float DisplayValue => ToDisplayValue(CurrentValue);

	internal int PendingValueChange { get; private set; }

	internal int ChannelCount => _channels.Length;

	/// <summary>
	/// Gets or sets the entity's attribute container this attribute is attached to, which tallies its changes per
	/// operation; <see langword="null"/> while it belongs to no entity.
	/// </summary>
	internal EntityAttributes? Container { get; set; }

	internal EntityAttribute(
		StringKey key,
		int defaultValue,
		int minValue,
		int maxValue,
		int channels,
		int decimalPlaces)
	{
		Key = key;

		PendingValueChange = 0;

		Min = minValue;
		Max = maxValue;
		BaseValue = defaultValue;
		Modifier = 0;
		Overflow = 0;
		CurrentValue = BaseValue;

		// Stored clamped rather than as given, so the property can never contradict the range it documents — including
		// in a build with validation disabled, where an out-of-range argument would otherwise leave DecimalPlaces and
		// DisplayScale describing different scales.
		DecimalPlaces = Quantization.ClampDecimalPlaces(decimalPlaces);
		DisplayScale = Quantization.GetScale(DecimalPlaces);

		_channels = new ChannelData[channels];

		if (Validation.Enabled)
		{
			ValidateData();
		}
	}

	/// <summary>
	/// Converts a raw attribute value into the value it presents as, according to <see cref="DecimalPlaces"/>.
	/// </summary>
	/// <remarks>
	/// For presentation only — UI, tooltips, cue handlers and logs. Simulation values stay raw.
	/// </remarks>
	/// <param name="rawValue">The stored value to convert, such as <see cref="Max"/> or <see cref="Modifier"/>.</param>
	/// <returns>The value in display units.</returns>
	public float ToDisplayValue(int rawValue)
	{
		return Quantization.ToDisplayValue(rawValue, DecimalPlaces);
	}

	/// <summary>
	/// Formats a raw attribute value the way it should be presented, with exactly <see cref="DecimalPlaces"/> decimals.
	/// </summary>
	/// <remarks>
	/// The culture is a required argument rather than a defaulted one on purpose: a game that formats some numbers
	/// with the player's locale and others invariantly should be made to say which it means at every call.
	/// </remarks>
	/// <param name="rawValue">The stored value to format.</param>
	/// <param name="formatProvider">The culture to format with —
	/// <see cref="System.Globalization.CultureInfo.CurrentCulture"/> for text the player reads,
	/// <see cref="System.Globalization.CultureInfo.InvariantCulture"/> for anything that has to look the same
	/// everywhere.
	/// </param>
	/// <returns>The value as text, in display units.</returns>
	public string ToDisplayString(int rawValue, IFormatProvider formatProvider)
	{
		return Quantization.ToDisplayString(rawValue, DecimalPlaces, formatProvider);
	}

	/// <summary>
	/// Converts a value expressed in display units back into the raw integer the simulation stores, rounding halves
	/// away from zero.
	/// </summary>
	/// <remarks>
	/// This is the inverse of <see cref="ToDisplayValue"/>, meant for authoring surfaces — an editor field or a
	/// designer-facing tool that lets someone type <c>4.75</c> for an attribute that stores <c>475</c>. It converts
	/// units and nothing else: the result is not clamped to <see cref="Min"/> and <see cref="Max"/>.
	/// </remarks>
	/// <param name="displayValue">The value in display units.</param>
	/// <returns>The equivalent raw value.</returns>
	public int ToRawValue(float displayValue)
	{
		return Quantization.ToRawValue(displayValue, DecimalPlaces);
	}

	internal void SetMinValue(int newMinValue)
	{
		Validation.Assert(newMinValue <= Max, "MinValue cannot be greater than MaxValue.");

		int oldValue = CurrentValue;

		Min = newMinValue;
		BaseValue = Math.Max(BaseValue, Min);

		RefreshValues(oldValue);
	}

	internal void SetMaxValue(int newMaxValue)
	{
		Validation.Assert(newMaxValue >= Min, "MaxValue cannot be lower than MinValue.");

		int oldValue = CurrentValue;

		Max = newMaxValue;
		BaseValue = Math.Min(BaseValue, Max);

		RefreshValues(oldValue);
	}

	internal void ExecuteOverride(int newValue)
	{
		int oldValue = CurrentValue;

		BaseValue = Math.Clamp(newValue, Min, Max);

		RefreshValues(oldValue);
	}

	internal void ExecuteFlatModifier(int value)
	{
		int oldValue = CurrentValue;

		BaseValue = Math.Clamp(BaseValue + value, Min, Max);

		RefreshValues(oldValue);
	}

	internal void ExecutePercentModifier(float value)
	{
		int oldValue = CurrentValue;

		BaseValue = Math.Clamp((int)(BaseValue * Math.Round(1 + value, 6)), Min, Max);

		RefreshValues(oldValue);
	}

	internal void AddOverride(AttributeOverride attributeOverrideData)
	{
		int oldValue = CurrentValue;

		_attributeOverrides.AddFirst(attributeOverrideData);

		ref ChannelData channelData = ref _channels[attributeOverrideData.Channel];
		channelData.Override = ResolveOverride(attributeOverrideData.Channel);

		RefreshValues(oldValue);
	}

	internal void ClearOverride(in AttributeOverride attributeOverride)
	{
		int oldValue = CurrentValue;
		int channel = attributeOverride.Channel;

		_attributeOverrides.Remove(attributeOverride);

		ref ChannelData channelData = ref _channels[channel];
		channelData.Override = ResolveOverride(channel);

		RefreshValues(oldValue);
	}

	internal void AddFlatModifier(int value, int channel, AggregationMode aggregationMode)
	{
		int oldValue = CurrentValue;

		ref ChannelData channelData = ref _channels[channel];
		channelData.AddFlatModifier(value, aggregationMode);

		RefreshValues(oldValue);
	}

	internal void RemoveFlatModifier(int value, int channel, AggregationMode aggregationMode)
	{
		int oldValue = CurrentValue;

		ref ChannelData channelData = ref _channels[channel];
		channelData.RemoveFlatModifier(value, aggregationMode);

		RefreshValues(oldValue);
	}

	internal void AddPercentModifier(float value, int channel, AggregationMode aggregationMode)
	{
		int oldValue = CurrentValue;

		ref ChannelData channelData = ref _channels[channel];
		channelData.AddPercentModifier(Math.Round(value, 6), aggregationMode);

		RefreshValues(oldValue);
	}

	internal void RemovePercentModifier(float value, int channel, AggregationMode aggregationMode)
	{
		int oldValue = CurrentValue;

		ref ChannelData channelData = ref _channels[channel];
		channelData.RemovePercentModifier(Math.Round(value, 6), aggregationMode);

		RefreshValues(oldValue);
	}

	internal float CalculateMagnitudeUpToChannel(int finalChanel)
	{
		float evaluatedValue = BaseValue;

		for (int i = 0; i < finalChanel; i++)
		{
			int? overrideValue = _channels[i].Override;

			if (overrideValue.HasValue)
			{
				evaluatedValue = overrideValue.Value;
				continue;
			}

			evaluatedValue = (float)((evaluatedValue + _channels[i].FlatModifier) * _channels[i].PercentModifier);
		}

		return Math.Clamp((int)evaluatedValue, Min, Max);
	}

	internal float CalculateValueWithPendingModifiers(
		Dictionary<int, PendingChannelModifiers>? pendingFlatBonusByChannel,
		Dictionary<int, PendingChannelModifiers>? pendingPercentBonusByChannel,
		Dictionary<int, AttributeOverride>? pendingOverrideByChannel)
	{
		float evaluatedValue = BaseValue;

		for (int i = 0; i < _channels.Length; i++)
		{
			AttributeOverride? pendingOverride = null;
			if (pendingOverrideByChannel is not null &&
				pendingOverrideByChannel.TryGetValue(i, out AttributeOverride channelPendingOverride))
			{
				pendingOverride = channelPendingOverride;
			}

			int? channelOverride = pendingOverride.HasValue
				? ResolveOverride(i, pendingOverride)
				: _channels[i].Override;

			if (channelOverride.HasValue)
			{
				evaluatedValue = channelOverride.Value;
				continue;
			}

			PendingChannelModifiers pendingFlat = default;
			pendingFlatBonusByChannel?.TryGetValue(i, out pendingFlat);

			PendingChannelModifiers pendingPercent = default;
			pendingPercentBonusByChannel?.TryGetValue(i, out pendingPercent);

			evaluatedValue = (float)((evaluatedValue + _channels[i].EvaluateFlatModifier(pendingFlat))
				* _channels[i].EvaluatePercentModifier(pendingPercent));
		}

		return AsOnServer((int)evaluatedValue);
	}

	internal void ApplyPendingValueChanges()
	{
		if (PendingValueChange != 0)
		{
			int cache = PendingValueChange;
			PendingValueChange = 0;
			Listeners.Raise(OnValueChanged, this, cache);
		}
	}

	internal AttributeSnapshot CaptureSnapshot()
	{
		var channels = new ChannelData[_channels.Length];

		for (int i = 0; i < channels.Length; i++)
		{
			channels[i] = _channels[i].Copy();
		}

		return new AttributeSnapshot(
			BaseValue,
			CurrentValue,
			Min,
			Max,
			Modifier,
			Overflow,
			PendingValueChange,
			_serverDifference,
			channels,
			[.. _attributeOverrides]);
	}

	// Puts the values back without raising OnValueChanged. The channels come back as they were summed, rather than
	// summed again from the effects, which could round differently.
	internal void RestoreSnapshot(AttributeSnapshot snapshot)
	{
		BaseValue = snapshot.BaseValue;
		CurrentValue = snapshot.CurrentValue;
		Min = snapshot.Min;
		Max = snapshot.Max;
		Modifier = snapshot.Modifier;
		Overflow = snapshot.Overflow;
		PendingValueChange = snapshot.PendingValueChange;
		_serverDifference = snapshot.ServerDifference;

		for (int i = 0; i < _channels.Length; i++)
		{
			_channels[i] = snapshot.Channels[i].Copy();
		}

		_attributeOverrides.Clear();

		foreach (AttributeOverride attributeOverride in snapshot.Overrides)
		{
			_attributeOverrides.AddLast(attributeOverride);
		}
	}

	// Puts the values the server sent on a mirror, whose effects apply no modifiers: what lies between the base value
	// and the current value is one sum, and a client that isn't the owner has its current value for a base value.
	// Raises OnValueChanged with the change, as a change made here would.
	internal void Mirror(int currentValue, int min, int max, int baseValue)
	{
		int previous = CurrentValue;

		Array.Clear(_channels, 0, _channels.Length);
		_attributeOverrides.Clear();
		_serverDifference = 0;
		Min = min;
		Max = max;
		BaseValue = baseValue;
		CurrentValue = currentValue;
		Modifier = currentValue - baseValue;
		Overflow = 0;
		PendingValueChange = 0;

		if (CurrentValue != previous)
		{
			Listeners.Raise(OnValueChanged, this, CurrentValue - previous);
		}
	}

	// Puts the base value and range the server sent the client predicting the attribute's entity, keeping the modifiers
	// its effects hold here. Raises OnValueChanged with the change, as the execution that made it on the server did.
	internal void TakeServerValues(int baseValue, int min, int max)
	{
		int previous = CurrentValue;

		Min = min;
		Max = max;
		BaseValue = baseValue;
		UpdateCachedValues();

		if (CurrentValue != previous)
		{
			Listeners.Raise(OnValueChanged, this, CurrentValue - previous);
		}
	}

	// Makes the current value the server's on the client predicting the attribute's entity, whatever makes it that
	// there. Raises OnValueChanged with the change.
	internal void TakeServerValue(int currentValue)
	{
		TakeServerDifference((long)currentValue - Math.Clamp(Evaluate(), Min, Max));
	}

	// Goes back to what the entity's effects make the value here, as the client stops predicting it. A mirror's is the
	// server's whatever they make it, and has no difference.
	internal void ForgetServerValue()
	{
		if (_serverDifference != 0)
		{
			TakeServerDifference(0);
		}
	}

	// Takes every modifier away without raising OnValueChanged, for an entity restore that takes the attribute's set
	// away. Only active effects add modifiers, so this is where removing the set would leave it.
	internal void DropModifiers()
	{
		Array.Clear(_channels, 0, _channels.Length);
		_attributeOverrides.Clear();
		_serverDifference = 0;
		UpdateCachedValues();
	}

	private void TakeServerDifference(long difference)
	{
		int previous = CurrentValue;
		_serverDifference = difference;
		UpdateCachedValues();

		if (CurrentValue != previous)
		{
			Listeners.Raise(OnValueChanged, this, CurrentValue - previous);
		}
	}

	/// <summary>
	/// Resolves which of the active overrides of a channel is the one in effect.
	/// </summary>
	/// <remarks>
	/// The most recently applied override decides the policy: with <see cref="AggregationMode.Sum"/> it simply wins,
	/// while <see cref="AggregationMode.Max"/> and <see cref="AggregationMode.Min"/> hand the channel over to the
	/// extreme override of that same mode.
	/// </remarks>
	/// <param name="channel">The channel being resolved.</param>
	/// <param name="pendingOverride">An override about to be applied, which counts as the most recent one.</param>
	/// <returns>The value overriding the channel, or <see langword="null"/> if it isn't being overridden.</returns>
	private int? ResolveOverride(int channel, AttributeOverride? pendingOverride = null)
	{
		AttributeOverride? mostRecentOverride = pendingOverride;

		if (!mostRecentOverride.HasValue)
		{
			foreach (AttributeOverride activeOverride in _attributeOverrides)
			{
				if (activeOverride.Channel == channel)
				{
					mostRecentOverride = activeOverride;
					break;
				}
			}
		}

		if (!mostRecentOverride.HasValue)
		{
			return null;
		}

		AggregationMode aggregationMode = mostRecentOverride.Value.AggregationMode;
		int overrideValue = mostRecentOverride.Value.Magnitude;

		if (aggregationMode == AggregationMode.Sum)
		{
			return overrideValue;
		}

		foreach (AttributeOverride activeOverride in _attributeOverrides)
		{
			if (activeOverride.Channel != channel || activeOverride.AggregationMode != aggregationMode)
			{
				continue;
			}

			if (aggregationMode == AggregationMode.Max
				? activeOverride.Magnitude > overrideValue
				: activeOverride.Magnitude < overrideValue)
			{
				overrideValue = activeOverride.Magnitude;
			}
		}

		return overrideValue;
	}

	private void RefreshValues(int oldValue)
	{
		UpdateCachedValues();

		if (CurrentValue != oldValue)
		{
			int delta = CurrentValue - oldValue;
			PendingValueChange += delta;
			Container?.RecordChange(this, delta);
		}
	}

	private void UpdateCachedValues()
	{
		int evaluated = Evaluate();
		CurrentValue = AsOnServer(evaluated);
		Modifier = (int)(WithServerDifference(evaluated) - BaseValue);
		Overflow = Modifier + BaseValue - CurrentValue;
	}

	private int AsOnServer(int evaluated)
	{
		return (int)Math.Clamp(WithServerDifference(evaluated), Min, Max);
	}

	// The difference is from the value here within its range.
	private long WithServerDifference(int evaluated)
	{
		return _serverDifference == 0 ? evaluated : Math.Clamp(evaluated, Min, Max) + _serverDifference;
	}

	// What the modifiers held here make of the base value, before its range.
	private int Evaluate()
	{
		float evaluatedValue = BaseValue;

		foreach (ChannelData channel in _channels)
		{
			if (channel.Override.HasValue)
			{
				evaluatedValue = channel.Override.Value;
				continue;
			}

			evaluatedValue = (float)((evaluatedValue + channel.FlatModifier) * channel.PercentModifier);
		}

		return (int)evaluatedValue;
	}

	private void ValidateData()
	{
		Validation.Assert(
			Min <= Max,
			"MinValue cannot be greater than MaxValue.");

		Validation.Assert(
			BaseValue >= Min && BaseValue <= Max,
			"DefaultValue should be withing MinValue and MaxValue.");

		Validation.Assert(
			_channels.Length > 0,
			"There should be at least one channel.");

		// DecimalPlaces is validated by Quantization.GetScale, which the constructor calls to derive
		// DisplayScale before it gets here.
	}
}
