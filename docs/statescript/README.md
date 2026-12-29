# Statescript System

Statescript is a state-based scripting system for defining ability behaviors in Forge. Instead of writing C# classes that implement `IAbilityBehavior`, you create a **graph** of interconnected nodes that describes how an ability executes, what conditions it checks, and how long it stays active.

## Core Concepts

### Graphs

A **graph** is a collection of **nodes** connected by **ports**. Every graph has exactly one **Entry node** that starts execution when the ability activates. The graph may optionally have one or more **Exit nodes** that end execution immediately.

A graph is a **definition** (a flyweight). At runtime, each ability activation creates its own `GraphProcessor` with independent state through a `GraphContext`, so the same graph definition can be shared across multiple ability instances.

### Execution Model

Statescript uses a hybrid execution model:

- **Declarative**: State nodes declare "this should be the case while I'm active." A Timer node declares "I should be active for 3 seconds." When the condition is no longer satisfied, the node deactivates itself.
- **Imperative**: Messages flow through the graph synchronously. When the Entry node fires, its message propagates through conditions and actions in sequence.

Build the structure of a feature declaratively and keep imperative steps at its leaves. [Designing Graphs](https://github.com/gamesmiths-guild/forge-godot/blob/main/docs/statescript/designing-graphs.md) in Forge for Godot shows how, with graphs from its samples.

When the graph starts:

1. The **Entry node** emits a message through its output port.
2. That message travels through connections, reaching downstream nodes.
3. **Action nodes** execute instantly and pass the message forward.
4. **Condition nodes** evaluate and route the message to the True or False output.
5. **State nodes** activate when they receive a message and remain active over time. A message that reaches one already active is ignored, unless the node was built to [restart](nodes/state/README.md#retriggers).

Once all synchronous propagation is complete, only **state nodes** remain active. These nodes are updated each frame via `GraphProcessor.UpdateGraph(deltaTime)`, and on each fixed step via `GraphProcessor.FixedUpdateGraph(deltaTime)`. When a state node deactivates (e.g., a timer expires), it may emit messages that trigger further actions, conditions, or other state nodes.

What the graph only *shows*, such as an animation or a sound, waits for the presentation pass at the end of the frame, `GraphProcessor.Present()`, which shows the net change since the last pass. See [Simulation and presentation](nodes/state/README.md#simulation-and-presentation). In a networked game, what a graph shows reaches every client, and regions mark the parts that run only on clients or only on the server: see [Graphs on the network](../networking/statescript.md).

**The graph completes when no state nodes remain active**, checked once the message that ended the last one has reached every connection: a node it has yet to reach can start and keep the graph running. A node whose `OnDeactivate` throws has still ended, so the graph completes as usual and the exception propagates after.

### Message Propagation

Messages flow from output ports to input ports. This propagation is **synchronous within a single cascade**: when a node emits a message, all downstream nodes process it immediately, depth-first, before returning control to the emitting node.

A connection whose cascade stops the graph — an Exit node, or an ability ended along the way — ends the message there: the connections after it, and any further ports the same node was emitting, are not reached. A node whose own work stops the graph, such as a [CancelAbilityNode](nodes/action/cancel-ability-node.md) canceling the ability it runs for, emits nothing afterwards either. When the graph is started over from inside that cascade, whatever the stopped run had left to do does not carry into the new one. A `StartGraph` call made while the stop is still ending the run's nodes, or while a node's code is still running — a cue handler that ends the ability and activates it again as its cue applies — waits until the stop has completed, `OnGraphCompleted` has run and that code has returned, so the stopped run finishes its cleanup, such as removing that cue, before the new one begins. It is dropped if the graph was started again or stopped by then.

### Node Categories

| Category | Purpose | Behavior |
|-----------|---------|----------|
| **Entry** | Starts the graph | Emits a message when the graph starts. One per graph. |
| **Exit** | Stops the graph | Stops all execution when reached. Optional. |
| **Action** | Instant operation | Executes immediately and passes the message forward. |
| **Condition** | Branches execution | Evaluates a test and routes the message to True or False. |
| **State** | Maintains active state over time | Activates on input, remains active, deactivates based on internal logic. |

For detailed information on each node type, see the [Nodes](nodes/README.md) reference.

## Subgraphs

State nodes have **Subgraph** output ports in addition to regular Event output ports. Both emit a regular message when the state node activates, but the critical difference is what happens when a disable signal is sent:

- **Event ports (e.g., OnActivate)**: Downstream nodes are **independent** of the port's lifetime.
- **Subgraph ports**: Downstream state nodes are **owned by the port**. When a disable-subgraph signal is sent through the port, it forcefully deactivates any active state nodes reached through Subgraph connections.

When a state node deactivates, all of its Subgraph ports are automatically cleaned up. But custom state nodes can also control individual Subgraph ports independently while the node remains active, enabling patterns like switching between different active subgraphs.

For a deep dive, see [Subgraphs](subgraphs.md).

## Variables and Data

Graphs define **variables** that hold mutable state during execution. Variables are scoped to a single graph execution instance.

Nodes read data through **input properties** resolved at runtime by **property resolvers**, which can pull values from:

- **Graph variables**: Mutable values local to this graph execution.
- **Shared variables**: Entity-level values accessible by all graphs on the same entity.
- **Attributes**: Entity attribute values.
- **Tags**: Whether the entity has a specific tag.
- **Activation context**: Data passed when the ability was activated.
- **Input**: An entity's input in the current tick: buttons, axes, vectors and aim.
- **Comparisons**: Boolean expressions composed from other resolvers.
- **Constants**: Fixed values embedded in the graph.

For details, see [Variables and Data](variables.md).

### Unbound Inputs

An input property that was never bound has an empty `BoundName`, and nodes read that emptiness as a state of its own. Two different kinds of input are both loosely called "optional", and the node docs distinguish them:

- **Falls back to a default.** An unbound `Entity` resolves to the ability context's owner; an unbound `Level` resolves to the context level. The unbound result is reachable another way too (by binding the owner or level resolver explicitly), so nothing is lost by always binding these.
- **Means "absent".** An unbound `Source` on a grant node means the grant has *no* source, not "the owner". An unbound cue `Magnitude` suppresses the cue's whole parameter set rather than passing zero. No binding can express this: an object resolver returning `null` is indistinguishable from a bound value, and the value lane (`Variant128`) has no `null` at all.

Inputs of the second kind are declared with `IsOptional: true` on their `InputProperty`, which is the authoritative marker. Tooling uses it to offer an explicit way to leave the slot unbound — in the Godot editor, a `(None)` entry at the top of the input's resolver dropdown — and to leave a freshly created slot unbound instead of seeding it with a default resolver.

When a filter needs three states rather than two, use a separate explicit flag instead of overloading absence. `GetAbilityHandleResolver` pairs its optional source with `exactSourceMatch`: no source matches any granting source, no source plus `exactSourceMatch` matches only grants made without a source, and a bound source plus `exactSourceMatch` matches only that source's grant.

## Ability Integration

Statescript integrates with the Abilities system through `GraphAbilityBehavior`:

1. When the ability **activates**, the graph starts processing.
2. Each frame, `OnUpdate(deltaTime)` drives `GraphProcessor.UpdateGraph(deltaTime)`; each fixed step, `OnFixedUpdate(deltaTime)` drives `GraphProcessor.FixedUpdateGraph(deltaTime)`.
3. When the graph **completes** or an **Exit node** is reached, the ability instance ends.
4. If the ability is **canceled**, the graph is stopped and all active nodes are disabled.

```csharp
var graph = new Graph();
// ... build graph with nodes and connections ...

var behavior = new GraphAbilityBehavior(graph);
```

For typed activation data:

```csharp
// DashData is your own activation data type, e.g. public record struct DashData(float Distance, float Speed);
graph.VariableDefinitions.DefineProperty("Distance",
    new AbilityActivationDataResolver(typeof(DashData), nameof(DashData.Distance)));

graph.VariableDefinitions.DefineProperty("Speed",
    new AbilityActivationDataResolver(typeof(DashData), nameof(DashData.Speed)));

var behavior = new GraphAbilityBehavior<DashData>(graph);
```

For full details, see [Ability Integration](ability-integration.md).

## Snapshots

A graph run can be taken as a snapshot and put back later, which is what rollback and replay build on. `GraphProcessor.CaptureSnapshot()` returns a `GraphSnapshot` holding which state nodes are running, a copy of every node context and of the graph variables, the count that numbers activations, and what the run was started with: its shared variables, activation context, random and completion callback. `GraphProcessor.RestoreSnapshot(snapshot)` puts the run back as it was.

```csharp
GraphSnapshot snapshot = processor.CaptureSnapshot();

processor.FixedUpdateGraph(fixedDeltaTime); // The run moves on...

processor.RestoreSnapshot(snapshot); // ...and is back where the snapshot was taken.
```

- **A restore is silent.** No node activates or deactivates, nothing is emitted, and `OnGraphCompleted` isn't called, whether the restore starts the run again, ends it or changes it. The presentation pass then shows only what changed, and the cues of running Cue nodes follow the restore: those it ends are removed and those it brings back are applied again.
- **The same steps run the same way again.** Restored activations keep their ids, and new ones are numbered on from where the snapshot was taken. `GraphContext.UpdateStamp` counts on rather than going back, since values are cached against it.
- **A snapshot never changes.** It holds copies, and each restore copies them again, so one snapshot can be restored any number of times.
- **Only the graph comes back.** Entities, effects, attributes and engine objects are referenced, not copied. Shared variables belong to the entity, which every graph it runs shares, so they aren't part of a graph snapshot either; an [entity snapshot](../rollback.md) brings them back with the rest of the entity.
- **A snapshot goes back into the processor that took it.** Activation ids, stamps and what node contexts point at belong to that processor's run, so restoring it into another processor throws, even one running the same graph.
- **Snapshots are taken and restored by the host, between updates.** Doing either from inside a node, an update, a message delivery or a presentation pass throws.

Nodes stay correct across a restore by keeping their run state in their node context and letting go of what they hold outside the graph. See [Writing rollback-safe nodes](nodes/state/README.md#writing-rollback-safe-nodes).

An [entity snapshot](../rollback.md) takes one of every graph the entity's abilities run, along with the rest of the entity.

## Loop Detection

Statescript graphs must be **acyclic**. The framework validates this at graph construction time and rejects connections that would create loops.

## Documentation

- [Nodes](nodes/README.md): Detailed reference for all node types and their ports.
- [Subgraphs](subgraphs.md): Deep dive into subgraph lifetime, patterns, and common pitfalls.
- [Variables and Data](variables.md): Variables, shared variables, and property resolvers.
- [Property Resolvers](resolvers/README.md): Built-in resolver reference.
- [Custom Resolvers](custom-resolvers.md): Creating custom property resolvers to expose game-specific data.
- [Ability Integration](ability-integration.md): Connecting Statescript graphs to the Abilities system.
