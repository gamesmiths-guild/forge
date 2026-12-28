// Copyright © Gamesmiths Guild.

using Gamesmiths.Forge.Abilities;

namespace Gamesmiths.Forge.Networking.Replication;

/// <summary>
/// How the activation data of one type travels, so a run the client predicting an entity takes in from the server
/// starts with the data the server's did. Registered in the <see cref="NetworkAssetRegistry"/> under
/// <see cref="AssetKind.ActivationData"/>, on every machine. Data of a type nothing is registered for stays on the
/// server.
/// </summary>
public sealed class ActivationDataCodec
{
	private readonly Action<BitWriter, AbilityBehaviorContext> _write;
	private readonly Func<BitReader, bool, IServerActivation> _read;

	internal Type DataType { get; }

	private ActivationDataCodec(
		Type dataType,
		Action<BitWriter, AbilityBehaviorContext> write,
		Func<BitReader, bool, IServerActivation> read)
	{
		DataType = dataType;
		_write = write;
		_read = read;
	}

	/// <summary>
	/// Creates the codec of a type.
	/// </summary>
	/// <typeparam name="TData">The type abilities are activated with, as in
	/// <see cref="AbilityHandle.TryActivate{TData}"/>.</typeparam>
	/// <param name="write">Writes the data.</param>
	/// <param name="read">Reads the data, following the same sequence of calls as <paramref name="write"/>. A packet is
	/// untrusted, so what can't be right throws a <see cref="MalformedPacketException"/>.</param>
	/// <returns>The codec.</returns>
	public static ActivationDataCodec For<TData>(Action<BitWriter, TData> write, Func<BitReader, TData> read)
	{
		return new ActivationDataCodec(
			typeof(TData),
			(writer, context) => write(
				writer,
				context is AbilityBehaviorContext<TData> typed ? typed.Data : (TData)context.UntypedData!),
			(reader, isTyped) => new ServerActivation<TData>(read(reader), isTyped, write));
	}

	internal void Write(BitWriter writer, AbilityBehaviorContext context)
	{
		writer.WriteBool(context.DataType is not null);
		_write(writer, context);
	}

	internal IServerActivation Read(BitReader reader)
	{
		bool isTyped = reader.ReadBool();
		return _read(reader, isTyped);
	}
}
