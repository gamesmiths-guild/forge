// Copyright © Gamesmiths Guild.

using Gamesmiths.Forge.Core;
using Gamesmiths.Forge.Networking;

namespace Gamesmiths.Forge.Abilities;

// Untyped data is an event's that was raised without its type, which the behavior finds only in its context.
internal sealed class ServerActivation<TData>(TData data, bool isTyped, Action<BitWriter, TData> write)
	: IServerActivation
{
	public bool HasDataOf(AbilityBehaviorContext? context)
	{
		if (context?.UntypedData is not TData other || (context.DataType is not null) != isTyped)
		{
			return false;
		}

		var written = new BitWriter();
		var otherWritten = new BitWriter();

		// The server's was written, so data that can't be isn't the same.
		try
		{
			write(written, data);
			write(otherWritten, other);
		}
		catch
		{
			return false;
		}

		return written.BitLength == otherWritten.BitLength
			&& written.WrittenBytes.SequenceEqual(otherWritten.WrittenBytes);
	}

	public AbilityInstance? Activate(
		Ability ability,
		IForgeEntity? abilityTarget,
		float magnitude,
		out AbilityActivationFailures failureFlags)
	{
		return isTyped
			? ability.Activate(abilityTarget, data, magnitude, true, out failureFlags)
			: ability.Activate(abilityTarget, magnitude, data, true, out failureFlags);
	}
}
