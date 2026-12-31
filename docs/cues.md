# Cues System

The Cues system in Forge provides a mechanism for triggering visual, audio, and other feedback in response to gameplay events. Cues create a clean separation between game logic and presentation, enabling consistent feedback across your game.

For a first walkthrough, see the [Quick Start](quick-start.md); for more examples, the [Cues and Events](guides/cues-and-events.md) guide.

## Core Concepts

- Cues respond to specific trigger events.
- They handle visual and audio feedback without affecting gameplay mechanics.
- Cues are identified by [tags](tags.md) for easy organization.
- Cue handlers implement feedback logic with flexible trigger points.

## Defining Cues

### Tag-Based Cue Identification

Cues are identified using tags, which allows for flexible organization and dispatch:

1. **Tag Naming Convention**: While not enforced by the system, using a `cues.` prefix (or similar convention) for cue tags is recommended to distinguish them from gameplay tags.
2. **Hierarchical Organization**: Organize cues in logical categories (e.g., `cues.damage.fire`, `cues.status.poison`).
3. **Tag Registration**: All cue tags must be registered with the `TagsManager`, just like gameplay tags.

```csharp
// Register cue tags during TagsManager initialization
var tagsManager = new TagsManager([
    // Gameplay tags
    "enemy.undead.zombie",
    "character.player",

    // Cue tags - recommended with "cues." prefix
    "cues.damage.physical",
    "cues.damage.fire",
    "cues.status.stun",
    "cues.status.poison"
]);
```

### CueData

`CueData` configures how a cue behaves, including magnitude calculation:

```csharp
// Configure a cue for a damage effect
var cueTags = tagsManager.RequestTagContainer(["cues.damage.physical"]);
var cueData = new CueData(
    CueTags: cueTags,
    MinValue: 0,
    MaxValue: 100,
    MagnitudeType: CueMagnitudeType.AttributeValueChange,
    MagnitudeAttribute: "CombatAttributeSet.CurrentHealth",  // Required for attribute-based magnitude types
    FinalChannel: 0  // Required for AttributeMagnitudeEvaluatedUpToChannel type
);
```

`PredictOnOthers` says whether a networked client shows the cue on an entity it mirrors as soon as its own predicted run applies the effect there, as a shot hitting an enemy, rather than when the server's word arrives: `Default`, `Always` or `Never` ([Hits on the network](networking/lag-compensation.md#showing-a-hit-at-once)).

```csharp
// A damage number waits for what the server dealt; the flash and the sound show at once.
var numberCue = new CueData(numberTags, 0, 1000, CueMagnitudeType.AttributeValueChange, "CombatAttributeSet.CurrentHealth",
    PredictOnOthers: CuePrediction.Never);
```

### Cue Magnitude Types

`CueMagnitudeType` determines how a cue's magnitude is calculated:

- **EffectLevel**: Uses the effect's level.
- **StackCount**: Uses the effect's stack count.
- **AttributeValueChange**: Uses the change in an attribute's value (requires `magnitudeAttribute`).
- **AttributeBaseValue**: Uses an attribute's base value (requires `magnitudeAttribute`).
- **AttributeCurrentValue**: Uses an attribute's current value (requires `magnitudeAttribute`).
- **AttributeModifier**: Uses an attribute's current modifier value (requires `magnitudeAttribute`).
- **AttributeOverflow**: Uses an attribute's current overflow value (requires `magnitudeAttribute`).
- **AttributeValidModifier**: Uses an attribute's effective modifier value excluding overflow (requires `magnitudeAttribute`).
- **AttributeMin**: Uses an attribute's minimum value constraint (requires `magnitudeAttribute`).
- **AttributeMax**: Uses an attribute's maximum value constraint (requires `magnitudeAttribute`).
- **AttributeMagnitudeEvaluatedUpToChannel**: Uses an attribute's magnitude calculated up to a specific channel (requires `magnitudeAttribute` and `finalChannel`).

