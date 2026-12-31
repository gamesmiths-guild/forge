# Effects System

The Effects system in Forge provides a powerful framework for implementing gameplay mechanics such as damage, healing, buffs, debuffs, and other status effects. It offers a data-driven approach to modifying [attributes](../attributes.md) and applying status changes to game entities.

For a first walkthrough, see the [Quick Start](../quick-start.md); for more examples, the [Effect Recipes](../guides/effect-recipes.md) guide. In a networked game, the server simulates effects and clients hold copies of them to read: see [Effects on the network](../networking/effects.md).

## Core Concepts

- **Effects** are self-contained gameplay rules that can modify attributes, apply [tags](../tags.md), or trigger [cues](../cues.md).
- **[Durations](duration.md)** control how long effects remain active (instant, timed, infinite).
- **[Modifiers](modifiers.md)** define how effects change attributes (add, multiply, override).
- **[Stacking](stacking.md)** rules determine how multiple instances of similar effects combine.
- **[Periodic](periodic.md)** define effects that automatically trigger their logic at regular intervals (e.g., damage over time, healing pulses).
- **[Custom Calculators](calculators.md)** allow for custom logic beyond simple attribute modifications.

## Key Components

### Effect and EffectData

The Effect system revolves around two core types:

- **EffectData**: An immutable definition of how an effect behaves (a blueprint).
- **Effect**: A runtime instance based on `EffectData` with level and ownership information.

```csharp
// Create an effect definition
var effectData = new EffectData(
    "Fire Damage",                           // Effect name
    new DurationData(DurationType.Instant),  // Duration settings
    [                                        // Modifiers
        new Modifier(
            "CombatAttributeSet.CurrentHealth",
            ModifierOperation.FlatBonus,
            new ModifierMagnitude(MagnitudeCalculationType.ScalableFloat, new ScalableFloat(-10)))
    ]
);

// Create an effect instance from effect data
var effect = new Effect(effectData, new EffectOwnership(sourceEntity, ownerEntity));
```

While you can create `EffectData` at runtime, it's generally better to define them ahead of time and serialize them for consistency and balancing, or at least create them at runtime based on serialized data.

**Note:** If you'll apply an effect repeatedly, keep a reference to the `Effect` instance to maintain its level.

#### Linked Effects

An effect applied as a consequence of another one should usually read as that effect's doing rather than as an unrelated application. `Effect.CreateLinkedEffect` builds one that inherits the original's ownership, level, and `SetByCaller` magnitudes:

```csharp
// Same source, same level, same caller-set magnitudes
Effect burning = Effect.CreateLinkedEffect(burningData, fireball, fireball.Level);
```

The magnitudes are copied, not shared, so setting one on the original afterwards does not reach the linked effect. This is the rule [AdditionalEffectsEffectComponent](components/additional-effects-effect-component.md) follows, exposed for custom components that spawn their own effects.

#### A magnitude nobody set

A `SetByCaller` magnitude names a tag that something is expected to have written onto the `Effect` before it is applied. When nothing has, the magnitude cannot resolve, and Forge treats that as a configuration error rather than as a zero the author chose:

