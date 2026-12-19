// Copyright © Gamesmiths Guild.

namespace Gamesmiths.Forge.Networking;

/// <summary>
/// Handles a packet that arrived on one of the game's own channels, <see cref="Protocol.FirstGameChannel"/> and above.
/// </summary>
/// <param name="from">The peer that sent it: a client on the server, <see cref="PeerId.Server"/> on a client.</param>
/// <param name="channel">The channel it arrived on.</param>
/// <param name="payload">Its bytes, valid only during the call, as the transport's are until its next receive: a
/// handler that keeps them copies them.</param>
/// <exception cref="MalformedPacketException">Thrown by the handler when the packet makes no sense, so the session
/// drops it and counts it as it does its own.</exception>
public delegate void GamePacketHandler(PeerId from, byte channel, ReadOnlyMemory<byte> payload);