`AttributeValueChange` reports the net change the effect's own operation made to the attribute — an execution, an application, a stack or level change, or a rebuild after an attribute set arrived or left — tallied apart from every other operation on the entity. Anything a component, listener or cue handler applies in turn is an operation of its own with its own tally, so an ability committing its cost or a threshold effect landing is never counted in the cue of the effect that triggered it, and an effect applied while another is still landing never reads that one's changes as its own. An attribute that leaves with its set still reports the change its departure made through the effect, the same way its listeners hear that last change. Every cue of an operation is read at once, right after the operation's own writes, and the handlers run after the effect's components and change notifications with those values — so neither a hook nor an earlier handler can move what a later cue reports.

```csharp
// Magnitude based on effect level
var levelBasedCue = new CueData(
    CueTags: effectLevelTags,
    MinValue: 1,
    MaxValue: 10,
    MagnitudeType: CueMagnitudeType.EffectLevel  // No attribute needed
);

// Magnitude based on health change
var healthChangeCue = new CueData(
    CueTags: healthChangeTags,
    MinValue: 0,
    MaxValue: 100,
    MagnitudeType: CueMagnitudeType.AttributeValueChange,
    MagnitudeAttribute: "CombatAttributeSet.CurrentHealth"  // Required parameter
);

// Magnitude based on valid modifier (without overflow)
var modifierCue = new CueData(
    CueTags: modifierTags,
    MinValue: -50,
    MaxValue: 50,
    MagnitudeType: CueMagnitudeType.AttributeValidModifier,
    MagnitudeAttribute: "CombatAttributeSet.AttackPower"  // Required parameter
);

// Magnitude based on calculation up to channel 2
var channelMagnitudeCue = new CueData(
    CueTags: calculationTags,
    MinValue: 0,
    MaxValue: 200,
    MagnitudeType: CueMagnitudeType.AttributeMagnitudeEvaluatedUpToChannel,
    MagnitudeAttribute: "CombatAttributeSet.DamageOutput",  // Required parameter
    FinalChannel: 2  // Required for this magnitude type
);
```

**Important**:
- The `magnitudeAttribute` parameter is required when using any attribute-based magnitude types.
- The `finalChannel` parameter is required specifically for `AttributeMagnitudeEvaluatedUpToChannel` type.
- Omitting required parameters will result in errors.

### CueParameters and Magnitude

`CueParameters` carry information to cue handlers when triggered:

```csharp
var parameters = new CueParameters(
    Magnitude: 25,              // Raw magnitude value
    NormalizedMagnitude: 0.25f, // Normalized magnitude (0-1)
    Source: attacker,           // Source entity (optional)
    Position: hitPoint,         // Where it plays (optional)
    Normal: hitNormal,          // Which way it faces (optional)
    CustomParameters: new Dictionary<StringKey, object>
    {
        { "DamageType", "Fire" },
        { "IsCritical", true }
    }
);
```

`Position` and `Normal` place a cue somewhere other than its target, such as where a shot hit and the surface it hit, so a handler can play a spark there, or draw a tracer from its target to it. Without them, a handler plays at its target.

#### Magnitude and Normalization

Depending on the `CueMagnitudeType` selected, the `magnitude` and `normalizedMagnitude` parameters behave differently:

| MagnitudeType                        | Magnitude Source                      | Normalized Range             | Example Use Case                       |
|--------------------------------------|---------------------------------------|------------------------------|----------------------------------------|
| EffectLevel                          | Effect's current level                | 0 to 1 (relative to min/max) | Effect strength scaling with level     |
| StackCount                           | Effect's stack count                  | 0 to 1 (relative to min/max) | Visual intensity based on stacks       |
| AttributeValueChange                 | Change applied to attribute           | 0 to 1 (relative to min/max) | Damage/healing visual scale            |
| AttributeBaseValue                   | Attribute's base value                | 0 to 1 (relative to min/max) | Visuals based on base stat             |
| AttributeCurrentValue                | Current value of attribute            | 0 to 1 (relative to min/max) | Health bar fill amount                 |
| AttributeModifier                    | Total modifier value on attribute     | 0 to 1 (relative to min/max) | Buff/debuff intensity                  |
| AttributeOverflow                    | Overflow value of attribute           | 0 to 1 (relative to min/max) | Visuals for overcharged, overheal      |
| AttributeValidModifier               | Effective modifier (minus overflow)   | 0 to 1 (relative to min/max) | Visual effect for valid stat changes   |
| AttributeMin                         | Minimum value constraint              | 0 to 1 (relative to min/max) | Visualizing attribute boundaries       |
| AttributeMax                         | Maximum value constraint              | 0 to 1 (relative to min/max) | Visualizing attribute limits           |
| AttributeMagnitudeEvaluatedUpToChannel | Value calculated to specific channel | 0 to 1 (relative to min/max) | Visual effects for partial calculations|

