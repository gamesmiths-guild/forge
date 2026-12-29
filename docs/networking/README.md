# Networking

Forge's networking puts one server in charge of a game that several machines play. The server simulates every entity from the players' input and sends the result down; each client sends only what its player pressed. This page covers the foundation in `Gamesmiths.Forge.Networking`: how bytes travel, how a session starts, how clocks agree and how input gets to the server. [Replication](replication.md) covers how the world gets back down to every client, [Effects on the network](effects.md) what a client knows of the effects on an entity, [Graphs on the network](statescript.md) what a client shows of the graphs an entity runs, [Prediction](prediction.md) how a client runs its own entities ahead of the server, [Spawning](spawning.md) how the spawns its entities' graphs make are predicted too, [Hits on the network](lag-compensation.md) how what a client's actions hit is tested against what it saw, and shows at once, and [Shots](shots.md) how a projectile flies on every machine from its launch alone.

Nothing here depends on an engine. An engine integration provides a transport over its own sockets and drives the session from its loop; Forge for Godot does that with a session node.

## The model in one paragraph

Time is a fixed tick, the same rate on every machine. The server's clock is the session's time. A client runs its clock a little ahead of the server's, by about a round trip plus a margin, and sends the server one **input command** per tick: which actions are held, pressed and released, the analog vectors, the aim, and any discrete input events, all for the tick the client's clock named. The server keeps each client's commands by tick in a **playout buffer** and, when it simulates a tick, takes that tick's command for the client's entity. Because the client was ahead, the command is there. If it isn't, the tick runs with what the client last held, and the server tells the client, through its pings, to run further ahead. The client runs its own entities through the same ticks as it sends them, so its player answers at once, and puts them right where the server's word for a tick differs ([Prediction](prediction.md)).

## Transport

`INetworkTransport` moves bytes between peers. The engine provides one; the core never opens a socket.

- **Polled, not called back.** The host takes what arrived with `TryReceive`, once per tick, before simulating it. Nothing changes the simulation from inside a socket callback, and a test steps delivery by hand.
- **Reliable or unreliable, per send.** Reliable sends arrive in order with the other reliable sends on the same channel. Unreliable sends arrive at most once, possibly late, out of order, or never. Connection control is reliable; everything else is unreliable on purpose, since a late packet about a tick that has passed is worthless and nothing should wait for it.
- **Peers.** The server is always `PeerId.Server`. A client talks only to the server.

Channels (`Protocol`): `ControlChannel` for the handshake and pings, `InputChannel` for clients' input, `StateChannel` for the server's state.

Every channel from `Protocol.FirstGameChannel` up is the game's own, for traffic Forge doesn't carry, such as a swarm of simple enemies the game replicates itself. How many of them a game can use is the transport's limit: Forge's Godot and Unity transports open only `FirstGameChannel` itself. The game sends on it through the session's `Transport`, and the session hands what arrives there to `GamePacketReceived` as `Update` takes it, in order with its own packets. The payload is valid only during the call, as a transport's is until its next receive, so a handler that keeps it copies it. On the server a packet comes only from a client the session holds, joined or still in its handshake; on a client it comes in any state, since one the server sends as a client joins can overtake the welcome on its own channel. A handler that can't read a packet throws `MalformedPacketException`, and the session hands the packet to no other handler, drops it and counts it as it does its own.

```csharp
const byte SwarmChannel = Protocol.FirstGameChannel;

server.GamePacketReceived += (from, channel, payload) =>
{
    if (channel == SwarmChannel && server.FindPeer(from) is { IsReady: true } peer)
    {
        swarm.ReadAck(peer, payload.Span);
    }
};

foreach (NetworkPeer client in server.Peers)
{
    server.Transport.Send(client.Id, SwarmChannel, reliable: false, swarm.Write(client));
}
```

`LoopbackNetwork` is a whole session in one process, for tests and for a listen host's own connection. `ConditionedTransport` wraps any transport and treats what it sends the way a real link would: it holds packets for a latency plus jitter, loses a share of the unreliable ones, and keeps reliable ones in order. It takes time from the host and draws from an `IRandom`, so a run under loss repeats with a seed. `NetworkConditions.Poor` is 200 ms each way, 50 ms of jitter and 5% loss.

