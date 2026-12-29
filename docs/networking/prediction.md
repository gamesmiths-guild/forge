# Prediction

A client predicts the entities it owns: it runs their ticks ahead of the server from its own input, so its player answers at once instead of a round trip later. Each state packet from the server checks a tick against what the client predicted for it, and where the server's word differs, the client rolls its entities back, makes them what the server says and runs the ticks since again. This page covers what a client predicts, how a tick is checked, what a correction does, and what stays the server's. [Spawning](spawning.md) covers the spawns a predicted entity's graphs make.

## What a client predicts

An entity the server spawned for a client's peer, the client's player, isn't a mirror on that client, and neither is a networked entity its graphs spawn, which the client makes ahead of the server ([Spawning](spawning.md)). `ReplicationClient.Predicted` lists them. The host makes it as the scene makes it, with its body where the server's was as the server registered it (`IReplicationHost.SpawnPredicted`), and runs its setup once the replication has bound it (`ReplicationClient.Spawned`), so the setup runs where the server's did and an ability it activates that the client doesn't predict is refused. It starts at the tick the server's began from, so what its setup starts, such as a periodic effect, falls on the server's ticks. That holds while the tick is in the client's history (`PredictionTimeline.Capacity` ticks): one spawned further back starts as far back as the history reaches, and what its setup started may fall a tick apart from the server's and be corrected. The ticks from there on run here with the input the server's ran them with: the command this client sent, or what the server says it had instead. For those the server has yet to run, that's this client's commands if `TakeInput` hands them out, and otherwise what the entity held last, so a player that respawns with a key held moves right away. Its attribute sets are made with it, before binding, which takes its attributes as they are: one added later doesn't follow the server. It isn't torn down: its abilities, effects and input are live. Other clients mirror it as any entity. Placed entities are never a client's, and a listen host's own player runs on the server, so neither is predicted.

The host doesn't advance a predicted entity itself. `Predict` advances them all, once per tick the client's clock simulates, every one beginning the tick before any advances, so one reading another's input sees this tick's frame, and records how each tick left them, `PredictionHistoryTicks` back (by default and at most as many as input may lead the server, `NetworkSession.MaxInputLead`):

```csharp
ReplicationClient mirror = client.Mirror!;
var dilation = new ClockDilation();

// Every fixed step:
client.Update(localTime);                           // packets arrive and put predicted entities right
DilatedStep step = dilation.Steer(client.Clock.Tick, client.ClockSync, localTime, client.ServerInputDepth);
client.Clock.Set(step.FirstTick);
player.Input!.Submit(collectedFrame);

for (int i = 0; i < step.Ticks; i++)
{
    mirror.Predict(client.Clock.Tick, client.Clock.FixedDeltaTime);
    InputFrame current = player.Input.Current;
    ushort[] events = [.. current.Events.Select(x => InputCommand.EventIndex(tagsManager, x))];
    client.SendInput(new InputCommand(client.Clock.Tick, current, events));
    client.Clock.Advance();
}
```

That's for a client that predicts one entity. `TakeInput` hands the input to every entity the client owns that has one, so each other one it predicts gets the same frame and events too.

Input events go into the frame with `player.Input.SubmitEvent(tag)` before `Predict`, and the command carries their net indices (`InputCommand.EventIndex`). A command carries at most `InputCodec.MaxEventsPerCommand` events, so submit no more for a tick and hold the rest for the next: a tick predicted with more can't be sent. The player's input stage raises them, so an ability they trigger is predicted, and a correction that runs the tick again raises them again. Submit and send only events the server lets clients raise (the `raisableEvents` of `TakeInput`): one the server skips is predicted wrong until the server says so, and costs a correction.

A tick the clock skipped runs first, with the input held and no presses or releases, as the server runs a tick whose input never arrived.

Before the clock sync's first estimate the client's clock is still at the server's tick, so input it sent would arrive after the server ran it. `Predict` does nothing until then, and the entity follows the server, run with what was last held up to each state packet's tick.

## The clock

The client's clock runs about a round trip and a margin ahead of the server's, so the input it sends for a tick arrives before the server runs that tick. `ClockDilation` steers it toward `ClockSync.TargetClientTick` a tick at a time:

