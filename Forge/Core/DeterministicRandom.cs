// Copyright © Gamesmiths Guild.

using Gamesmiths.Forge.Effects;

namespace Gamesmiths.Forge.Core;

/// <summary>
/// A seedable <see cref="IRandom"/> whose numbers depend only on its seed and on the tick it was last started for, so
/// two machines simulating the same entity on the same tick draw the same numbers in the same order.
/// </summary>
/// <remarks>
/// <para>The generator is xoshiro256**, seeded through SplitMix64. <see cref="BeginTick"/> restarts the sequence from a
/// state derived from <see cref="Seed"/> and the tick, so the draws of one tick never depend on how many numbers
/// earlier ticks used. That is what lets a simulation replay a tick and get the same rolls, and keeps a roll that one
/// machine made and another did not from shifting every roll after it.</para>
/// <para>All arithmetic is integer: the results are identical on every platform.</para>
/// </remarks>
public sealed class DeterministicRandom : IRandom
{
	private const ulong GoldenGamma = 0x9E3779B97F4A7C15UL;

	private State _state;

	// What draws from outside the ticks of an entity a client predicts has a sequence of its own: the client doesn't
	// make those rolls, so they mustn't change the ones it does.
	private State _outside;

	/// <summary>
	/// Gets the seed every tick's sequence is derived from.
	/// </summary>
	public ulong Seed { get; }

	// The effects of the entity it belongs to, once the entity has begun a tick.
	internal EffectsManager? Effects { get; set; }

	/// <summary>
	/// Initializes a new instance of the <see cref="DeterministicRandom"/> class.
	/// </summary>
	/// <param name="seed">The seed every tick's sequence is derived from.</param>
	public DeterministicRandom(ulong seed)
	{
		Seed = seed;
		SetStates(seed);
	}

	/// <summary>
	/// Restarts the sequence for the given tick. Every draw until the next call comes from a sequence that depends only
	/// on <see cref="Seed"/> and <paramref name="tick"/>.
	/// </summary>
	/// <param name="tick">The tick about to be simulated.</param>
	public void BeginTick(long tick)
	{
		SetStates(unchecked(Seed + ((ulong)tick * GoldenGamma)));
	}

	/// <inheritdoc/>
	public int NextInt()
	{
		return (int)(NextUInt64() >> 33);
	}

	/// <inheritdoc/>
	public int NextInt(int maxValue)
	{
		return maxValue <= 0 ? 0 : (int)NextBounded((ulong)maxValue);
	}

	/// <inheritdoc/>
	public int NextInt(int minValue, int maxValue)
	{
		if (minValue >= maxValue)
		{
			return minValue;
		}

		return (int)(minValue + (long)NextBounded((ulong)((long)maxValue - minValue)));
	}

	/// <inheritdoc/>
	public int NextIntInclusive(int minValue, int maxValue)
	{
		if (minValue >= maxValue)
		{
			return minValue;
		}

		return (int)(minValue + (long)NextBounded((ulong)((long)maxValue - minValue) + 1UL));
	}

	/// <inheritdoc/>
	public float NextSingle()
	{
		return (NextUInt64() >> 40) * (1.0f / (1 << 24));
	}

	/// <inheritdoc/>
	public float NextSingleInclusive()
	{
		return NextBounded((1UL << 24) + 1UL) * (1.0f / (1 << 24));
	}

	/// <inheritdoc/>
	public double NextDouble()
	{
		return (NextUInt64() >> 11) * (1.0 / (1UL << 53));
	}

	/// <inheritdoc/>
	public double NextDoubleInclusive()
	{
		return NextBounded((1UL << 53) + 1UL) * (1.0 / (1UL << 53));
	}

	/// <inheritdoc/>
	public long NextInt64()
	{
		return (long)(NextUInt64() >> 1);
	}

	/// <inheritdoc/>
	public long NextInt64(long maxValue)
	{
		return maxValue <= 0 ? 0 : (long)NextBounded((ulong)maxValue);
	}

	/// <inheritdoc/>
	public long NextInt64(long minValue, long maxValue)
	{
		if (minValue >= maxValue)
		{
			return minValue;
		}

		return unchecked(minValue + (long)NextBounded((ulong)maxValue - (ulong)minValue));
	}

	/// <inheritdoc/>
	public long NextInt64Inclusive(long minValue, long maxValue)
	{
		if (minValue >= maxValue)
		{
			return minValue;
		}

		ulong range = unchecked((ulong)maxValue - (ulong)minValue + 1UL);

		// A range spanning every long wraps to zero: any 64-bit value is then in range.
		return range == 0 ? (long)NextUInt64() : unchecked(minValue + (long)NextBounded(range));
	}

	/// <inheritdoc/>
	public void NextBytes(byte[] buffer)
	{
		NextBytes(buffer.AsSpan());
	}

	/// <inheritdoc/>
	public void NextBytes(Span<byte> buffer)
	{
		int i = 0;

		while (i < buffer.Length)
		{
			ulong value = NextUInt64();

			// Written byte by byte, low byte first, so the result does not depend on the machine's endianness.
			for (int b = 0; b < 8 && i < buffer.Length; b++, i++)
			{
				buffer[i] = (byte)(value >> (8 * b));
			}
		}
	}

	internal Snapshot CaptureSnapshot()
	{
		return new Snapshot(_state, _outside);
	}

	internal void RestoreSnapshot(Snapshot snapshot)
	{
		_state = snapshot.State;
		_outside = snapshot.Outside;
	}

	private static ulong SplitMix64(ref ulong state)
	{
		ulong z = state = unchecked(state + GoldenGamma);
		z = unchecked((z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL);
		z = unchecked((z ^ (z >> 27)) * 0x94D049BB133111EBUL);
		return z ^ (z >> 31);
	}

	private static ulong RotateLeft(ulong value, int offset)
	{
		return (value << offset) | (value >> (64 - offset));
	}

	private static State StateFrom(ref ulong seed)
	{
		return new State(SplitMix64(ref seed), SplitMix64(ref seed), SplitMix64(ref seed), SplitMix64(ref seed));
	}

	private static ulong Next(ref State state)
	{
		ulong s0 = state.S0;
		ulong s1 = state.S1;
		ulong s2 = state.S2;
		ulong s3 = state.S3;
		ulong result = unchecked(RotateLeft(s1 * 5, 7) * 9);
		ulong shifted = s1 << 17;

		s2 ^= s0;
		s3 ^= s1;
		s1 ^= s2;
		s0 ^= s3;
		s2 ^= shifted;
		s3 = RotateLeft(s3, 45);

		state = new State(s0, s1, s2, s3);
		return result;
	}

	private void SetStates(ulong seed)
	{
		_state = StateFrom(ref seed);
		_outside = StateFrom(ref seed);
	}

	private ulong NextUInt64()
	{
		return Effects is { FromOutside: true, Owner.Abilities.TracksPrediction: true }
			? Next(ref _outside)
			: Next(ref _state);
	}

	// Uniform in [0, range) without modulo bias: values below the threshold would make the low results more likely, so
	// they are drawn again. At most half of all values are ever rejected.
	private ulong NextBounded(ulong range)
	{
		ulong threshold = unchecked(0UL - range) % range;

		while (true)
		{
			ulong value = NextUInt64();

			if (value >= threshold)
			{
				return value % range;
			}
		}
	}

	// The generator's four words of state.
	internal readonly record struct State(ulong S0, ulong S1, ulong S2, ulong S3);

	// Both sequences' states, for an entity snapshot.
	internal readonly record struct Snapshot(State State, State Outside);
}