The normalization process maps raw magnitude values into the 0-1 range:

```csharp
// How normalization works:
float normalizedMagnitude = Math.Clamp((magnitude - minValue) / (maxValue - minValue), 0f, 1f);
```

## Handling Cues

### CuesManager

`CuesManager` is responsible for registering cue handlers and dispatching cue events. It should typically be implemented as a singleton for your game:

```csharp
// Initialize the CuesManager
var cuesManager = new CuesManager();

// Register cue handlers
cuesManager.RegisterCue(Tag.RequestTag(tagsManager, "cues.damage.fire"), new FireDamageCueHandler());
cuesManager.RegisterCue(Tag.RequestTag(tagsManager, "cues.status.poison"), new PoisonEffectCueHandler());
```

### ICueHandler

The `ICueHandler` interface defines how cue handlers respond to different events:

```csharp
public interface ICueHandler
{
    void OnExecute(IForgeEntity? target, CueParameters? parameters);
    void OnApply(IForgeEntity? target, CueParameters? parameters);
    void OnRemove(IForgeEntity? target, bool interrupted);
    void OnUpdate(IForgeEntity? target, CueParameters? parameters);
}
```

Each method is called at a specific point in a cue's lifecycle:

- **OnExecute**: Called for one-shot cues or when a periodic effect executes.
- **OnApply**: Called when a persistent cue is first applied to an entity.
- **OnRemove**: Called when a persistent cue is removed (due to expiration or manual removal).
- **OnUpdate**: Called when a persistent cue's parameters change (e.g., due to effect level changes).

How an effect's life maps onto those calls:

```mermaid
sequenceDiagram
    participant E as Effect
    participant H as Your cue handler
    Note over E,H: Instant effect
    E->>H: OnExecute
    Note over E,H: Timed or infinite effect
    E->>H: OnApply
    loop Each period (periodic effects only)
        E->>H: OnExecute
    end
    E->>H: OnUpdate (level or stack changes)
    E->>H: OnRemove (expired, removed or interrupted)
```

### Deferred dispatch

By default, handlers run the moment a cue fires. A cue that a handler fires runs once every handler has heard of the one before it, so a cue that a handler removes as it's applied ends for them all. Set `CuesManager.DeferDispatch` to have them wait for the presentation pass instead, and call `PresentCues` once at the end of each frame:

```csharp
cuesManager.DeferDispatch = true;

// At the end of every frame, after the frame's updates:
cuesManager.PresentCues();
```

Deferred handlers see only net change:

- A cue applied and removed again before the pass is never shown. Updates sent to it in between are dropped with it.
- A removal cancels only its own application's apply: the same effect's, or the same Cue node activation's. Another effect showing the same cue on the same target keeps its apply and updates. Cues applied by calling `ApplyCue` directly count as one application per cue and target.
- A removal of a cue shown in an earlier pass reaches the handlers.
- Everything else, executions included, reaches the handlers in the order it fired.
- Cues that handlers fire during the pass wait for the next one.