| The clock is | A fixed step simulates |
|---|---|
| Within `ToleranceTicks` (1) of its target | One tick. |
| Behind | Two ticks, at most every `StepsPerCatchUp` (2) steps: input that arrives late runs with what was last held, so the client catches up fast. |
| Ahead | No tick, at most every `StepsPerAdjustment` (10) steps: running ahead only adds latency, so it slows down gently. |
| At its first estimate, as the client joins, or more than `JumpTicks` (30) behind, as after a stall | One tick, from the target: a client behind it sends input too late to be run, and the ticks a jump skips run on both machines with what was last held. |
| More than `JumpTicks` ahead | No tick, every step, until it's within them: the ticks behind the clock were simulated and their input sent, so it never goes back. |

The margin is `MarginTicks` (2), and a tick more while the server's last pong said it holds none of the client's input.

## Checking a tick

Every send, the server sends an entity's owner a **prediction checksum** of the entity as the tick left it: its attributes, its tags and the tags blocking its abilities, the effects the owner hears of, the abilities the [asset registry](README.md#identity) lists with the runs the owner predicts and whether each is granted permanently and waits to answer its trigger's tag, and its random. Times count in whole ticks. Shared variables, input, and state outside Forge aren't in it, since they aren't sent and couldn't be put right. The body is compared on its own: within one step of its [quantization](replication.md#what-replicates) on each axis counts as the same, since a body put back can settle that far off at a contact.

The client hashes its record of that tick the same way. When they agree, the tick is confirmed (`Confirmations`). When they don't, or the server says an effect landed from elsewhere, or that a tick ran without the client's input and the client ran it otherwise, the client corrects its entities.

## A correction

