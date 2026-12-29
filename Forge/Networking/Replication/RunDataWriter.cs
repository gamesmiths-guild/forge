// Copyright © Gamesmiths Guild.

using System.Runtime.ExceptionServices;
using Gamesmiths.Forge.Abilities;

namespace Gamesmiths.Forge.Networking.Replication;

// Writes the activation data of runs with the codecs a session's registry has.
internal sealed class RunDataWriter
{
	private readonly Dictionary<Type, int> _indices = [];
	private readonly NetworkAssetRegistry _registry;

	private ExceptionDispatchInfo? _failure;

	public RunDataWriter(NetworkAssetRegistry registry)
	{
		_registry = registry;

		for (int i = 0; i < registry.Count(AssetKind.ActivationData); i++)
		{
			if (registry.TryGet(AssetKind.ActivationData, i, out ActivationDataCodec codec))
			{
				_indices[codec.DataType] = i;
			}
		}
	}

	// The first exception writing data threw since the last call, whether or not its run is still there.
	public ExceptionDispatchInfo? TakeFailure()
	{
		ExceptionDispatchInfo? failure = _failure;
		_failure = null;
		return failure;
	}

	// Null for a run started without data.
	public RunData? Write(AbilityBehaviorContext context)
	{
		Type? type = context.DataType ?? context.UntypedData?.GetType();

		if (type is null)
		{
			return null;
		}

		if (!_indices.TryGetValue(type, out int index))
		{
			return new RunData();
		}

		ActivationDataCodec codec = _registry.Get<ActivationDataCodec>(AssetKind.ActivationData, index);
		var writer = new BitWriter();

		try
		{
			codec.Write(writer, context);
		}
		catch (Exception exception)
		{
			_failure ??= ExceptionDispatchInfo.Capture(exception);
			return new RunData();
		}

		return new RunData(codec, index, writer.ToArray(), writer.BitLength);
	}
}
