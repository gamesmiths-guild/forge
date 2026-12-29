# Subgraphs

Subgraphs are the most important concept to understand in Statescript. They establish parent-child lifetime relationships between state nodes, ensuring automatic cleanup when a parent deactivates. If you understand subgraphs, you understand how Statescript manages complexity.

For an overview of the Statescript system, see the [Statescript overview](README.md).

## What Is a Subgraph?

A **subgraph** is the set of nodes reachable through a **Subgraph port**. The ownership relationship lives at the **port level**: a Subgraph port owns the downstream nodes connected to it. When a disable-subgraph signal is sent through a port, everything activated through that port is forcefully disabled.

The default state node layout includes one Subgraph port at index 3, but custom state node subclasses can define additional Subgraph ports. Each Subgraph port owns its own independent downstream subgraph.

Because a state node owns all of its Subgraph ports, when the node deactivates, every Subgraph port receives a disable signal and every downstream subgraph is cleaned up. But while the node is active, each Subgraph port can be controlled independently: a custom node can activate one subgraph, disable it, and activate another, all without the node itself deactivating.

For example, a node that switches between two combat stances could have two custom Subgraph ports. While the node is active, it activates the subgraph for the current stance and disables the other. When the node deactivates, both subgraphs are cleaned up regardless of which one was active.

## Subgraph Port vs. OnActivate Port

Every state node has both an **OnActivate** port (Event port) and a **Subgraph** port. Both emit a regular message when the state node activates. The critical difference is what happens when a disable signal is sent:

| Port | Regular Messages | Disable-Subgraph Signal |
|------|-----------------|-------------------------|
| **OnActivate** (Event port) | Yes | Not propagated |
| **Subgraph** (Subgraph port) | Yes | Propagated to downstream nodes |

- **OnActivate** → downstream nodes are **independent siblings**. They outlive the port and must manage their own lifetime.
- **Subgraph** → downstream nodes are **owned by the port**. They are automatically disabled when the parent node deactivates.

The distinction is made where the disable signal *starts*: a node that deactivates on its own sends it through its Subgraph ports only. A node that *receives* the signal forwards it through every one of its output ports, event ports included, so once a node is inside a subgraph its whole downstream tree goes with it, however the links inside are wired. Chaining `A → OnActivate → B → OnActivate → C` under a Subgraph port is therefore fine: `B` and `C` are still torn down with the subgraph. Only a chain hanging off the OnActivate port of a node that ends *itself* — the root of a graph, a timer running out — survives that node.

```mermaid
flowchart LR
    Timer["Timer<br/>runs out on its own"] ==>|Subgraph| A["A"]
    A -->|OnActivate| B["B"]
    Timer -->|OnActivate| C["C"]
    A -.- Torn["A and B are torn down<br/>with the Timer"]
    C -.- Kept["C keeps running"]
```

### Example: The Difference in Practice

```csharp
// Build a graph where a timer spawns two child timers
var graph = new Graph();
graph.VariableDefinitions.DefineVariable("parentDuration", 3.0);
graph.VariableDefinitions.DefineVariable("childDuration", 10.0);

var parentTimer = new TimerNode();
parentTimer.BindInput(TimerNode.DurationInput, "parentDuration");

var ownedChild = new TimerNode();    // Connected to Subgraph port
ownedChild.BindInput(TimerNode.DurationInput, "childDuration");

var independentChild = new TimerNode(); // Connected to OnActivate port
independentChild.BindInput(TimerNode.DurationInput, "childDuration");

graph.AddNode(parentTimer);
graph.AddNode(ownedChild);
graph.AddNode(independentChild);

// Entry → parent timer
graph.AddConnection(new Connection(
    graph.EntryNode.OutputPorts[EntryNode.OutputPort],
    parentTimer.InputPorts[StateNode<TimerNodeContext>.InputPort]));

// Parent → owned child (through Subgraph port)
graph.AddConnection(new Connection(
    parentTimer.OutputPorts[StateNode<TimerNodeContext>.SubgraphPort],
    ownedChild.InputPorts[StateNode<TimerNodeContext>.InputPort]));

// Parent → independent child (through OnActivate port)
graph.AddConnection(new Connection(
    parentTimer.OutputPorts[StateNode<TimerNodeContext>.OnActivatePort],
    independentChild.InputPorts[StateNode<TimerNodeContext>.InputPort]));
```

