// Copyright © Gamesmiths Guild.

using Gamesmiths.Forge.Networking;

namespace Gamesmiths.Forge.Tests.Networking;

/// <summary>
/// A transport that throws as it sends to one peer or disconnects it.
/// </summary>
/// <param name="inner">The transport that does the rest.</param>
internal sealed class FailingTransport(INetworkTransport inner) : INetworkTransport
{
	/// <summary>
	/// Gets or sets the peer that sending to throws, or <see langword="null"/> for none.
	/// </summary>
	public PeerId? FailsToSendTo { get; set; }

	/// <summary>
	/// Gets or sets the peer whose disconnection throws, or <see langword="null"/> for none.
	/// </summary>
	public PeerId? FailsToDisconnect { get; set; }

	/// <summary>
	/// Gets the peers it was asked to send to, in order, one for each packet.
	/// </summary>
	public List<PeerId> Attempts { get; } = [];

	/// <inheritdoc/>
	public PeerId LocalPeer => inner.LocalPeer;

	/// <inheritdoc/>
	public bool IsServer => inner.IsServer;

	/// <inheritdoc/>
	public IReadOnlyCollection<PeerId> Peers => inner.Peers;

	/// <inheritdoc/>
	public void Send(PeerId peer, byte channel, bool reliable, ReadOnlySpan<byte> payload)
	{
		Attempts.Add(peer);
		ThrowIfFailing(peer, FailsToSendTo);
		inner.Send(peer, channel, reliable, payload);
	}

	/// <inheritdoc/>
	public bool TryReceive(out TransportEvent transportEvent)
	{
		return inner.TryReceive(out transportEvent);
	}

	/// <inheritdoc/>
	public void Disconnect(PeerId peer)
	{
		ThrowIfFailing(peer, FailsToDisconnect);
		inner.Disconnect(peer);
	}

	private static void ThrowIfFailing(PeerId peer, PeerId? failing)
	{
		if (peer == failing)
		{
			throw new InvalidOperationException("the transport fails");
		}
	}
}