An effect applied and removed within one frame then shows no cue at all, instead of flickering for a frame. See [Simulation Tick](simulation.md#presentation-pass) for where the pass fits.

A host with nothing to show, such as a dedicated server, sets `CuesManager.Presents` to `false`: no handler runs and nothing waits for a pass. A networked server still [replicates](networking/replication.md) every cue to its clients, which show them.

### Cues after a restore

A [restore](rollback.md) puts an entity back as it was, and its persistent cues follow, so what handlers show matches the state they show it for:

- The persistent cues of active effects and running Cue nodes that the restore takes away are removed, as interrupted.
- Those of effects and Cue nodes it brings back are applied again, with the parameters they were last applied or updated with.
- Those of effects it keeps are updated when their parameters changed, such as a stack count.
- No cue executes. Executions belong to the moments that happened, and a restore only puts the state back.

An entity that goes to a world history's [limbo](rollback.md#limbo) takes its persistent cues with it, and one that comes back shows them again. Cues applied by calling `ApplyCue` directly aren't part of any entity's state, so a restore leaves them as they are. With deferred dispatch, the changes a restore makes arrive at the next pass like any others: a cue that a replayed tick applied and the restore after it took away is never shown.

### Implementing Cue Handlers

Cue handlers implement the `ICueHandler` interface to respond to cue events:

```csharp
public class FireDamageCueHandler : ICueHandler
{
    public void OnExecute(IForgeEntity? target, CueParameters? parameters)
    {
        // One-shot effect (like impact)
        // Called when an instant effect with this cue is applied
        // Also called when a periodic effect with this cue executes its period

        if (target == null || !parameters.HasValue) return;

        // Extract parameters
        float magnitude = parameters.Value.Magnitude;
        float normalizedMagnitude = parameters.Value.NormalizedMagnitude;

        // Play effects scaled by magnitude
        PlayFireImpactSound(normalizedMagnitude);
        SpawnFireImpactParticles(target, magnitude);
    }

    public void OnApply(IForgeEntity? target, CueParameters? parameters)
    {
        // Persistent effect start
        // Called when a duration/infinite effect with this cue is applied

        if (target == null) return;

        // Start burning visual effect
        AttachBurningEffect(target);
    }

    public void OnRemove(IForgeEntity? target, bool interrupted)
    {
        // Persistent effect end
        // Called when a duration effect expires or is manually removed
        // The interrupted parameter indicates if removal was due to interruption

        if (target == null) return;

        // Clean up effects
        RemoveBurningEffect(target, interrupted);
    }

    public void OnUpdate(IForgeEntity? target, CueParameters? parameters)
    {
        // Update persistent effect
        // Called when an active effect's properties change (e.g., level up)

        if (target == null || !parameters.HasValue) return;

        // Update effect intensity
        UpdateBurningEffectIntensity(target, parameters.Value.NormalizedMagnitude);
    }

    // Implementation details would depend on your rendering system
}
```

## Triggering Cues

Cues can be triggered in several ways:

### 1. Through Effects

Cues are typically triggered through the [Effects system](effects/README.md):

```csharp
// Create an effect with a cue
var effectData = new EffectData(
    "Fireball",
    new DurationData(DurationType.Instant),
    [
        new Modifier(
            "CombatAttributeSet.CurrentHealth",
            ModifierOperation.FlatBonus,
            new ModifierMagnitude(MagnitudeCalculationType.ScalableFloat, new ScalableFloat(-30)))
    ],
    cues: [
        new CueData(
            Tag.RequestTag(tagsManager, "cues.damage.fire").GetSingleTagContainer(),
            0, 100,
            CueMagnitudeType.AttributeValueChange,
            "CombatAttributeSet.CurrentHealth"  // Required for AttributeValueChange type
        )
    ]
);

var effect = new Effect(effectData, new EffectOwnership(sourceEntity, sourceEntity));

// Apply the effect (which will trigger the cue)
entity.EffectsManager.ApplyEffect(effect);
```

### 2. Manual Triggering

Cues can be manually triggered for specific scenarios. Every entity exposes a cues manager through `IForgeEntity.CuesManager` (typically the game-wide shared instance). Statescript cue nodes use this same mechanism to fire cues on their targets:

```csharp
// Execute a one-shot cue
var fireImpactTag = Tag.RequestTag(tagsManager, "cues.environment.fire_impact");
cuesManager.ExecuteCue(fireImpactTag, targetEntity, parameters);

// Equivalently, reach the manager through the target entity
targetEntity.CuesManager.ExecuteCue(fireImpactTag, targetEntity, parameters);

// Apply a persistent cue
var burningTag = Tag.RequestTag(tagsManager, "cues.status.burning");
cuesManager.ApplyCue(burningTag, targetEntity, parameters);

// Update a persistent cue
cuesManager.UpdateCue(burningTag, targetEntity, updatedParameters);

// Later, remove the persistent cue
cuesManager.RemoveCue(burningTag, targetEntity, interrupted: false);
```

## Cues, the Events System, and Change Notifications

Three mechanisms carry "something happened" out of the simulation, and they are not interchangeable. Note that two different things are called "events" in a C# codebase, and only one of them is the Forge [Events system](events.md):

- **Cues** handle *reactions to a transition*: particle effects, sounds, UI animations, floating numbers. Authored per effect, routed by tag, one-to-many. In a networked context they can use unreliable replication.
- **The [Events system](events.md)** handles *simulation*: damage calculations, ability triggers, state changes. It is a tag-routed event bus with `EventData` payloads, raised through `entity.Events.Raise(...)`. In a networked context it requires reliable replication.
- **Change notifications** — plain C# `event` members such as `EffectsManager.OnActiveEffectAdded`, `EntityAbilities.OnAbilityGranted`, `EntityTags.OnTagsChanged` and `EntityAttribute.OnValueChanged` — handle *views of state*: buff bars, ability bars, character sheets, anything that renders "what is currently true" rather than reacting to a change. They are subscribed with `+=`, never raised by game code, and carry no tags or payloads. See [Observing Effects](effects/README.md#observing-effects).

The cue / Events-system split is about **presentation vs. simulation**. The cue / change-notification split is a different axis — both are presentation — and it is about **reaction vs. roster**.

### Why a Buff Bar Is Not a Cue

A persistent cue is enough for a simple status icon, such as a stun symbol over a character's head: show it in `OnApply` and hide it in `OnRemove`. It works for clients that join late too, because persistent cues [replicate as state](networking/replication.md#what-replicates): a joining client gets the ones still active, and its handlers get their `OnApply`.

A full buff bar needs more than cues give it:

- **A handler registered late misses what is already active.** `CuesManager` has no enumeration API, and `RegisterCue` doesn't replay active cues, so a UI created mid-game, such as a character panel, never receives the `OnApply` calls that already happened. Either keep a handler registered from the start, or use `EffectsManager.GetActiveEffects()` plus the change notifications: enumerate what is there on start, then subscribe for the deltas.
- **Cues are opt-in per effect.** An effect with no `CueData` triggers nothing, so a cue-driven bar silently omits every effect nobody tagged. That's fine for a few chosen icons, but not for a complete view of state.
- **`CueParameters` carries one magnitude.** `CueMagnitudeType.StackCount` can make that number the stack count, but then the remaining duration has nowhere to come from. An `ActiveEffectHandle` exposes stacks, remaining and total duration, level and inhibition at once, and `OnRemove` receives no parameters at all.
- **Handlers don't know which effect a cue came from.** When two effects show the same cue on the same target, `OnRemove` doesn't say which one ended, so a handler has to count them to know when to hide the icon.

Use both, split by role: the change notifications tell the bar **which icons exist and what they say**; cues tell each effect **what it does when it lands or leaves** — the stack-gain pop, the shield-shatter, the signature treatment a particular debuff gets. `OnRemove(target, interrupted)` even distinguishes a dispel from a natural expiry for free.

### Pairing the Events System with Cues

A common pattern is to raise a gameplay event for the logic, then trigger the corresponding cue for feedback:

```csharp
// Event for gameplay (reliable, affects game state)
entity.Events.Raise(new EventData
{
    EventTags = damageEventTag.GetSingleTagContainer(),
    Source = attacker,
    Target = victim,
    EventMagnitude = damage
});

// Cue for presentation (can be unreliable)
cuesManager.ExecuteCue(damageCueTag, victim, cueParameters);
```

## Best Practices

1. **Separate Concerns**: Keep gameplay logic in effects and executions, and visual feedback in cues.
2. **Use Tag Prefix**: While not enforced, using a consistent prefix (like `cues.`) helps organize and distinguish cue tags.
3. **Handle Null Parameters**: Always validate parameters before using them.
4. **Clean Up Resources**: Ensure resources are cleaned up when cues are removed.
5. **Scale Effects Appropriately**: Use `normalizedMagnitude` to scale effect intensity.
6. **Lifecycle Management**: Consider how the cue's lifecycle should match game events, especially for persistent cues.
7. **CuesManager as Singleton**: Maintain a single `CuesManager` instance for the game.
8. **Provide Required Parameters**: Always specify `magnitudeAttribute` when using attribute-based magnitude types and `finalChannel` when using `AttributeMagnitudeEvaluatedUpToChannel` type.
