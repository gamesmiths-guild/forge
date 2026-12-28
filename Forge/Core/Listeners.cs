// Copyright © Gamesmiths Guild.

using System.Runtime.ExceptionServices;

namespace Gamesmiths.Forge.Core;

// Raises an event for every one of its listeners, where invoking it stops at the first that throws. Forge listens to
// its own events next to the game, so a listener of the game's that throws would keep Forge from hearing of the change.
// The first exception comes out after.
internal static class Listeners
{
	internal static void Raise<T>(Action<T>? listeners, T argument)
	{
		ExceptionDispatchInfo? failure = null;
		Raise(listeners, argument, ref failure);
		failure?.Throw();
	}

	internal static void Raise<T1, T2>(Action<T1, T2>? listeners, T1 first, T2 second)
	{
		ExceptionDispatchInfo? failure = null;
		Raise(listeners, first, second, ref failure);
		failure?.Throw();
	}

	// For one who has more to do after: the first exception is handed back, unless there was one before.
	internal static void Raise<T>(Action<T>? listeners, T argument, ref ExceptionDispatchInfo? failure)
	{
		foreach (Action<T> listener in Delegate.EnumerateInvocationList(listeners))
		{
			try
			{
				listener(argument);
			}
			catch (Exception exception)
			{
				failure ??= ExceptionDispatchInfo.Capture(exception);
			}
		}
	}

	// For what a listener can end: the ones after it heard of that end already, and nothing is announced of it anymore.
	internal static void Raise<T>(
		Action<T>? listeners,
		T argument,
		Func<T, bool> isThere,
		ref ExceptionDispatchInfo? failure)
	{
		foreach (Action<T> listener in Delegate.EnumerateInvocationList(listeners))
		{
			if (!isThere(argument))
			{
				return;
			}

			try
			{
				listener(argument);
			}
			catch (Exception exception)
			{
				failure ??= ExceptionDispatchInfo.Capture(exception);
			}
		}
	}

	internal static void Raise<T1, T2>(
		Action<T1, T2>? listeners,
		T1 first,
		T2 second,
		ref ExceptionDispatchInfo? failure)
	{
		foreach (Action<T1, T2> listener in Delegate.EnumerateInvocationList(listeners))
		{
			try
			{
				listener(first, second);
			}
			catch (Exception exception)
			{
				failure ??= ExceptionDispatchInfo.Capture(exception);
			}
		}
	}

	internal static void Raise<T1, T2, T3>(Action<T1, T2, T3>? listeners, T1 first, T2 second, T3 third)
	{
		ExceptionDispatchInfo? failure = null;

		foreach (Action<T1, T2, T3> listener in Delegate.EnumerateInvocationList(listeners))
		{
			try
			{
				listener(first, second, third);
			}
			catch (Exception exception)
			{
				failure ??= ExceptionDispatchInfo.Capture(exception);
			}
		}

		failure?.Throw();
	}
}
