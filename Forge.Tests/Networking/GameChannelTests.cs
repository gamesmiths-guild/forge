// Copyright © Gamesmiths Guild.

using FluentAssertions;
using Gamesmiths.Forge.Core;
using Gamesmiths.Forge.Networking;
using Gamesmiths.Forge.Networking.Messages;
using Gamesmiths.Forge.Networking.Replication;
using Gamesmiths.Forge.Tags;

namespace Gamesmiths.Forge.Tests.Networking;

/// <summary>
/// A game's own traffic over the session's transport: what arrives on a channel from
/// <see cref="Protocol.FirstGameChannel"/> up goes to the session's handler, from a client the server holds or from the
/// server in any state, and a packet the handler can't read is dropped and counted like the session's own.
/// </summary>
public class GameChannelTests
{
	private const int TickRate = 60;

	private static readonly InputActionSet _actions = new(["jump"]);

	private static readonly TagsManager _tags = new(["input.menu"]);

	[Fact]
	[Trait("Networking", "GameChannel")]
	public void A_client_s_packet_on_a_game_channel_reaches_the_server_s_handler()
	{
		var network = new LoopbackNetwork();
		NetworkSession server = Server(network);
		NetworkSession client = Client(network.Connect());
		var received = new List<(PeerId From, byte Channel, byte[] Payload)>();
		server.GamePacketReceived += (from, channel, payload) => received.Add((from, channel, payload.ToArray()));
		Join(server, client);

		client.Transport.Send(PeerId.Server, Protocol.FirstGameChannel, reliable: true, [1, 2, 3]);
		client.Transport.Send(PeerId.Server, Protocol.FirstGameChannel + 4, reliable: false, [4]);
		server.Update(0.1);

		received.Select(x => (x.From, x.Channel)).Should().Equal(
			[(client.LocalPeer, Protocol.FirstGameChannel), (client.LocalPeer, Protocol.FirstGameChannel + 4)],
			"the handshake, pings and input stay the session's own");
		received.Select(x => x.Payload).Should().BeEquivalentTo(
			[new byte[] { 1, 2, 3 }, [4]],
			options => options.WithStrictOrdering());
		server.MalformedPackets.Should().Be(0);
	}

	[Fact]
	[Trait("Networking", "GameChannel")]
	public void The_server_s_packet_on_a_game_channel_reaches_a_client_still_in_its_handshake()
	{
		var network = new LoopbackNetwork();
		NetworkSession server = Server(network);
		NetworkSession client = Client(network.Connect());
		var received = new List<(PeerId From, byte[] Payload)>();
		client.GamePacketReceived += (from, _, payload) => received.Add((from, payload.ToArray()));
		client.Update(0);

		// Sent ahead of the welcome, as one on another channel can overtake it.
		network.Server.Send(client.LocalPeer, Protocol.FirstGameChannel, reliable: true, [7]);
		client.Update(0.01);

		client.State.Should().Be(SessionState.Handshaking);
		(PeerId from, byte[] payload) = received.Should().ContainSingle().Subject;
		from.Should().Be(PeerId.Server);
		payload.Should().Equal(7);

		server.Update(0.02);
		client.Update(0.03);
		client.State.Should().Be(SessionState.Ready, "the game's packet changed nothing of the handshake");
	}

	[Fact]
	[Trait("Networking", "GameChannel")]
	public void A_game_packet_the_handler_can_t_read_is_dropped_and_counted()
	{
		var network = new LoopbackNetwork();
		NetworkSession server = Server(network);
		NetworkSession client = Client(network.Connect());
		var read = new List<byte>();
		server.GamePacketReceived += (_, _, payload) =>
		{
			if (payload.Length != 1)
			{
				throw new MalformedPacketException("A game packet is one byte.");
			}

			read.Add(payload.Span[0]);
		};
		Join(server, client);

		client.Transport.Send(PeerId.Server, Protocol.FirstGameChannel, reliable: true, [1, 2]);
		client.Transport.Send(PeerId.Server, Protocol.FirstGameChannel, reliable: true, [3]);
		server.Update(0.1);

		server.MalformedPackets.Should().Be(1);
		server.Peers[0].MalformedPackets.Should().Be(1);
		read.Should().Equal([3], "a bad packet doesn't keep the next from being read");
		server.Peers.Should().ContainSingle("a bad packet doesn't end the connection");
	}

