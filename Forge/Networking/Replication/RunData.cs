// Copyright © Gamesmiths Guild.

using Gamesmiths.Forge.Abilities;

namespace Gamesmiths.Forge.Networking.Replication;

// The activation data of a run as it travels, kept from when the run started, since the game can change the object
// later. It has no codec when it can't travel: nothing is registered for its type, or writing it threw.
internal sealed class RunData(RunData? first = null)
{
	private readonly ActivationDataCodec? _codec;
	private readonly int _index;
	private readonly byte[] _bytes = [];
	private readonly int _bitLength;

	// The data as it was first written, for a run that goes on in another session, whose codec can keep less of it.
	public RunData? First => first ?? (CanTravel ? this : null);

	public bool CanTravel => _codec is not null;

	public RunData(ActivationDataCodec codec, int index, byte[] bytes, int bitLength, RunData? first = null)
		: this(first)
	{
		_codec = codec;
		_index = index;
		_bytes = bytes;
		_bitLength = bitLength;
	}

	public static RunData? Read(BitReader reader, NetworkAssetRegistry registry)
	{
		if (!reader.ReadBool())
		{
			return null;
		}

		if (!reader.ReadBool())
		{
			return new RunData();
		}

		int index = (int)reader.ReadBits(registry.BitsFor(AssetKind.ActivationData));

		if (!registry.TryGet(AssetKind.ActivationData, index, out ActivationDataCodec codec))
		{
			throw new MalformedPacketException($"The registry has no activation data {index}.");
		}

		int bitLength = ReplicationCodec.ReadCount(reader);
		byte[] bytes = new byte[(bitLength + 7) >> 3];

		for (int i = 0; i < bytes.Length; i++)
		{
			bytes[i] = (byte)reader.ReadBits(Math.Min(8, bitLength - (i << 3)));
		}

		var data = new RunData(codec, index, bytes, bitLength);

		// Read once here, so data that can't be right is refused with its packet.
		data.ToActivation();
		return data;
	}

	public static void Write(BitWriter writer, RunData? data, NetworkAssetRegistry registry)
	{
		writer.WriteBool(data is not null);

		if (data is null)
		{
			return;
		}

		writer.WriteBool(data.CanTravel);

		if (!data.CanTravel)
		{
			return;
		}

		writer.WriteBits((ulong)data._index, registry.BitsFor(AssetKind.ActivationData));
		writer.WriteVarUInt((ulong)data._bitLength);

		for (int i = 0; i < data._bytes.Length; i++)
		{
			writer.WriteBits(data._bytes[i], Math.Min(8, data._bitLength - (i << 3)));
		}
	}

	// Whether a run here started with other data than the server's. Of data that didn't travel, only that there is some
	// is known.
	public static bool Differ(RunData? here, RunData? server)
	{
		if (here is null || server is null)
		{
			return here != server;
		}

		return server.CanTravel
			&& (here._codec != server._codec
				|| here._bitLength != server._bitLength
				|| !here._bytes.AsSpan().SequenceEqual(server._bytes));
	}

	// A start with the data, or null when it didn't travel. Each has an object of its own, which its behavior can
	// change.
	public IServerActivation? ToActivation()
	{
		var reader = new BitReader(_bytes);
		IServerActivation? activation = _codec?.Read(reader);

		// The last byte can hold bits beyond the data.
		if (reader.BitPosition > _bitLength)
		{
			throw new MalformedPacketException("The activation data ends before its codec does.");
		}

		return activation;
	}
}