- With [validation](../README.md#validation-and-debugging) enabled — editor, tests, debug builds — it raises a `ValidationException` naming the effect and the tag.
- With validation disabled, it resolves to **zero** and the application carries on, so a release build degrades rather than throwing out of the middle of an effect.

The failed read is not cached, so a caller that sets the magnitude afterwards is picked up on the next evaluation.

Two things reach this in practice:

1. **The caller never set it.** Call `effect.SetSetByCallerMagnitude(tag, value)` before applying.
2. **A component applied the effect without copying the data across.** [AdditionalEffectsEffectComponent](components/additional-effects-effect-component.md) and [StackThresholdEffectComponent](components/stack-threshold-effect-component.md) build their child effects with an empty magnitude dictionary unless `copyDataFromOriginalEffect` is on. If the child's magnitude is keyed on something the parent publishes — a tally from an [AttributeAccumulatorEffectComponent](components/attribute-accumulator-effect-component.md), say — that flag is what carries it over.

#### Effect Tags

`EffectData.EffectTags` classifies the effect **itself**. These tags are never granted to the target — they exist so systems can ask "what kind of effect is this?" and select effects by category.

```csharp
var poisonData = new EffectData(
    "Poison",
    new DurationData(DurationType.HasDuration, /* ... */),
    modifiers,
    effectTags: new TagContainer(tagsManager,
    [
        Tag.RequestTag(tagsManager, "effect.debuff.poison"),
        Tag.RequestTag(tagsManager, "effect.curse")
    ]));
```

There are two tag vocabularies in play, and keeping them apart matters:

| | Granted tags (`ModifierTagsEffectComponent`) | Effect tags (`EffectData.EffectTags`) |
|---|---|---|
| Live on | the **target entity**, while the effect is active | the **effect definition**, always |
| Answer | "what state is this entity in?" | "what kind of effect is this?" |
| Visible to | anything reading `entity.Tags` | `EffectQuery` and the Statescript effect resolvers |

**The rule: granted tags for entity state, effect tags for identity.**

The distinction is what lets a Remove Curse strip a Slow without the Slow having to grant `status.curse` to its target — because granting it would mean the target genuinely *has* curse, and everything keying on `status.curse` would fire. With effect tags, an effect can **be** a curse without the target **having** curse.

Effect tags also give identity to effects that grant nothing at all. A pure damage-over-time with no status tag is otherwise unclassifiable at runtime: no debuff-bar category, no way for a graph to select it.

### EffectsManager

The `EffectsManager` is responsible for applying, tracking, and updating effects on an entity. Every `IForgeEntity` has an `EffectsManager` accessible through its interface.

```csharp
// Apply an effect to an entity
ActiveEffectHandle? handle = entity.EffectsManager.ApplyEffect(effect);

// Remove an effect by its handle
if (handle is not null)
{
    entity.EffectsManager.RemoveEffect(handle);
}

// Update all active effects on the entity
entity.EffectsManager.UpdateEffects(deltaTime);
```

#### Updating Effects

The `UpdateEffects` method must be called regularly to process all active effects:

- For games on a fixed step, including networked ones: let `EntitySimulation.Tick` advance effects with the fixed step, together with the abilities' fixed rail, in the order every machine agrees on. See [Simulation Tick](../simulation.md).
  ```csharp
  void FixedUpdate(long tick, double fixedDeltaTime)
  {
      EntitySimulation.Tick(entity, tick, fixedDeltaTime);
  }
  ```

- For real-time games without a fixed step: Call in your update loop with the frame's delta time.
  ```csharp
  void Update(float deltaTime)
  {
      entity.EffectsManager.UpdateEffects(deltaTime);
  }
  ```

- For turn-based games: Call with a fixed value representing a turn.
  ```csharp
  void EndTurn()
  {
      // Update effects for one full turn
      entity.EffectsManager.UpdateEffects(1.0f);
  }
  ```

### ActiveEffectHandle

When a non-instant effect is applied, the `EffectsManager` returns an `ActiveEffectHandle` that provides control and runtime access to the applied effect instance.

```csharp
// Apply a buff and get its handle
ActiveEffectHandle? buffHandle = target.EffectsManager.ApplyEffect(buffEffect);

// Check if application was successful
if (buffHandle is not null)
{
    // Store the handle for later control
    _activeBuffs.Add(buffHandle);

    // Remove the effect using the handle
    target.EffectsManager.RemoveEffect(buffHandle);
}
```

#### Public Properties

- **IsInhibited**: Indicates whether the effect is currently inhibited (e.g. due to tag changes or other logic).
- **IsValid**: Indicates whether the handle is valid (the effect is still active).
- **ComponentInstances**: The actual per-application component instances for this effect. These may hold state unique to this particular effect instance (such as granted abilities or subscriptions).
- **RemainingDuration** / **TotalDuration**: The remaining and total evaluated duration in seconds. Both return `-1` for infinite effects and `0` for invalid handles.
- **StackCount**: The current stack count (`0` for invalid handles).
- **Level**: The current evaluated level (`0` for invalid handles).
- **ExecutionCount**: The number of times the effect has executed (periodic/instant executions).
- **Period**: The evaluated period in seconds (`0` for non-periodic effects).
- **Target**: The entity the effect is applied to, or `null` for invalid handles.
- **Effect**: The `Effect` instance behind this active effect, or `null` for invalid handles.

These read-only getters let you poll live effect state, for example a buff's remaining time for a UI timer, without holding the internal `ActiveEffect`.

#### Public Methods

- **SetInhibit(bool value)**: Sets the inhibition status of the effect (e.g., to temporarily pause its action without removing it).
- **RefreshDuration()**: Resets the remaining duration back to the total evaluated duration. Does nothing for infinite effects or invalid handles.
- **GetComponent\<T\>()**: Returns the first component instance of type `T` attached to this effect, or `null` if not found.

    Useful for retrieving a specific effect component's runtime state.

    ```csharp
    // Retrieve a component instance by type
    var grantComponent = handle.GetComponent<GrantAbilityEffectComponent>();
    if (grantComponent is not null)
    {
        var abilities = grantComponent.GrantedAbilities;
        // Use abilities granted by this effect instance
    }
    ```

A second overload takes stacks instead of a force flag, for weakening a specific application rather than clearing it:

```csharp
// Takes two stacks off this application, removing it outright once nothing is left
entity.EffectsManager.RemoveEffect(bleedHandle, stacksToRemove: 2);
```

Partial removal here is explicit rather than driven by `StackExpirationPolicy`, and it never refreshes the remaining duration of what survives — the same semantics as [`RemoveEffects(query, stacksToRemove)`](#the-query-api), one handle at a time.

Other removal methods exist but are less precise:

```csharp
// Removes first effect instance matching the Effect
entity.EffectsManager.RemoveEffect(effect);

// Removes first effect instance matching the EffectData
entity.EffectsManager.RemoveEffectData(effectData);
```

#### Querying Active Effects

Beyond `GetEffectStackData(effectData)` (which returns per-application `EffectStackInstanceData`), the manager can return live handles:

```csharp
// Handles for every active effect on the entity
foreach (ActiveEffectHandle handle in entity.EffectsManager.GetActiveEffects())
{
    // e.g. read handle.RemainingDuration, or dispel it
    entity.EffectsManager.RemoveEffect(handle, forceRemoval: true);
}
```

To select a subset, pass an [`EffectQuery`](#effectquery) — including the "every application of this one effect" case, which is `EffectDefinition`:

```csharp
IEnumerable<ActiveEffectHandle> poisons =
    entity.EffectsManager.GetActiveEffects(new EffectQuery(EffectDefinition: poisonData));
```

This is the entry point for "dispel" patterns and for polling effects the caller did not apply itself. In Statescript, the same query is exposed as [`QueryActiveEffectsResolver`](../statescript/resolvers/query-active-effects-resolver.md).

#### EffectQuery

Filtering by a single `EffectData` only reaches effects you can name. `EffectQuery` is the general selector: a `readonly record struct` where every field is optional and all defined fields are combined with **AND**, in the same shape as [`TagRequirements`](components/target-tag-requirements-effect-component.md).

| Field | Matched against |
|---|---|
| `EffectData? EffectDefinition` | the effect's own `EffectData` |
| `TagQuery? EffectTagQuery` | `EffectData.EffectTags` |
| `TagQuery? GrantedTagQuery` | the tags the effect grants through `ModifierTagsEffectComponent` |
| `TagQuery? OwningTagQuery` | the union of effect tags and granted tags |
| `TagRequirements? SourceTagRequirements` | the tags of the entity that applied the effect |
| `StringKey? ModifyingAttribute` | any of the effect's `Modifiers[].Attribute` |
| `IForgeEntity? EffectSource` | the effect's `Ownership.Source` |
| `Func<Effect, bool>? CustomMatch` | an arbitrary predicate, for anything the fields cannot express |

```csharp
var curseQuery = new EffectQuery(
    EffectTagQuery: TagQuery.MakeQueryMatchTag(Tag.RequestTag(tagsManager, "effect.curse")));
```

An **empty query matches every effect**, so `GetActiveEffects(default)` is equivalent to `GetActiveEffects()`. Check `IsEmpty` before handing a designer-authored query to `RemoveEffects` if that is not what you want.

An effect that carries no effect tags at all is matched as if it carried an *empty* container, so a negative query such as `NoTagsMatch(effect.curse)` still matches it.

#### The Query API

Four overloads take an `EffectQuery`:

```csharp
// Every matching handle
IEnumerable<ActiveEffectHandle> curses = entity.EffectsManager.GetActiveEffects(curseQuery);

// Per-application stack data, mirroring the EffectData overload
IEnumerable<EffectStackInstanceData> stacks = entity.EffectsManager.GetEffectStackData(curseQuery);

// Cheap early-out gate — the common UI/AI question
if (entity.EffectsManager.HasAnyActiveEffect(curseQuery))
{
    ShowCurseIcon();
}

// Bulk removal; returns how many active effects matched
int dispelled = entity.EffectsManager.RemoveEffects(curseQuery);
```

`RemoveEffects` takes two more optional arguments:

```csharp
entity.EffectsManager.RemoveEffects(
    curseQuery,
    stacksToRemove: 2,           // negative (the default) removes the effects entirely
    ignoredHandles: [myHandle]); // never removed, even when they match
```

Unlike `RemoveEffect(handle, forceRemoval)`, partial removal here is explicit rather than driven by `StackExpirationPolicy`, and it never refreshes the remaining duration.

In Statescript, the same query drives [`QueryActiveEffectsResolver`](../statescript/resolvers/query-active-effects-resolver.md) and [`EffectQueryMatchResolver`](../statescript/resolvers/effect-query-match-resolver.md).

#### Blocking Effect Application

An effect's own `IEffectComponent.CanApplyEffect` is the *incoming* side of application control: the effect decides whether it lands. The blocker registry is the *target* side — the entity decides what it refuses, once, and covers effects it has never heard of.

```csharp
public interface IEffectApplicationBlocker
{
    bool AllowEffectApplication(in Effect effect);
}
```

Register and unregister on the target's manager:

```csharp
var cutsceneGate = new CutsceneGate();

entity.EffectsManager.RegisterApplicationBlocker(cutsceneGate);
// ... nothing lands on this entity while the gate denies
entity.EffectsManager.UnregisterApplicationBlocker(cutsceneGate);
```

- Blockers are consulted at the top of every application, right after the effect's own `CanApplyEffect` components, and **for instant effects too**.
- They are asked in registration order and the first denial wins; the rest are not consulted.
- Registering the same blocker twice is a no-op, so one `UnregisterApplicationBlocker` call always removes it.
- Nothing registered costs nothing — the common case walks an empty list.
- `AllowEffectApplication` runs on the application path, so keep it cheap and free of side effects.
- A client that predicts the entity doesn't ask its blockers about an effect the server applied, so [register them on the server too](../networking/effects.md).

Every denial by a blocker raises an event, whether that blocker is an effect component or a system of your own:

```csharp
entity.EffectsManager.OnEffectApplicationBlocked += (blockedEffect, blocker) =>
{
    ShowResistedFloater(blockedEffect.EffectData.Name);
};
```

Effects that deny themselves through their own components never reach the blockers and raise nothing.

[`ImmunityEffectComponent`](components/immunity-effect-component.md) is the data-driven implementation of this interface: it registers while its effect is active and matches incoming effects against a set of `EffectQuery` filters.

#### Observing Effects

[Effect components](components/README.md) are the right seam for anything that *reacts* to an effect as gameplay, and [cues](../cues.md) are the right seam for anything that reacts to it as *presentation*: both are authored on the effect that cares. But a buff bar, a combat log or an analytics hook cares about *every* effect on an entity, and cannot be authored on effects it has never heard of. The `EffectsManager` reports the same lifecycle to whoever asks, through plain C# `event` members — these are **change notifications**, unrelated to the tag-routed [Events system](../events.md) that carries `EventData` through the simulation:

| Notification | Raised when | Payload |
|---|---|---|
| `OnEffectApplied` | any effect lands, instant ones included, and again on each successful stack | `EffectEvaluatedData` |
| `OnEffectExecuted` | an instant or periodic effect executes, once per periodic tick | `EffectEvaluatedData` |
| `OnActiveEffectAdded` | an effect becomes active, once per `ActiveEffect` | `ActiveEffectHandle` |
| `OnActiveEffectChanged` | an active effect's stacks, level, magnitudes or inhibition change | `ActiveEffectHandle` |
| `OnActiveEffectRemoved` | an active effect ends | `ActiveEffectHandle`, `EffectRemovalReason` |
| `OnEffectApplicationBlocked` | a registered blocker denied an application | `Effect`, `IEffectApplicationBlocker` |
| `OnEffectStackDenied` | an active effect's `StackingData` refused an application | `Effect`, `ActiveEffectHandle` |

A buff bar needs three of them:

```csharp
entity.EffectsManager.OnActiveEffectAdded += handle => _icons.Add(handle, CreateIcon(handle));
entity.EffectsManager.OnActiveEffectChanged += handle => _icons[handle].Refresh(handle);
entity.EffectsManager.OnActiveEffectRemoved += (handle, reason) =>
{
    _icons[handle].PlayEndAnimation(reason == EffectRemovalReason.Expired);
    _icons.Remove(handle);
};
```

The handle is safe to use as a key: it is created once per active effect and stays the same object for that effect's whole life. Inside the removed handler it can still be read, and becomes invalid immediately after — so read what you need there rather than storing the handle and reading it later.

##### Cues or change notifications?

Both are presentation-facing, so the split is not "gameplay vs. visuals" — it is **reaction vs. roster**:

- A **cue** reacts to a transition. It is authored on the effect, so the designer who writes the poison decides what poison looks like, and it fires and is done. Hit flashes, sounds, floating numbers, the pop when a stack lands.
- These **notifications** describe the roster. They pair with `GetActiveEffects()` to answer "what is on this entity right now", which is what a bar, a character sheet or a tooltip renders.

The distinction has teeth. A cue-driven buff bar created late cannot initialize — `CuesManager` has no enumeration, so a UI created after effects are already active never hears about them — it silently omits every effect with no `CueData`, and `CueParameters` carries a single number where an icon needs stacks *and* remaining duration at once. See [Cues, the Events System, and Change Notifications](../cues.md#cues-the-events-system-and-change-notifications).

Most real buff bars use both: these notifications for which icons exist and what they say, cues for what each individual effect does when it lands or leaves.

Two distinctions decide which notification you want:

- **Applied vs. added.** *Applied* is the [application phase](#application-vs-execution) and fires for every landing, including instant effects that never become active and each new stack of an existing one. *Added* fires once, when an `ActiveEffect` starts existing. A buff bar wants *added*; a combat log wants *applied*.
- **When the numbers are ready.** `OnEffectApplied` runs before the effect has changed anything — an instant effect has not executed yet, a duration effect has not applied its modifiers yet. `OnEffectExecuted` and the three `OnActiveEffect*` notifications run once the state has settled. To follow a value rather than an effect, subscribe to [`EntityAttribute.OnValueChanged`](../attributes.md#from-outside-the-attributeset) instead.

Denials are reported by the last two. `OnEffectApplicationBlocked` covers the [blocker registry](#blocking-effect-application); `OnEffectStackDenied` covers every [stacking](stacking.md) refusal — the stack limit under `StackOverflowPolicy.DenyApplication`, `LevelDenialPolicy`, and `StackOwnerDenialPolicy.DenyIfDifferent`. That last one is the only way to see those applications at all, since `ApplyEffect` still hands back the handle of the effect already in place:

```csharp
entity.EffectsManager.OnEffectStackDenied += (deniedEffect, existing) =>
    ShowFloater($"{deniedEffect.EffectData.Name} at max stacks ({existing.StackCount})");
```

An effect that denies itself through its own `CanApplyEffect` components raises nothing, on either path.

Handlers run inside the effect pipeline, synchronously, so keep them cheap. Applying or removing effects from a handler works, and the same 16-level cascade guard that protects [components](components/additional-effects-effect-component.md#lifecycle-hooks) bounds it — but the ordering it produces is easier to reason about when the handler only records what happened and acts on it later.

## Effect Lifecycle

### Application vs. Execution

Effects have two distinct phases:

**Application:** The process of registering an effect with the target's `EffectsManager`.

- Occurs when `ApplyEffect()` is called.
- Checks tag requirements.
- For non-instant effects, creates an `ActiveEffect` and returns an `ActiveEffectHandle`.
- For instant effects, no handle is returned (returns null).

**Execution:** The actual modification of base attribute values (not through temporary modifiers).

- Only occurs for instant and periodic effects.
- Instant effects execute immediately upon application.
- [Periodic effects](periodic.md) execute on intervals defined by their `PeriodicData`.
- Duration effects don't "execute" in this sense, they apply temporary modifiers instead.

```mermaid
flowchart TD
    Apply["ApplyEffect(effect)"] --> Req{"Requirements and<br/>immunities pass?"}
    Req -->|no| Denied["Not applied"]
    Req -->|yes| Kind{"Duration type"}
    Kind -->|Instant| Exec["Execute once:<br/>change base values"] --> Null["Returns null"]
    Kind -->|"HasDuration or Infinite"| Active["ActiveEffect<br/>returns a handle"]
    Active -->|periodic| Tick["Execute every period"]
    Active -->|not periodic| Mods["Hold temporary modifiers<br/>and tags"]
    Active --> Removed["Expires or is removed:<br/>modifiers and tags go with it"]
```

```csharp
// Apply an instant effect (applies and executes immediately)
var instantHandle = target.EffectsManager.ApplyEffect(instantEffect);
// instantHandle will be null as instant effects don't remain active

// Apply a duration effect (applies modifiers but doesn't execute)
var durationHandle = target.EffectsManager.ApplyEffect(durationEffect);
// durationHandle provides a reference to control the active effect
```

### EffectOwnership

`EffectOwnership` specifies the relationship of the effect to game entities:

- **Owner:** The entity responsible for causing the action or event (e.g., a player character, NPC, environment).
- **Source:** The actual entity that caused the effect (e.g., a weapon, projectile, trap, or the owner itself).

This distinction becomes important for attribute-based calculations and gameplay logic:

```csharp
// Player casts a spell (player is both owner and source)
var playerCastEffect = new Effect(
    spellEffectData,
    new EffectOwnership(playerEntity, playerEntity)
);

// Player's weapon causes damage (player is owner, weapon is source)
var weaponDamageEffect = new Effect(
    weaponEffectData,
    new EffectOwnership(playerEntity, weaponEntity)
);
```

## Effect Levels and Scaling

Effect levels provide a powerful way to scale an effect's potency without creating multiple effect definitions. A single `EffectData` can be used to create effects at different power levels, with the scaling behavior defined by curves.

### What Effect Level Affects

The level of an effect can influence many aspects of its behavior in either direction. Values can increase, decrease, or change in more complex ways as levels change:

- **Duration**: Make effects last longer or shorter with level changes.
- **Modifier Magnitudes**: Scale damage up or reduce healing efficiency at higher levels.
- **Period**: Adjust frequency of periodic triggers (faster or slower).
- **Stack Limits**: Modify maximum stack counts based on level.
- **Stack Initial Count**: Change starting stack count with level.

### ScalableFloat and ScalableInt

`ScalableFloat` and `ScalableInt` are the foundation of level-based scaling in the Effects system. They consist of:

1. A base value.
2. An optional curve that maps the effect level to a scaling factor.

```csharp
// Create a scalable value with a base of 10 and no curve (no level scaling)
var fixedDamage = new ScalableFloat(10.0f);

// Create a scalable value that increases with level
var scalingDamage = new ScalableFloat(10.0f, new Curve([
    new CurveKey(1, 1.0f),   // Level 1: base value × 1 = 10
    new CurveKey(2, 1.5f),   // Level 2: base value × 1.5 = 15
    new CurveKey(3, 2.25f),  // Level 3: base value × 2.25 = 22.5
    new CurveKey(5, 4.0f)    // Level 5: base value × 4 = 40
]));

// Create a scalable value that decreases with level (diminishing returns)
var decreasingDuration = new ScalableFloat(10.0f, new Curve([
    new CurveKey(1, 1.0f),   // Level 1: 10 seconds
    new CurveKey(3, 0.8f),   // Level 3: 8 seconds
    new CurveKey(5, 0.6f)    // Level 5: 6 seconds
]));
```

**Note:** The `Curve` and `CurveKey` types shown in the examples are simplified implementations provided in the test project. The actual implementations might vary, but they follow the `ICurve` interface which defines the `Evaluate(float)` method for mapping an input value to a scaling factor.

### Understanding Curves

Curves map an input value (like effect level) to an output scaling factor. The `ICurve` interface abstracts how this evaluation happens, allowing different implementations:

```csharp
public interface ICurve
{
    float Evaluate(float value);
}
```

Curves can be implemented in different ways:

1. **Point-based interpolation**: Define specific key points and interpolate between them (as shown in examples).
2. **Continuous functions**: Implement mathematical functions that compute values for any input.
3. **Custom logic**: Implement any custom evaluation logic needed for specific gameplay mechanics.

### Leveraging Levels in Effect Design

```csharp
// Create the effect at level 1
var level1Fireball = new Effect(fireballEffectData, new EffectOwnership(caster, caster));

// Create a more powerful version at level 3
var level3Fireball = new Effect(fireballEffectData, new EffectOwnership(caster, caster), 3);

// Leveling up an existing effect
level3Fireball.LevelUp();         // Increase level by 1
level3Fireball.SetLevel(5);       // Directly set to level 5
```

### Data-Driven Design Benefits

Using effect levels and curves provides several advantages:

1. **Simplified Effect Management**: One effect definition can cover multiple power levels.
2. **Easy Balancing**: Adjust curves rather than creating new effect variants.
3. **Player Progression**: Tie effect power to character level or skill investment.
4. **Visual Consistency**: Effects visually scale with their power level.
5. **Performance**: Less memory usage with fewer effect definitions.

## EffectData Configuration Guide

The `EffectData` struct provides extensive configuration options for defining how effects behave. Here's a comprehensive overview of each component:

### Basic Properties

#### Name and Level Snapshotting

```csharp
var effectData = new EffectData(
    name: "Fireball",          // Human-readable name for debugging and UI
    modifiers: [/*...*/],
    durationData: new DurationData(DurationType.Instant),
    snapshotLevel: true        // Whether to lock the effect's level when applied
);
```

- **Name**: Identifies the effect for debugging, UI display, and designer reference.
- **SnapshotLevel**: Controls how the effect responds to level changes after application.
  - `true`: Effect uses the level it had when initially applied (default).
  - Either way, a level a stack brings through its [`LevelOverridePolicy`](stacking.md#level-comparison) becomes the active effect's own, and stays until another stack's or, with `false`, the effect's level changes.
  - `false`: Effect dynamically updates when the effect's level changes—all modifiers, durations, periods, and other scalable values will automatically adjust if they use curves.

**Example use cases:**

- `true`: Fireball damage that's determined when cast, regardless of later effect level changes.
- `false`: Blessing buff from an item that grows stronger as the effect gains levels.

#### Effect Tags

```csharp
var effectData = new EffectData(
    name: "Fireball",
    durationData: new DurationData(DurationType.Instant),
    modifiers: [/*...*/],
    effectTags: new TagContainer(tagsManager, [Tag.RequestTag(tagsManager, "effect.damage.fire")])
);
```

- **EffectTags**: Identity tags for the effect itself, never granted to the target. They are what [`EffectQuery`](#effectquery) selects on. Optional; defaults to none.

See [Effect Tags](#effect-tags) for the identity-versus-state rule that keeps them apart from `ModifierTagsEffectComponent`.

### Duration Data

`DurationData` is required for all effects and determines how long an effect persists. See the [Duration documentation](duration.md) for more details.

```csharp
// Instant effect (execute once and end)
var healData = new EffectData(
    "Instant Heal",
    durationData: new DurationData(DurationType.Instant),
    modifiers: [/*...*/],
);

// Duration effect (remains active for 10 seconds)
var buffData = new EffectData(
    "Temporary Buff",
    durationData: new DurationData(
        DurationType.HasDuration,
        new ModifierMagnitude(
            MagnitudeCalculationType.ScalableFloat,
            new ScalableFloat(10.0f)    // 10 second duration
        )
    ),
    modifiers: [/*...*/]
);

// Infinite effect (remains until manually removed)
var curseData = new EffectData(
    "Permanent Curse",
    durationData: new DurationData(DurationType.Infinite),
    modifiers: [/*...*/]
);
```

**Example use cases:**

- `Instant`: Direct damage, healing, knockback.
- `HasDuration`: Buffs, debuffs, temporary effects.
- `Infinite`: Permanent status effects, curses that require specific removal.

### Modifiers

[Modifiers](modifiers.md) define how effects change attributes by adding, multiplying, or overriding their values. They are applied to specific attributes on the target entity, allowing effects to boost stats, deal damage, apply healing, or otherwise manipulate gameplay values. Each modifier can target different attributes and `AttributeSet`s without restrictions, and modifiers are optional.

```csharp
var effectData = new EffectData(
    "Strength Potion",
    durationData: new DurationData(
        DurationType.HasDuration,
        new ModifierMagnitude(
            MagnitudeCalculationType.ScalableFloat,
            new ScalableFloat(10.0f)
        )
    ),
    modifiers: [
        // First modifier - flat strength bonus
        new Modifier(
            "StatsAttributeSet.Strength",       // Target attribute
            ModifierOperation.FlatBonus,        // How the value is applied
            new ModifierMagnitude(
                MagnitudeCalculationType.ScalableFloat,
                new ScalableFloat(5, strengthCurve)
            ),
            Channel: 0                          // Optional channel (default 0)
        ),
        // Second modifier - percentage health bonus
        new Modifier(
            "StatsAttributeSet.MaxHealth",
            ModifierOperation.PercentBonus,
            new ModifierMagnitude(
                MagnitudeCalculationType.ScalableFloat,
                new ScalableFloat(0.1f)         // 10% bonus
            )
        ),
        // Third modifier - movement speed reduction
        new Modifier(
            "MovementAttributeSet.Speed",
            ModifierOperation.PercentBonus,
            new ModifierMagnitude(
                MagnitudeCalculationType.ScalableFloat,
                new ScalableFloat(-0.15f)      // 15% reduction
            )
        )
    ]
);
```

If the target entity doesn't have a referenced `AttributeSet` or `Attribute`, those modifiers are simply ignored without causing errors.

**Example use cases:**

- Health potions: `FlatBonus` to `CurrentHealth`.
- Damage over time: Periodic negative `FlatBonus` to `CurrentHealth`.
- Stat buffs: `FlatBonus` or `PercentBonus` to attributes.
- Crowd control: `Override` to `MovementSpeed` (set to 0).

### Stacking Data

`StackingData` defines how multiple instances of similar effects combine, allowing for stacking buffs, debuffs, or creating unique effects that can only be applied once. It is optional, and by default (without stacking data), each application of an effect has its own separate instance. See the [Stacking documentation](stacking.md) for more details.

```csharp
var stackingEffectData = new EffectData(
    "Bleed",
    durationData: new DurationData(
        DurationType.HasDuration,
        new ModifierMagnitude(
            MagnitudeCalculationType.ScalableFloat,
            new ScalableFloat(5.0f)
        )
    ),
    modifiers: [/*...*/],
    stackingData: new StackingData(
        StackLimit: new ScalableInt(3),              // Max 3 stacks
        InitialStack: new ScalableInt(1),            // Start with 1 stack
        StackPolicy: StackPolicy.AggregateBySource,  // Same source stacks together
        StackLevelPolicy: StackLevelPolicy.AggregateLevels, // Different levels can stack
        MagnitudePolicy: StackMagnitudePolicy.Sum,   // Add magnitude for each stack
        OverflowPolicy: StackOverflowPolicy.AllowApplication, // Allow applying at max stacks
        ExpirationPolicy: StackExpirationPolicy.RemoveSingleStackAndRefreshDuration, // Remove one stack at a time
        ApplicationRefreshPolicy: StackApplicationRefreshPolicy.RefreshOnSuccessfulApplication
    )
);
```

**Important notes:**

- Instant effects cannot have stacking data.
- For truly unique effects that can only be applied once, use `StackLimit: new ScalableInt(1)`.

**Example use cases:**

- Bleed effects that stack multiple instances.
- Unique debuffs (using `StackPolicy.AggregateByTarget` with `StackOverflowPolicy.DenyApplication` and stack limit of 1).
- Source-limited buffs (only one per source using `StackPolicy.AggregateBySource`).
- Effects that increase in power with multiple applications.


### Periodic Data

`PeriodicData` controls recurring execution of effects at defined intervals, allowing effects to repeatedly apply their gameplay impact over time. It is optional, and an effect is either periodic or non-periodic. You can't have a single effect that both applies temporary modifiers and executes periodic effects. See the [Periodic Effects documentation](periodic.md) for more details.

```csharp
var dotEffectData = new EffectData(
    "Poison",
    durationData: new DurationData(
        DurationType.HasDuration,
        new ModifierMagnitude(
            MagnitudeCalculationType.ScalableFloat,
            new ScalableFloat(8.0f)     // 8 second total duration
        )
    ),
    modifiers: [/*...*/],
    periodicData: new PeriodicData(
        Period: new ScalableFloat(2.0f),  // Execute every 2 seconds
        ExecuteOnApplication: true,       // Apply damage immediately on application
        PeriodInhibitionRemovedPolicy: PeriodInhibitionRemovedPolicy.ResetPeriod
    )
);
```

**Important notes:**

- Instant effects cannot have periodic data.
- For effects that need both temporary modifiers and periodic executions, create separate synchronized effects.

**Example use cases:**

- Damage over time effects (poison, burn, bleed).
- Healing over time effects (regeneration).
- Pulsing auras that apply effects regularly.
- Resource generation/consumption over time.

### Effect Components

[Effect components](components/README.md) extend and customize effect behavior through lifecycle hooks, enabling conditional application, tag management, and other specialized behaviors. They are optional and can be included in any number within an effect.

```csharp
var componentBasedEffectData = new EffectData(
    "Slow Aura",
    durationData: new DurationData(DurationType.Infinite),
    modifiers: [/*...*/],
    effectComponents: [
        // 50% chance to apply effect
        new ChanceToApplyEffectComponent(randomProvider, new ScalableFloat(0.5f)),
        // Add status tag while effect is active (automatically removed when effect ends)
        new ModifierTagsEffectComponent(
            tagsManager.RequestTagContainer(["status.slowed"])
        ),
        // Only apply to targets with specific tags
        new TargetTagRequirementsEffectComponent(
            applicationTagRequirements: new TagRequirements(
                RequiredTags: tagsManager.RequestTagContainer(["entity.living"]),
                IgnoreTags: tagsManager.RequestTagContainer(["status.immune.slow"])
            ),
            removalTagRequirements: new TagRequirements(
                TagQuery: TagQuery.MakeQueryMatchTag(tagsManager, tagsManager.RequestTagContainer(["status.cleansed"]))
            ),
            ongoingTagRequirements: new TagRequirements(
                IgnoreTags: tagsManager.RequestTagContainer(["status.resistant"])
            )
        )
    ]
);
```

**Built-in components:**

- **[AdditionalEffectsEffectComponent](components/additional-effects-effect-component.md)**: Applies further effects when the effect lands and when it ends.
- **[AttributeAccumulatorEffectComponent](components/attribute-accumulator-effect-component.md)**: Tallies how much this application actually moved an attribute, and publishes the total as a `SetByCaller` magnitude.
- **[AttributeRequirementsEffectComponent](components/attribute-requirements-effect-component.md)**: Checks attribute values for application, removal, and inhibition.
- **[BlockAbilityTagsEffectComponent](components/block-ability-tags-effect-component.md)**: Blocks abilities carrying the given tags from activating while the effect is active.
- **[CancelAbilityTagsEffectComponent](components/cancel-ability-tags-effect-component.md)**: Cancels active abilities selected by tag, on application or on each execution.
- **[ChanceToApplyEffectComponent](components/chance-to-apply-effect-component.md)**: Provides random chance for effect application.
- **[GrantAbilityEffectComponent](components/grant-ability-effect-component.md)**: Grants abilities while the effect is active.
- **[ImmunityEffectComponent](components/immunity-effect-component.md)**: Blocks incoming effects matching its queries while the effect is active.
- **[ModifierTagsEffectComponent](components/modifier-tags-effect-component.md)**: Adds tags while effect is active, which are automatically removed when the effect ends.
- **[RaiseEventEffectComponent](components/raise-event-effect-component.md)**: Raises a Forge event on the target and/or source at chosen points in the effect's lifetime.
- **[RemoveOtherEffectComponent](components/remove-other-effect-component.md)**: Removes active effects matching its queries when applied, never itself.
- **[SourceAttributeRequirementsEffectComponent](components/source-attribute-requirements-effect-component.md)**: Checks attribute values on the effect's source rather than its target.
- **[SourceTagRequirementsEffectComponent](components/source-tag-requirements-effect-component.md)**: Checks tag conditions on the effect's source rather than its target.
- **[StackThresholdEffectComponent](components/stack-threshold-effect-component.md)**: Applies further effects once the stack count reaches a threshold.
- **[TargetTagRequirementsEffectComponent](components/target-tag-requirements-effect-component.md)**: Checks tag conditions for application, removal, and inhibition.

You can also create custom components by implementing the `IEffectComponent` interface. See the
[Effect Components documentation](components/README.md) for the full reference.

### Custom Executions

[Custom Executions](calculators.md) implement complex logic beyond simple attribute modifications, allowing for sophisticated effects that can modify multiple attributes, transfer values between entities, or implement specialized gameplay mechanics. They are optional and can be included in any number within an effect.

```csharp
var executionBasedEffectData = new EffectData(
    "Life Transfer",
    durationData: new DurationData(DurationType.Instant),
    customExecutions: [
        new HealthTransferExecution(),  // Custom execution logic
        new KnockbackExecution()        // Another execution in the same effect
    ]
);
```

**Important notes:**

- Custom Executions are evaluated for all effect types, even duration effects that aren't periodic.
- For calculations using multiple attributes as input to calculate a single modifier that affects one attribute, consider using `CustomCalculationBasedFloat`.

**Example use cases:**

- Complex calculations that modify multiple attributes at once.
- Effects that transfer values between entities.
- Physics-based effects like knockback.
- Status effect management (dispelling, transforming).
- Conditional effects with complex logic.

### Cue Configurations

[Cues](../cues.md) provide visual and audio feedback for effects, helping communicate gameplay changes to players through effects, animations, sounds, or UI elements. They are optional and can be included in any number within an effect.

```csharp
var cueEnabledEffectData = new EffectData(
    "Fire Strike",
    durationData: new DurationData(DurationType.Instant),
    modifiers: [/*...*/],
    requireModifierSuccessToTriggerCue: CueTriggerRequirement.OnExecute,  // Only trigger if damage was dealt
    suppressStackingCues: false,               // Always trigger cues on stack changes
    cues: [
        new CueData(
            Tag.RequestTag(tagsManager, "cues.damage.fire").GetSingleTagContainer(),
            0, 100,                             // Min/max values for magnitude normalization
            CueMagnitudeType.AttributeValueChange,
            "CombatAttributeSet.CurrentHealth"  // Attribute to monitor for changes
        )
    ]
);
```

**Cue-related properties:**

- **RequireModifierSuccessToTriggerCue**: Specifies for which effect lifecycle events a cue should only trigger if at least one attribute was successfully modified by the effect's own operation — changes another effect is making to the same entity at the time do not count.
    - `None`: No modifier success required; cues may trigger regardless of success.
    - `OnApply`: Only trigger cues on application if at least one attribute is modified.
    - `OnUpdate`: Only trigger cues on update if at least one attribute is modified.
    - `OnExecute`: Only trigger cues on execution if at least one attribute is modified.
- **SuppressStackingCues**: When true, cues don't trigger when stacks are applied (only on initial application).

`RequireModifierSuccessToTriggerCue` uses the flags enum `CueTriggerRequirement`, allowing you to define for which lifecycle events modifier success should be required before cues trigger. This provides granular control over visual, audio, and UI feedback.

**Example use cases:**

- Visual effects for damage, healing, buffs.
- Sound effects for status changes.
- Camera effects for important gameplay moments.
- UI indicators for effect application/removal.

## Effect Activation Context

Effects can be applied with custom activation context data using the generic `ApplyEffect<TData>` method on `EffectsManager`. This allows you to pass arbitrary, strongly-typed context through the effect pipeline to custom calculators and custom executions.

### Applying Effects With Context Data

Use `ApplyEffect<TData>(Effect effect, TData contextData)` to apply an effect and provide custom runtime data for advanced logic:

```csharp
var contextData = new DamageContext(damage: 50, isCritical: true);
entity.EffectsManager.ApplyEffect(effect, contextData);
```

### Accessing Activation Context in Custom Calculators

Custom context data provided at activation is accessible from `EffectEvaluatedData` by using the `TryGetContextData<TData>(out TData? data)` method. This method is designed for use within custom calculators and custom executions.

```csharp
if (effectEvaluatedData.TryGetContextData(out DamageContext? data))
{
    // Use data.Damage, data.IsCritical, etc.
}
```

An `ActiveEffectHandle` has the same method, for reading the data of an effect that's active, and in a networked game [it can travel to clients](../networking/effects.md#custom-data).

Custom context data is most commonly consumed by [custom calculators and custom executions](calculators.md) for advanced behaviors. For thorough documentation and best practices on using effect activation context data, see the [Custom Calculators documentation](calculators.md#effect-activation-context).

## Best Practices

1. **Reuse Effect Definitions**: Create a library of effect templates for consistency.
2. **Layer Simple Effects**: Combine simple effects instead of creating overly complex ones.
3. **Use Tag Requirements**: Make effects conditional with tag requirements.
4. **Balance Attributes and Executions**: Use attributes for common mechanics and executions for complex ones.
5. **Handle Edge Cases**: Consider immunity, resistance, and other special cases.
6. **Modular Design**: Split functionality into separate effects for better maintainability.
7. **Test Interactions**: Effects can interact in unexpected ways; test combinations thoroughly.
8. **Think About Stacking**: Carefully define stacking policies to prevent unintended power scaling.
9. **Design with Curves**: Use curves for balancing and easier configuration of effect progression.
10. **Document Effects**: Create clear documentation for effects to aid debugging and balancing.
11. **Optimize Updates**: Be mindful of performance with many active effects.
12. **Store Effect Handles**: Keep references to `ActiveEffectHandle` for manually controlled effects.