	[Fact]
	[Trait("Networking", "GameChannel")]
	public void A_refused_game_packet_counts_though_a_handler_threw_before()
	{
		var network = new LoopbackNetwork();
		NetworkSession server = Server(network);
		NetworkSession client = Client(network.Connect());
		server.GamePacketReceived += (_, _, _) => throw new InvalidOperationException("Not now.");
		server.GamePacketReceived += (_, _, _) => throw new MalformedPacketException("Not one of the game's.");
		Join(server, client);

		client.Transport.Send(PeerId.Server, Protocol.FirstGameChannel, reliable: true, [1]);

		server.Invoking(x => x.Update(0.1)).Should().Throw<InvalidOperationException>().WithMessage("Not now.");
		server.MalformedPackets.Should().Be(1);
		server.Peers[0].MalformedPackets.Should().Be(1);
	}

	[Fact]
	[Trait("Networking", "GameChannel")]
	public void A_game_packet_a_handler_refuses_reaches_no_other()
	{
		var network = new LoopbackNetwork();
		NetworkSession server = Server(network);
		NetworkSession client = Client(network.Connect());
		int read = 0;
		server.GamePacketReceived += (_, _, _) => throw new MalformedPacketException("Not one of the game's.");
		server.GamePacketReceived += (_, _, _) => read++;
		Join(server, client);

		client.Transport.Send(PeerId.Server, Protocol.FirstGameChannel, reliable: true, [1]);
		server.Update(0.1);

		server.MalformedPackets.Should().Be(1);
		read.Should().Be(0);
	}

	[Fact]
	[Trait("Networking", "GameChannel")]
	public void A_game_packet_without_a_handler_is_dropped()
	{
		var network = new LoopbackNetwork();
		NetworkSession server = Server(network);
		NetworkSession client = Client(network.Connect());
		Join(server, client);

		client.Transport.Send(PeerId.Server, Protocol.FirstGameChannel, reliable: true, [1, 2, 3]);
		network.Server.Send(client.LocalPeer, Protocol.FirstGameChannel, reliable: true, [4, 5, 6]);
		server.Update(0.1);
		client.Update(0.1);

		server.MalformedPackets.Should().Be(0);
		client.MalformedPackets.Should().Be(0);
		server.Peers.Should().ContainSingle();
		client.State.Should().Be(SessionState.Ready);
	}

	[Fact]
	[Trait("Networking", "GameChannel")]
	public void A_refused_client_s_game_packets_don_t_reach_the_server_s_handler()
	{
		var network = new LoopbackNetwork();
		NetworkSession server = Server(network);
		var received = new List<PeerId>();
		server.GamePacketReceived += (from, _, _) => received.Add(from);
		INetworkTransport raw = network.Connect();
		var writer = new BitWriter();
		new HelloMessage(Protocol.Version + 1, 0, 0, 0, BodyPrecision.Default).Write(writer);
		raw.Send(PeerId.Server, Protocol.ControlChannel, reliable: true, writer.WrittenBytes);
		server.Update(0);

		raw.Send(PeerId.Server, Protocol.FirstGameChannel, reliable: true, [1]);
		server.Update(0.01);

		received.Should().BeEmpty("the session no longer holds the client it refused");
	}

	private static void Join(NetworkSession server, NetworkSession client)
	{
		client.Update(0);
		server.Update(0);
		client.Update(0.01);
		client.State.Should().Be(SessionState.Ready);
	}

	private static NetworkAssetRegistry Registry()
	{
		var registry = new NetworkAssetRegistry();
		registry.Register(AssetKind.Effect, "uid://burning", "Burning");
		registry.Seal();
		return registry;
	}

	private static NetworkSession Server(LoopbackNetwork network)
	{
		return new NetworkSession(network.Server, new SimulationClock(TickRate), Registry(), _tags, _actions);
	}

	private static NetworkSession Client(INetworkTransport transport)
	{
		return new NetworkSession(transport, new SimulationClock(TickRate), Registry(), _tags, _actions);
	}
}