## Encoding

`BitWriter` and `BitReader` write and read packets bit by bit: a flag costs one bit, a value with a known range exactly the bits it needs, and a count or a delta as many bytes as its magnitude needs (`WriteVarUInt`, `WriteVarInt`). A float is sent rounded to a step (`WriteQuantized(value, 0.001f)` for thousandths), and `BitWriter.Quantize` rounds the same way, so the sender simulates exactly what the receiver gets.

A reader that runs out of data, or meets a value no writer produces, throws `MalformedPacketException`. A packet from the network is untrusted: the session catches it, drops the packet and counts it, and trusts nothing read before it.

## Identity

Two machines must mean the same thing by every index they exchange.

- **Assets.** `NetworkAssetRegistry` numbers every effect, ability, graph and networked scene the game can send, and the [codecs of custom effect data](effects.md#custom-data). Each is registered under a key the host chooses, the keys of each kind are sorted and numbered, and the kinds and keys are hashed. An engine integration keys on its own stable asset ids (Godot's resource UIDs, Unity's asset GUIDs), so renaming or moving a file changes nothing on the wire; a bare host keys on names. The registry is sealed before the first handshake and never changes after.
- **Entities.** `NetworkEntityId` is the id an entity is known by on every machine. The server assigns it as the entity spawns and sends it with the spawn. `IForgeEntity.NetworkId` returns `None` by default, which every entity is offline; a host that networks its entities overrides it with the id it was given.
- **Tags** already have net indices from the `TagsManager`. Discrete input events travel as them. `Protocol.HashOf(tagsManager)` is what the handshake compares.
- **Input actions** travel as slots of the `InputActionSet`, so both ends must list the same actions in the same order. `Protocol.HashOf(actions)` is what the handshake compares.

### Checksums

`EntitySimulation.Checksum(entity)` hashes an entity's whole simulation state into 64 bits that come out the same on every machine whose copy is in the same state. Another entity it refers to, an effect's source or a variable, counts by its `NetworkId`, or as local when it has none, so a server's and a client's checksum of the same entity agree. `WorldHistory.ChecksumAt` does the same for a whole world, where entities without ids count by their place. The server sends an entity's owner a narrower one each send, of what the owner predicts and can be put right on, to check its [prediction](prediction.md#checking-a-tick) against.

## Session

`NetworkSession` is one end of a session over a transport: the server, or a client. The host calls `Update(localTime)` once per tick, before simulating it.

```csharp
// Server.
var registry = new NetworkAssetRegistry();
registry.Register(AssetKind.Effect, "uid://b3k2...", burningData);
registry.Seal();

var clock = new SimulationClock(tickRate: 60);
var server = new NetworkSession(serverTransport, clock, registry, tagsManager, actions, sessionSeed: seed, maxClients: 4);
server.PeerJoined += peer => SpawnPlayerFor(peer);   // registers the player with peer.Id as its owner
var inputEvents = new TagContainer(tagsManager, [Tag.RequestTag(tagsManager, "input")]);

// Every tick:
server.Update(localTime);
server.TakeInput(clock.Tick, inputEvents);           // each client's command, to the entities it owns
EntitySimulation.Tick(entities, clock.Tick, clock.FixedDeltaTime);
server.Replication!.Send(clock.Tick);
clock.Advance();
```

```csharp
// Client.
var client = new NetworkSession(clientTransport, new SimulationClock(60), registry, tagsManager, actions);

// Every tick:
client.Update(localTime);
if (client.State == SessionState.Ready)
{
    ushort[] events = [.. collectedFrame.Events.Select(x => InputCommand.EventIndex(tagsManager, x))];
    client.SendInput(new InputCommand(client.Clock.Tick, collectedFrame, events));
    client.Clock.Advance();
}
```

A client with an entity of its own also predicts it, steering its clock with `ClockDilation`: see [Prediction](prediction.md).

### Handshake

A client connects and sends `Hello`: its protocol version, the hashes of its registry, its tags and its input action set, and the precision it rounds bodies to. The server answers `Welcome`, with the tick rate, its current tick and the session seed, or `Refused`, with why (`RefusalReason`: protocol version, asset registry, tags, input actions, body precision, or a full session). A refused client leaves once it knows why; the server disconnects one that hasn't after `RefusalLinger` (2 s). A client that never sends `Hello` is disconnected after `HandshakeTimeout` (5 s), and one that acknowledges none of the state it's sent of an entity after `AckTimeout` (30 s of simulated ticks) and at least ten copies of it, since the server keeps what it hasn't heard of and sends it again until then. One the transport can't send to goes the same way. An acknowledgement that takes longer than `MaxInputLead` (2 s) can come too late to count. A client whose clock runs at another rate than the server's leaves too. Being welcomed sets the client's clock to the server's tick and drops any input it recorded before. `SessionState` says where a client stands: connecting, handshaking, ready, refused or disconnected.

### Clock sync

Once welcomed, a client pings every `PingInterval` (100 ms). The server answers each `Ping` with a `Pong` carrying its tick, the newest input tick it has from the client and how many input ticks it holds ahead of the one it last ran. From the pings, `ClockSync` estimates the round trip and the server's tick:

- A ping that left at local time `t` and was answered when the server was at tick `s` says the server was at `s` at about `t + rtt / 2`. The server's tick at any later local time follows from that.
- Samples are noisy, since a packet held up by jitter reports a round trip it didn't have. The estimate keeps the last few samples and uses the one with the shortest round trip, the one least delayed by anything but the wire. `RoundTripTime` is the smoothed figure for display, `BestRoundTripTime` the one the estimate stands on, and `Jitter` how far the samples spread.
- `TargetClientTick(localTime, marginTicks)` is the tick a client's clock should be at: the server's estimated tick plus a round trip plus the margin. `ClockDilation` puts the clock there at the first estimate and then steers it a tick at a time, running a fixed step's ticks a little faster or slower rather than jumping (see [the clock](prediction.md#the-clock)).

### Input upstream

Each tick, a client adds its `InputCommand` to its `InputWindow` and sends the whole window, the last 8 ticks, in one unreliable packet. A lost packet costs nothing: the next one carries the same ticks again. The first command of a tick stands, here as on the server. The `Pong`'s acknowledgement drops the ticks the server already has from the window. Frames are written against the one before them (`InputCodec`), so a tick in which nothing changed costs a bit, and a tick in which only the aim moved costs the aim's movement; a frame read back is bit for bit the frame written, but for its events, which travel as the command's `Events`.

On the server, each client's `InputPlayoutBuffer` keeps the first copy of each tick and hands the simulation that tick's command in order. `NetworkSession.TakeInput` takes every client's command for a tick and submits it to the input of each entity the client owns; a host that maps clients to entities itself takes from `NetworkPeer.Input` directly. A tick that never arrived runs with the previous frame's held actions and no presses or releases, the same rule `EntityInput` applies to a tick nothing was submitted for. The client hears what its entities ran those ticks with, so what it [predicts](prediction.md) runs them that way too. The buffer reports whether the gap was a loss (a later tick had arrived) or lateness (nothing had), since the first is the link's fault and the second means the client's lead is too short. Its `Depth`, how many ticks ahead have arrived, goes back in the pongs: zero means late, a steady few is right, growing means the client runs too far ahead. A command more than `NetworkSession.MaxInputLead` (2 s, in ticks at the session's rate) past the tick last taken, or past the tick the client joined at, is dropped.

A command also carries its **view delay**, how far behind the tick its client showed the entities it mirrors. It's only a measure: the engine integration reads it when it tests a hit inside a lag compensation scope ([Hits on the network](lag-compensation.md)).

A command's **events** are discrete input events, identified by tags, for things like a menu choice that aren't held buttons. The server submits each to the input of the client's entity, whose input stage raises it as a Forge event with the entity as source and target, so an ability triggered by the tag activates as part of the entity's tick. The client submits it to the entities it predicts for the same tick, so the ability is predicted, and a correction that runs the tick again raises it again. `InputCommand.EventIndex` gives the index a tag travels as. A client can send any index, so `SubmitEvents` takes the tags clients may raise and skips the rest, along with indices that name no tag: a client can't trigger an ability meant for a server event.
