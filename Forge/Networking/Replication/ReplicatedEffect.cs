// Copyright © Gamesmiths Guild.

using Gamesmiths.Forge.Core;
using Gamesmiths.Forge.Effects;
using Gamesmiths.Forge.Effects.Duration;
using Gamesmiths.Forge.Tags;

namespace Gamesmiths.Forge.Networking.Replication;

// An effect active on a replicated entity: what it is on the wire, and what the server last saw of it, stamped with the
// send it was seen at. Its end is a tick rather than the time left, so an effect that's only running changes nothing,
// and a client that hears of it late knows how much of it is left.
internal sealed class ReplicatedEffect(
	uint instance,
	ActiveEffect active,
	int assetIndex,
	EffectVisibility visibility,
	int contextCodec)
{
	private readonly List<KeyValuePair<ushort, float>> _setByCallers = [];
	private readonly List<KeyValuePair<ushort, float>> _keptSetByCallers = [];
	private readonly List<KeptAttribute> _keptAttributes = [];
	private readonly List<KeptAttribute> _attributeScratch = [];
	private readonly List<KeyValuePair<ushort, float>> _scratch = [];

	private float _period;

	public uint Instance { get; } = instance;

	public ActiveEffect Active { get; } = active;

	// The effect's index in the registry's Effect kind, or -1 when it isn't one a client can be told about.
	public int AssetIndex { get; } = assetIndex;

	public EffectVisibility Visibility { get; } = visibility;

	// The index of the codec its custom data travels by, in the registry's EffectContext kind, or -1.
	public int ContextCodec { get; set; } = contextCodec;

	public long CreatedStamp { get; private set; } = ReplicatedEntity.Pending;

	public long StateStamp { get; private set; }

	public long ExecutionStamp { get; private set; } = -1;

	public long KeptStamp { get; private set; } = -1;

	public long ClockStamp { get; private set; } = -1;

	public long SeenAt { get; private set; }

	public int Level { get; private set; }

	public int EffectLevel { get; private set; }

	public int StackCount { get; private set; }

	public bool IsInhibited { get; private set; }

	public bool IsTimed { get; } = active.EffectData.DurationData.DurationType == DurationType.HasDuration;

	public float Duration { get; private set; }

	public long EndTick { get; private set; }

	// How long before that tick's end it ends, for a duration that isn't a whole number of ticks. A refresh counts
	// from there.
	public float EndEarly { get; private set; }

	// The tick a periodic effect next executes in, and how long before that tick's end it's due.
	public long? NextTick { get; private set; }

	public float NextEarly { get; private set; }

	public uint OwnerId { get; private set; }

	public uint SourceId { get; private set; }

	public int ExecutionCount { get; private set; }

	public IReadOnlyList<KeyValuePair<ushort, float>> SetByCallers => _setByCallers;

	// What the effect's own values changed from since it was applied, that the application keeps.
	public IReadOnlyList<KeyValuePair<ushort, float>> KeptSetByCallers => _keptSetByCallers;

	// How many times a stack handed it to another owner, which its target's owner hears of.
	public int Handovers { get; private set; }

	// What it keeps of the attributes it took a snapshot of, which its target's owner hears of.
	public IReadOnlyList<KeptAttribute> KeptAttributes => _keptAttributes;

	public long LastChange =>
		Math.Max(Math.Max(StateStamp, ExecutionStamp), Math.Max(KeptStamp, ClockStamp));

	// Stamps what changed since the last look with this send's tick.
	public void Capture(long tick, SimulationClock clock, TagsManager tagsManager)
	{
		SeenAt = tick;

		if (Visibility == EffectVisibility.ServerOnly)
		{
			return;
		}

		EffectEvaluatedData evaluated = Active.EffectEvaluatedData;
		EffectOwnership ownership = evaluated.Effect.Ownership;
		uint ownerId = ownership.OwnerId.Value;
		uint sourceId = ownership.SourceId.Value;
		long endTick = IsTimed
			? tick + SteppedTime.TicksIn(Active.RemainingDuration, clock.TickRate)
			: 0;

		Dictionary<Tag, float> effectValues = evaluated.Effect.DataTag;
		bool setByCallersChanged = CaptureSetByCallers(_setByCallers, effectValues, null, tagsManager);
		bool keptChanged = CaptureSetByCallers(
			_keptSetByCallers,
			evaluated.SnapshotSetByCallers,
			effectValues,
			tagsManager);

		if (CreatedStamp == ReplicatedEntity.Pending
			|| setByCallersChanged
			|| keptChanged
			|| Level != evaluated.Level
			|| EffectLevel != evaluated.Effect.Level
			|| StackCount != Active.StackCount
			|| IsInhibited != Active.IsInhibited
			|| !SameFloat(Duration, evaluated.Duration)
			|| EndTick != endTick
			|| OwnerId != ownerId
			|| SourceId != sourceId)
		{
			StateStamp = tick;
			Level = evaluated.Level;
			EffectLevel = evaluated.Effect.Level;
			StackCount = Active.StackCount;
			IsInhibited = Active.IsInhibited;
			Duration = evaluated.Duration;
			EndTick = endTick;
			OwnerId = ownerId;
			SourceId = sourceId;
		}

		if (CreatedStamp == ReplicatedEntity.Pending)
		{
			CreatedStamp = tick;
		}

		if (CaptureKeptAttributes(evaluated) || Handovers != Active.Handovers)
		{
			KeptStamp = tick;
			Handovers = Active.Handovers;
		}

		if (CaptureClock(tick, clock, evaluated.Period))
		{
			ClockStamp = tick;
		}

		if (ExecutionCount != Active.ExecutionCount)
		{
			ExecutionCount = Active.ExecutionCount;
			ExecutionStamp = tick;
		}
	}

	private static bool SameFloat(float first, float second)
	{
		return BitConverter.SingleToInt32Bits(first) == BitConverter.SingleToInt32Bits(second);
	}

	// Takes when the effect ends within its last tick and when it next executes, and returns whether either isn't what
	// follows from the known ones as it runs.
	private bool CaptureClock(long tick, SimulationClock clock, float period)
	{
		bool changed = false;

		if (IsTimed)
		{
			double early = ((EndTick - tick) * clock.FixedDeltaTime) - Active.RemainingDuration;
			changed = !SteppedTime.AreSame(early, EndEarly);
			EndEarly = changed ? (float)early : EndEarly;
		}

		if (Active.EffectData.PeriodicData.HasValue)
		{
			double until = Active.UntilNextExecution;

			changed |= NextTick is not long known
				|| !SameFloat(period, _period)
				|| !SteppedTime.AreSame(
					until,
					SteppedTime.UntilNext(((known - tick) * clock.FixedDeltaTime) - NextEarly, period));

			NextTick = tick + SteppedTime.TicksIn(until, clock.TickRate);
			NextEarly = (float)(((NextTick.Value - tick) * clock.FixedDeltaTime) - until);
			_period = period;
		}

		return changed;
	}

	private bool CaptureKeptAttributes(EffectEvaluatedData evaluated)
	{
		if (evaluated.SnapshotAttributes.Count == 0 && _keptAttributes.Count == 0)
		{
			return false;
		}

		_attributeScratch.Clear();

		foreach (KeyValuePair<AttributeSnapshotKey, int> kept in evaluated.SnapshotAttributes)
		{
			int capture = Array.IndexOf(Active.SnapshotCaptures, kept.Key.Capture);

			if (capture >= 0)
			{
				_attributeScratch.Add(
					new KeptAttribute(capture, kept.Key.CalculationType, kept.Key.FinalChannel, kept.Value));
			}
		}

		if (_attributeScratch.SequenceEqual(_keptAttributes))
		{
			return false;
		}

		_keptAttributes.Clear();
		_keptAttributes.AddRange(_attributeScratch);
		return true;
	}

	// Takes the current values, without the ones the others have too, and returns whether that changed the known ones.
	private bool CaptureSetByCallers(
		List<KeyValuePair<ushort, float>> known,
		Dictionary<Tag, float> current,
		Dictionary<Tag, float>? others,
		TagsManager tagsManager)
	{
		_scratch.Clear();

		foreach (KeyValuePair<Tag, float> setByCaller in current)
		{
			ushort index = tagsManager.GetNetIndexFromTag(setByCaller.Key);

			if (index != tagsManager.InvalidTagNetIndex
				&& (others is null || !EffectEvaluatedData.Has(others, setByCaller)))
			{
				_scratch.Add(new KeyValuePair<ushort, float>(index, setByCaller.Value));
			}
		}

		bool changed = _scratch.Count != known.Count;

		for (int i = 0; !changed && i < _scratch.Count; i++)
		{
			changed = _scratch[i].Key != known[i].Key || !SameFloat(_scratch[i].Value, known[i].Value);
		}

		if (changed)
		{
			known.Clear();
			known.AddRange(_scratch);
		}

		return changed;
	}
}