After 3 seconds:

- The **parent timer** deactivates naturally.
- The **owned child** (connected via Subgraph) is **forcefully disabled**, even though its 10-second timer hasn't elapsed.
- The **independent child** (connected via OnActivate) **keeps running** for its full 10 seconds.

This is the fundamental rule: **Subgraph ports own the lifetime of their downstream nodes. Event ports do not.**

## The Disable-Subgraph Signal

A disable-subgraph signal can be sent in two ways:

1. **Node deactivation**: When a state node deactivates (for any reason), disable signals are sent through **all** of its Subgraph ports automatically. This is the most common case.
2. **Manual port control**: A custom state node can call `EmitDisableSubgraphMessage()` on a specific Subgraph port while the node is still active, disabling just that port's downstream subgraph.

Once the signal is sent, it cascades through the subgraph:

1. **Active state nodes** downstream receive the signal: their `BeforeDisable` is called (which fires `OnDeactivate`), the signal goes on through every one of their output ports, and then `AfterDisable` completes the cleanup.
2. **Action and condition nodes** that previously executed receive the signal and propagate it further through their output ports, but take no other action (they have no persistent state to clean up).
3. **Already-inactive state nodes** are safely skipped. The signal only affects nodes that are currently active.

This cascade ensures complete cleanup regardless of nesting depth. A node whose teardown throws along the way still keeps the signal going to the rest, so nothing is left running under what was disabled, and the first exception propagates once the cascade is done.

### The Entry Node's Subgraph Port

The Entry node's output port is a **Subgraph port**. This means the entire graph is itself a subgraph of the entry point. When `GraphProcessor.StopGraph()` is called, a disable-subgraph signal propagates from the Entry node, cleaning up every active state node in the graph. No state node starts while the stop is under way: a message that would start or restart one is ignored, so nothing is left running once it completes. A node that throws as it is ended keeps neither the rest from ending nor the stop from completing: the first exception is rethrown once it has.

## Retriggering a Parent

