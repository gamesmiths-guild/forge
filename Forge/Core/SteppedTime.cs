// Copyright © Gamesmiths Guild.

namespace Gamesmiths.Forge.Core;

/// <summary>
/// Compares times counted by adding up the steps of a game loop. Such a sum has rounding errors, so a time can miss its
/// end by less than anyone could notice and take a whole step longer. Everything timed in Forge compares through here,
/// so what takes as long ends in the same step.
/// </summary>
public static class SteppedTime
{
	private const double Tolerance = 0.00001;

	/// <summary>
	/// Whether a duration has passed.
	/// </summary>
	/// <param name="elapsed">The time that went by, in seconds.</param>
	/// <param name="duration">The duration, in seconds.</param>
	/// <returns><see langword="true"/> if it has, but for a rounding error.</returns>
	public static bool HasPassed(double elapsed, double duration)
	{
		return elapsed >= duration - Tolerance;
	}

	// Whether something this long before a tick's end, or after it if it's negative, counts as in the tick.
	internal static bool IsWithinTick(double early, double fixedDeltaTime)
	{
		return Math.Abs(early) <= fixedDeltaTime + Tolerance;
	}

	internal static bool AreSame(double first, double second)
	{
		return Math.Abs(first - second) <= Tolerance;
	}

	// How many steps of a clock ticking that often a time takes to pass.
	internal static long TicksIn(double seconds, int tickRate)
	{
		return (long)Math.Ceiling((seconds - Tolerance) * tickRate);
	}

	// How long until something that repeats at this period next happens, when a time it happens at is this far, or
	// that long ago if it's negative.
	internal static double UntilNext(double until, double period)
	{
		return until > Tolerance ? until : until + ((Math.Floor((Tolerance - until) / period) + 1) * period);
	}
}