1. Every entity the client predicts rolls back, as one, to the packet's tick, or to an earlier tick that an effect from elsewhere came after, or that a run started or ended after otherwise than on the server, or to the one before the first tick the server ran otherwise without its input, or to the first tick a change to the tags blocking its abilities, or to the abilities waiting to answer their trigger's tag, not checked yet, came after where it has others than the server's change left. A spawn made after that tick goes to limbo until the tick it was made in runs again ([Spawning](spawning.md)).
2. What came from elsewhere and an entity lacks goes in at the tick each came after: first the base tags blocking abilities that a change there had lifted, so they refuse nothing a run starts, then the ends of the runs the server had ended or never had, then the effects, then the abilities as the server had them after that tick, then the runs, then the rest of each change to the tags blocking abilities. Last, each ability with a `TagPresent` trigger whose tag is there waits to answer it, or has answered it, as on the server after that tick. Then the ticks run again to the packet's. A run goes in as the server started it: the ability activates here, at the level it had there then and on the target the server's run has. Its cooldown, cost, tags and inhibition don't refuse it, as the server let it start.
3. At the packet's tick, each entity the packet checks becomes what the server says: its body, unless within a step; its base values and ranges; the effects from elsewhere as the server has them now, the ones gone going; the runs the server ended or never had, cancelled; and its own effects that the owner hears of. One the server has and the client lacks is taken in, one the client predicted that the server never applied goes, and the rest take the server's level, set-by-caller values, attribute snapshots, [custom data](effects.md#custom-data) unless its type isn't registered, stacks, time and executions. Then its [abilities](#its-abilities), its tags, and the tags blocking its abilities: one the server has that nothing gives the entity here becomes a base tag, as one the server's own code added, and a base tag the server lacks goes. Then which abilities wait to answer their trigger's tag. Last, each attribute's current value: what the server's has beyond what the entity's effects make it here stays on the value, below what the entity predicts from then on, until a later correction.
4. The ticks since run again, each with the input it first ran with.

The server compares the input each entity ran a tick with to the command its owner sent for that tick, and tells the owner of every tick where they differ, with the input the entity had. The client runs those ticks again with it. That's how a tick runs again as it did there when every packet with its command was lost or came too late: with what was held before, and no presses, releases or events. So a press the server never got does nothing here either: an ability it started goes, and one it ended goes on where it was. The same goes for what the server's host submits to an entity on its own, for an entity it gives none of the client's input, and for an event the server doesn't let clients raise.

`Corrections` counts them, `LastCorrectionTicks` says how many ticks the last one ran again, and `Corrected` is raised after each with every predicted entity in the world, so what shows each can ease from where it was shown to where it is. One that an exception stopped part way, from a node or a cue handler, is neither counted nor raised, and the exception comes out of the session's update. A frame submitted for a tick not simulated yet, as in a step the clock waited through, is kept across a correction.

What the entity shows changes only by the net change. `OnAbilityActivationFailed` isn't raised for a refusal in the ticks a correction runs again. An executed cue plays only if the ticks hadn't played it: one they played stays silent, even when it comes in another tick now, and one in a run the client hears of later plays as the correction ends. A persistent cue taken off and put back on the same target shows nothing, or an update when it came back with other parameters. The [presentation pass](../simulation.md#presentation-pass) shows what changed in what the graphs run. A presentation action that shows something as it executes, such as a sound played once, reads `GraphContext.IsCorrecting` and shows nothing while it's true. It's false for an action the ticks execute only now, by the same rule.

## What the owner predicts

The owner predicts what the entity's own tick does. What comes from elsewhere stays the server's:

| What | On the owner's machine |
|---|---|
| Its input, its movement, and the abilities its own tick activates, from an input binding or a trigger its own tick sets off, with their graphs | Predicted. |
| Effects its own tick applies to it: costs, cooldowns, a dash's speed | Predicted, executions included. |
| Effects from elsewhere: another entity's, an area's, the host's between ticks | The server's, taken in at the tick they landed after. Their duration, modifiers, tags, components and cues run here, and their executions don't: what an execution does to base values arrives as base values. Damage and death are always the server's. |
| Effects it applies to other entities | Refused: other entities are mirrors. Their executed cues show at once, and the server's don't show again ([Showing a hit at once](lag-compensation.md#showing-a-hit-at-once)). |
| A run of an ability it predicts, started from elsewhere: by another entity's event, or a trigger an effect from elsewhere sets off | Taken in at the tick it started after, then predicted. What it showed in the ticks a correction ran again doesn't show. |
| A presentation action a run it predicts executes outside its own tick, as from a listener for an event only the server raises | The server's. It arrives and shows once, in a copy of the run that runs nothing else, since the owner's own run never executes it. What the action's branch changes arrives as the entity's state. A run it took in from elsewhere doesn't bring these: of that run, only its start and end arrive. |
| A `ServerOnly` ability, a coded behavior that isn't an [`ISnapshotAbilityBehavior`](../rollback.md#coded-behaviors) | The server's. A graph's run shows as a copy, as it does on a mirror ([Graphs on the network](statescript.md)). Activating one here fails with `AbilityActivationFailures.ServerOnly`. |
| An ability granted from elsewhere, taken away or changed: by the server's own code, an effect, or `TryGrantAbilityAndActivateOnce` | The server's, taken in at the tick it came after ([Its abilities](#its-abilities)). |
| An `Authority` action node | Skipped: the graph goes on as if it had run. |
| A [`ServerOnly` region](statescript.md#regions) of a graph it predicts | Not run: no link is followed into it, and the checksum leaves out its nodes and the graph variables they write as outputs, whatever else writes them too. What it does is the server's: the effects, cues and spawns it makes and the runs it starts reach the owner as those from elsewhere do. |
| The other entities and the world | Mirrors, shown behind the server. The predicted body moves against them where they're shown. |

An effect counts as from elsewhere when it lands while the entity isn't advancing through its own tick, or comes from what the owner doesn't predict: a `ServerOnly` ability or region, another networked entity's ability, or what an effect sets off as it lands on another networked entity. That holds even when the entity's own tick sets it off, as with an enemy's thorns or a life steal. One applied before the entity's first tick is part of how it starts, which the owner's copy runs too as the host makes it. A run counts the same way, by when it started.

### Activation data

A run the owner takes in starts with the server's target and magnitude, and with its [activation data](../abilities.md#strongly-typed-activation-data) when its type is one the registry knows. Say how each type travels, on every machine, under a key that means the same everywhere:

```csharp
registry.Register(
    AssetKind.ActivationData,
    "blow",
    ActivationDataCodec.For<BlowData>(
        static (writer, blow) =>
        {
            writer.WriteVarInt(blow.Force);
            writer.WriteString(blow.From);
        },
        static reader => new BlowData((int)reader.ReadVarInt(), reader.ReadString())));
```

The data reaches the behavior as it does on the server: typed for an `IAbilityBehavior<TData>`, or as the context's `UntypedData` when an event raised without its type started the run. The rules are those of an effect's [custom data](effects.md#custom-data): the type registered is exactly the one the ability is activated with, and data of a type nothing is registered for stays on the server, so the run starts here without it.

The data is written as the run starts, before its behavior has it, so changing the object afterwards changes nothing here, and each start here reads an object of its own. A run that started before its entity was registered with the server has its data written in the next `Send`, as it is then. One that goes on in another session keeps the data as it was first written, so the codec that wrote it reads it again there. If writing it throws, only that run goes without its data, and the exception comes out of the server's next send, even if the run is over by then.

The server can't tell which runs the owner started itself, so each run of a registered type goes with its data, until the owner has heard of it. Keep the data small. Data that only an input binding of the owner's builds needs no codec, unless the server may start a run the owner doesn't.

## Its abilities

The server tells an entity's owner which abilities the entity has. It doesn't matter what granted one: an effect of any [visibility](effects.md), the server's own code, a graph, or a single activation. The owner has each at the server's level, from the server's source, inhibited or not as it is there, and in the order they were granted, so it can use an ability as soon as it hears of it. It also knows whether a permanent grant is among them, so `RevokeAbility` in the entity's own tick takes away the same as on the server.

What the entity's own tick grants or takes away is predicted, as its effects are. Where the server says otherwise, a correction makes the abilities the server's from the tick they changed after: a missing one is granted, raising `OnAbilityGranted`, and one the server doesn't have is cleared, with its runs canceled. The owner's copy can still grant the entity what it starts with, as the server's does. What the client's own code grants or clears afterwards doesn't last: that's for the server to do.

An ability the [asset registry](README.md#identity) doesn't list can't be named, so nothing is said of it: each machine has the ones it granted itself, and the checksum leaves them out. Leave an ability out of the registry to keep it from its player.

## Coded behaviors

A coded behavior predicts as a graph does when it takes part in rollback, as a [`RollbackBehavior<TContext>`](../rollback.md#coded-behaviors) does. It runs on the server and on its owner's client alike, and a correction runs its ticks again, so it keeps to the rules a graph's nodes keep:

- **Gameplay only through Forge:** effects, tags, attributes and events, which replicate and roll back. Not fields of the entity or the engine's objects, which don't.
- **What it shows only through cues,** which play once and follow corrections by their net change.
- **Spawns through the server:** an entity a client may predict through [Spawning](spawning.md), a projectile through [Shots](shots.md).
- **Input from the entity,** its `Input`, which carries the tick's frame on both machines, never a device.
- **Time in fixed steps,** counted in `OnFixedUpdate`, never the frame's.
- **Randomness from the entity's seeded `Random`,** which the server and the owner start alike each tick. What only the server runs, as a `ServerOnly` ability or another entity's hit, draws from a sequence of its own, so it leaves the owner's rolls alone.
- **Its state in its context,** so a restore puts it back.

## Limits

- What a run is doing isn't put right. The server says which runs there are, so one it never had, as when something only the server knows of refused it, is taken back here, even if it's over by then, and one only it had, or that ended here first, starts here from its first node. One taken back still runs for the tick that starts it, which another ability that counts while it runs keeps. One that starts and ends within a single tick on the server isn't told of, and counts as one it never had. If it keeps ending here before a tick agrees, each new start waits twice as long as the last. A run both have that went another way here corrects through what it changes. It also keeps the magnitude and data it started with here: of several runs of an ability started in one tick, each goes with the server's nearest in magnitude, and of those as near, one whose data travels as the server's did. If no packet came for longer than the client remembers, only one with the same magnitude and data does. A run at a target the client doesn't have yet runs here with none, and starts again with the target once the client has it.
- A run that reads other entities, through an overlap or a query, finds them where this client shows them, behind the server, and what it finds and keeps isn't put right (a hit is tested on the server as this client saw it: [Hits on the network](lag-compensation.md)): while it differs from the server's, every packet corrects the entity. Make such an ability `ServerOnly`, as one that spreads fire to whoever is near.
- A run taken in starts without its activation data when the registry doesn't know the data's type, or writing it threw ([Activation data](#activation-data)).
- A predicted graph that goes on from a `ServerOnly` region, through a link out of it or a variable it writes, goes on only on the server, and isn't put right. Keep such a region a dead end, or make the ability `ServerOnly`.
- Shared variables and state outside Forge aren't checked.
- An effect from elsewhere that the owner doesn't hear of, `ServerOnly` or unlisted, changes what the owner predicts without the owner seeing why, which takes a correction as it starts, changes and ends. In between, the owner has the values its modifiers make, as one sum each: where a modifier is a percentage or an override, a change to what it works on takes a correction too. Its tags, and the abilities it blocks, reach the owner as base tags, as those of a `ServerOnly` ability's run do, so the owner doesn't predict a blocked ability. The abilities it grants are the owner's too. Let the owner hear of such effects.
- The owner tells grants of one ability from different sources apart by the source's `NetworkId`, by the spawn it predicts that is the source, or by the tick or setup that granted them and their order in it. Without an id or such a spawn, it has to guess when one tick or setup grants several on the server and only some of them on the owner's machine, or when your code grants them on both outside the entity's ticks. Give such sources the same `NetworkId` on both.
- An effect whose magnitude reads an entity the owner doesn't have goes on with what it last read there, and reads zero if it never did, as it does for an attribute the owner doesn't have. The rest of the magnitude is worked out as always. Where the result differs from the server's, a correction gives the owner the server's value: one for each change to what it reads. Keep the source in range, or have the magnitude take a snapshot, whose value the server sends.
- An effect applied to a new entity before its first tick by something other than its setup reaches the owner only if the owner hears of it, through the first correction.
- A body that was put right goes on from the server's body as sent, rounded to the session's body precision.

## The wire

For an entity's owner, an effect's "what it is" says whether it landed from outside the entity's ticks and, if so, how many ticks before the packet's it landed after. The entity's abilities go as each change the owner hasn't acknowledged, numbered: the tick it came after, the numbers of the abilities gone, and each ability that's new or changed. Each has a number of its own on the entity, and goes with its index in the registry and the id of its source, or whether it has one that isn't networked, only when it's new or its source gets an id. The key of a spawn the owner predicts goes with that id, so an ability the spawn granted is known before the spawn's id is. With any other source but the entity itself go the tick that granted the ability, unless that came from outside the entity's ticks, and which of that tick's grants of it this was. Its level follows, then whether it's inhibited and still runs, whether it's granted permanently, whether anything else the owner has too grants it and is inhibited, the same for what the owner doesn't have, such as an effect it doesn't hear of, and whether it waits to answer its trigger's tag. When the server no longer holds what the owner last acknowledged, the first change carries every ability. A run the owner has too goes as its start and its end alone, whatever its behavior: a number of its own, then, once it ended, the tick it ended after, and, until the owner has acknowledged its start, whether it started from elsewhere, the number of its ability, its target's id, the level it started at, its magnitude, the tick it started after, and whether it has activation data and that can travel, which then follows: the codec's index in the registry, how many bits the data takes, whether it came typed, and what the codec wrote. The server notes them as each tick is over, whatever its send interval, so the owner hears of every run that outlasts a tick. The spawn of the owner's entity carries the body the server's had as it was registered, unrounded, and either, for one a graph spawned, its [spawn key](spawning.md#the-wire), or how many ticks the server's has run. The entry ends with the ticks since what the owner acknowledged that the entity ran with other input than its owner's command, then the prediction checksum. The first is a flag for whether `TakeInput` handed out the tick's input, another for whether there are any such ticks, and when there are, how many stretches of them there are and, for each, how far back it ends, how many ticks before that it began, the input frame of its first tick, which the others held, and that tick's events, as a count and each one's tag index. The second is a flag for whether the server could take a checksum, and its 64 bits. The runs the owner predicts, the cues its own tick executed and the persistent cues it shows itself go only to everyone else, but for the actions such a run executed outside the owner's tick, which go to the owner too.