A message that reaches an active state node is a [retrigger](nodes/state/README.md#retriggers), and it is ignored unless the node was built to restart. When a parent restarts, its Subgraph port emits again, but no disable signal is sent first: the subgraph is **retriggered, not rebuilt**. Its nodes are still active, so each one follows its own rule — most ignore the message and keep running, and those built to restart start over too.

This is what keeps a restart cheap. Refreshing a buff with a restarting [EffectNode](nodes/state/effect-node.md) leaves the looping sound in its subgraph playing rather than cutting and restarting it. A node whose subgraph genuinely depends on what its restart replaces disables that subgraph itself before restarting, so the subgraph comes back fresh when the port emits.

## Common Patterns

### Timed Behavior with Cleanup

A parent timer owns a child subgraph. When the parent expires, the child is cleaned up automatically:

```
Entry → Timer(5s)
            ├── Subgraph → Effect(buff)
            │                    └── Tick(1s) → [execute pulse cue]
            └── OnDeactivate → [play end animation]
```

The buff is an infinite effect, so the timer alone decides how long it lasts. The `Effect` node holds it from the moment the parent timer starts, and the cue pulses inside the subgraph. When the 5-second timer expires, the buff is removed, the child tick is disabled and the OnDeactivate path plays the end animation.

### Branching Within a Subgraph

Condition nodes inside a subgraph route the message to different paths, but the entire subgraph is still owned by the parent:

```
Entry → Timer(3s)
            └── Subgraph → Condition(is health > 50?)
                                ├── True → Tick(2s) → [apply strong effect]
                                └── False → Tick(1s) → [apply weak effect]
```

Whichever branch activates, the resulting timer is part of the parent's subgraph and will be cleaned up when the 3-second parent timer expires.

### Sequential Phases

Use OnDeactivate to chain phases where each phase owns its own subgraph:

```
Entry → Timer(WindUp: 1s)
            └── OnDeactivate → Timer(Active: 3s)
                                     ├── Subgraph → [Damage Loop]
                                     └── OnDeactivate → Timer(Recovery: 2s)
```

Each phase's subgraph is independent. The damage loop is cleaned up when the Active phase ends, and the Recovery phase starts.

### Nested Subgraphs

Subgraphs can nest arbitrarily deep. Each level adds a layer of lifetime management:

```
Entry → TimerA(10s)
            └── Subgraph → TimerB(5s)
                                └── Subgraph → TimerC(2s)
                                                    └── Subgraph → [repeating action]
```

- If **TimerA** deactivates: TimerB, TimerC, and the Action are all disabled.
- If **TimerB** deactivates naturally (after 5s): TimerC and the Action are disabled, but TimerA continues.
- If **TimerC** deactivates naturally (after 2s): only the Action's subgraph scope ends. TimerB and TimerA continue.

### Custom Subgraph Port Control

Custom state nodes can define additional Subgraph ports and control them independently while the node remains active. This is one of the most powerful patterns in Statescript.

When defining extra Event or Subgraph ports for these nodes, assign explicit labels with `CreatePort<T>(index, "Label")`. Editor integrations use those runtime labels when rendering custom ports.

For example, a combat stance node could have two Subgraph ports, one for each stance. While active, the node switches between stances by disabling one subgraph and activating the other:

```
Entry → StanceNode
             ├── SubgraphA → [Aggressive Stance Effects]
             └── SubgraphB → [Defensive Stance Effects]
```

When the stance node starts, it activates SubgraphA. When a stance switch is triggered (e.g., via a condition in `OnUpdate`), the node calls `EmitDisableSubgraphMessage()` on SubgraphA to clean up the aggressive effects, then calls `EmitMessage()` on SubgraphB to activate the defensive effects. The node itself never deactivates during this transition.

When the stance node finally deactivates, all Subgraph ports are cleaned up automatically, disabling whichever stance subgraph was active at that point.

This pattern is possible because **ownership lives at the port level**. Each Subgraph port independently manages its downstream nodes, and the node's custom logic decides when to activate and deactivate each port.

## Important Behaviors

- **OnDeactivate always fires** regardless of deactivation reason (natural completion, abort, or disable-subgraph cascade). Use it for cleanup logic that must always run.
- **OnAbort only fires** when the Abort input port receives an explicit message. It does **not** fire during disable-subgraph cascades.
- **State nodes track activation status**: disable signals safely skip already-inactive nodes, preventing double-cleanup.
- **Deferred deactivation**: If a state node's activation logic triggers immediate deactivation (e.g., a timer with duration 0), the deactivation is deferred until activation completes. This ensures OnActivate and Subgraph ports fire before any deactivation messages.
- **Graph completion**: When the last active state node deactivates, the graph completes automatically and fires `GraphProcessor.OnGraphCompleted`.

## Common Pitfalls

### 1. Connecting to OnActivate Instead of Subgraph

**Problem:** You connect a child state node to a parent's OnActivate port instead of its Subgraph port. The child outlives the parent and the ability never ends (or ends unexpectedly).

**Solution:** Always use the Subgraph port when the child's lifetime should be bound to the parent.

### 2. Expecting OnDeactivate to Not Fire During Cleanup

**Problem:** Your OnDeactivate handler applies an effect that should only happen on natural completion, but it also runs when the ability is canceled.

**Solution:** Use a graph variable to track the deactivation reason, or create a custom port for natural completion if you need to distinguish between natural completion and forced cleanup.

### 3. Forgetting That Action-Only Graphs Complete Immediately

**Problem:** Your graph has only actions and conditions (no state nodes), and you expect it to stay active for the ability to continue processing.

**Solution:** Add at least one state node if the ability needs to persist across frames. An action-only graph completes during `StartGraph()` and immediately ends the ability instance.

### 4. Creating Loops

**Problem:** You try to connect a downstream node's output back to an upstream node's input.

**Solution:** Statescript enforces acyclic graphs at construction time. The connection is rejected with a validation error. Restructure your graph to avoid cycles and use state node transitions instead.
