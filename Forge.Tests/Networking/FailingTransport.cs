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
	/// Gets or sets the peer it fails with, or <see langword="null"/> for none.
	/// </summary>
	public PeerId? Fails { get; set; }

	/// <inheritdoc/>
	public PeerId LocalPeer => inner.LocalPeer;

	/// <inheritdoc/>
	public bool IsServer => inner.IsServer;

	/// <inheritdoc/>
	public IReadOnlyCollection<PeerId> Peers => inner.Peers;

	/// <inheritdoc/>
	public void Send(PeerId peer, byte channel, bool reliable, ReadOnlySpan<byte> payload)
	{
		ThrowIfFailing(peer);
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
		ThrowIfFailing(peer);
		inner.Disconnect(peer);
	}

	private void ThrowIfFailing(PeerId peer)
	{
		if (peer == Fails)
		{
			throw new InvalidOperationException("the transport fails");
		}
	}
}
