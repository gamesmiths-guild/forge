# Effect Components

Effect Components in Forge allows developers to extend effect functionality through a modular, composable approach. Components can add custom behaviors, validation logic, and react to different events in an effect's lifecycle.

For worked examples, see [Extending Effects](../../guides/extending-effects.md). For how components fit into effects as a whole, see the [Effects overview](../README.md).

---

## Built-in Components

| Component | State | Applies to | Description |
|-----------|-------|------------|-------------|
| [AdditionalEffectsEffectComponent](additional-effects-effect-component.md) | Stateful | Any | Applies further effects when the effect lands and when it ends, each gated on the source, aimed at its own entity, and cleaned up on its own terms. |
| [AttributeAccumulatorEffectComponent](attribute-accumulator-effect-component.md) | Stateful | Instant / periodic | Tallies how much this application actually moved an attribute, and publishes the running total as a `SetByCaller` magnitude. |
| [AttributeRequirementsEffectComponent](attribute-requirements-effect-component.md) | Stateful | Any | Gates application, forces removal, and toggles inhibition from the target's attribute values. |
| [BlockAbilityTagsEffectComponent](block-ability-tags-effect-component.md) | Stateful | Duration | Blocks abilities carrying the given tags from activating while the effect is active. |
| [CancelAbilityTagsEffectComponent](cancel-ability-tags-effect-component.md) | Stateless | Any | Cancels active abilities selected by tag, on application or on each execution. |
| [ChanceToApplyEffectComponent](chance-to-apply-effect-component.md) | Stateless | Any | Gives the effect a random chance to apply, optionally scaling with level. |
| [GrantAbilityEffectComponent](grant-ability-effect-component.md) | Stateful | Any | Grants abilities for the effect's lifetime, or permanently from an instant effect. |
| [ImmunityEffectComponent](immunity-effect-component.md) | Stateful | Duration | Blocks incoming effects matching its queries while the effect is active. |
| [ModifierTagsEffectComponent](modifier-tags-effect-component.md) | Stateless | Duration | Adds tags to the target while the effect is active. |
| [RaiseEventEffectComponent](raise-event-effect-component.md) | Stateless | Any | Raises a Forge event on the target and/or source at chosen points in the effect's lifetime. |
| [RemoveOtherEffectComponent](remove-other-effect-component.md) | Stateful | Non-periodic | Removes active effects matching its queries when applied, never itself. |
| [SourceAttributeRequirementsEffectComponent](source-attribute-requirements-effect-component.md) | Stateful | Any | The same three gates as `AttributeRequirements`, evaluated against the effect's source or owner. |
| [SourceTagRequirementsEffectComponent](source-tag-requirements-effect-component.md) | Stateful | Any | The same three gates as `TargetTagRequirements`, evaluated against the effect's source or owner. |
| [StackThresholdEffectComponent](stack-threshold-effect-component.md) | Stateful | Stackable | Applies further effects once the stack count reaches a threshold, each optionally taken back when it drops. |
| [TargetTagRequirementsEffectComponent](target-tag-requirements-effect-component.md) | Stateful | Any | Gates application, forces removal, and toggles inhibition from the target's tags. |

To add a new component page, copy [effect-component-template.md](../../templates/effect-component-template.md) and add a row above.

---

## Choosing between tag requirements and Immunity/RemoveOther

[ImmunityEffectComponent](immunity-effect-component.md) and [RemoveOtherEffectComponent](remove-other-effect-component.md) overlap heavily with [TargetTagRequirementsEffectComponent](target-tag-requirements-effect-component.md), with the configuration inverted: the incoming effect declares its own vulnerability instead of the target declaring its reach.

Both cases are already expressible with tags alone:

```csharp
// Immunity, the tag way: the ward grants immune.fire...
new ModifierTagsEffectComponent(tagsManager.RequestTagContainer(new[] { "immune.fire" }));

// ...and every fire effect ignores targets that carry it. Tags are hierarchical, so one
// entry per effect covers the whole immune.fire.* tree.
new TargetTagRequirementsEffectComponent(
    applicationTagRequirements: new TagRequirements(
        IgnoreTags: tagsManager.RequestTagContainer(new[] { "immune.fire" })));

// Removal, the tag way: the cleanse grants status.cleansing...
// ...and every poison removes itself when it sees it.
new TargetTagRequirementsEffectComponent(
    removalTagRequirements: new TagRequirements(
        RequiredTags: tagsManager.RequestTagContainer(new[] { "status.cleansing" })));
```

**Start there.** It is less machinery, and tag requirements keep two capabilities the query components have no answer for:

- **Ongoing requirements / inhibition.** "Burns are *suppressed* while Fire Shield is up, and resume when it drops" has no immunity equivalent — immunity only refuses effects on arrival.
- **They are reactive.** Tag requirements re-evaluate on every tag change; Immunity and RemoveOther each fire once, at application. Different axis: "state changed, react" versus "something is arriving, decide".

Reach for the query components when the tag approach genuinely cannot express the case:

1. **An instant effect cannot remove through tags.** `ModifierTagsEffectComponent` is rejected on instant effects, so a Cleanse — naturally instant — has to become a short duration effect purely to hold a tag long enough. `RemoveOther` hangs off application and works on instants.
2. **Tag requirements only see the target's own tags.** They cannot see the incoming effect's source, level, or modifiers. "Immune to further damage from the entity that just hit me", "immune to anything modifying Health", "dispel what that enemy applied" are inexpressible.
3. **No partial stack removal.** Tag-driven removal always removes every stack; `RemoveOther` takes a stack count.
4. **Content you don't own** — plugins, data packs, effects authored elsewhere — cannot be retrofitted with ignore-tags.

Configuration volume is roughly a wash (50 effects each carrying one ignore-tag, versus 50 each carrying one effect tag plus a handful of queries). The real difference is qualitative: ignore-tags are single-purpose wiring, while [effect tags](../README.md#effect-tags) are reusable classification that queries, UI, and graphs can all key on.

---

## Core Concept

Components follow the composition pattern, allowing you to build complex effect behaviors without inheritance. Each component implements the `IEffectComponent` interface and can be attached to any `EffectData`.

```csharp
public readonly struct EffectData(
    // Other parameters...
    IEffectComponent[]? effectComponents = null)
{
    // Implementation...
    public IEffectComponent[]? EffectComponents { get; }
}
```

## Implementing Custom Components

### The IEffectComponent Interface

To create a custom component, implement the `IEffectComponent` interface:

```csharp
public interface IEffectComponent
{
    IEffectComponent CreateInstance();
    bool CanApplyEffect(in IForgeEntity target, in Effect effect);
    bool OnActiveEffectAdded(IForgeEntity target, in ActiveEffectEvaluatedData activeEffectEvaluatedData);
    void OnPostActiveEffectAdded(IForgeEntity target, in ActiveEffectEvaluatedData activeEffectEvaluatedData);
    void OnActiveEffectUnapplied(IForgeEntity target, in ActiveEffectEvaluatedData activeEffectEvaluatedData, bool removed, EffectRemovalReason reason);
    void OnActiveEffectChanged(IForgeEntity target, in ActiveEffectEvaluatedData activeEffectEvaluatedData);
    void OnOwnershipChanged(IForgeEntity target, in ActiveEffectEvaluatedData activeEffectEvaluatedData);
    void OnEffectApplied(IForgeEntity target, in EffectEvaluatedData effectEvaluatedData);
    void OnEffectExecuted(IForgeEntity target, in EffectEvaluatedData effectEvaluatedData);
    object? CaptureSnapshot();
    void RestoreSnapshot(object? snapshot);
    void OnRestoreDetach(IForgeEntity target, in ActiveEffectEvaluatedData activeEffectEvaluatedData);
    void OnRestoreAttach(IForgeEntity target, in ActiveEffectEvaluatedData activeEffectEvaluatedData);
}
```

The interface provides default implementations for all methods, so you only need to override the ones relevant to your component's functionality.

### Component Lifecycle Methods

#### CreateInstance

`CreateInstance` is called when the effect is applied and allows the component to provide either a shared (stateless) instance or return a new instance for per-application (stateful) data.

Override this method when your component holds data that must be isolated per-effect application, such as event subscriptions or runtime counters.

```csharp
public class ExampleComponent : IEffectComponent
{
    private int _someState;

    public IEffectComponent CreateInstance()
    {
        // Return a new instance so each effect application has its own state
        return new ExampleComponent();
    }
}
```

Use cases:

- Tracking data or resources that must not be shared across multiple effect instances.
- Managing event subscriptions or references tied to a specific application of an effect.
- Ensuring thread safety or isolation when effects are applied to different targets simultaneously.

#### CanApplyEffect

Called during the validation phase to determine if an effect can be applied. Return `false` to block the application.

```csharp
public bool CanApplyEffect(in IForgeEntity target, in Effect effect)
{
    // Custom validation logic
    return true; // Allow application by default
}
```

Use cases:

- Checking if target meets requirements.
- Implementing application chances.
- Restricting effects based on game state.

#### OnActiveEffectAdded

Called when a non-instant effect is added to a target. Return `false` to inhibit the effect.

```csharp
public bool OnActiveEffectAdded(IForgeEntity target, in ActiveEffectEvaluatedData activeEffectEvaluatedData)
{
    // Custom initialization logic
    return true; // Keep the effect active by default
}
```

Use cases:

- Adding temporary tags or flags.
- Setting up event subscriptions.
- Initializing effect-specific game state.

Anything that reacts here, such as a listener of a tag the effect gives, can end the effect while it's still being added. The components after this one aren't told of it then, `OnPostActiveEffectAdded` isn't called, and the effect applies nothing.

#### OnPostActiveEffectAdded

`OnPostActiveEffectAdded` is called after all components’ `OnActiveEffectAdded` callbacks have completed, and the effect has finished its initial application logic. At this point, the effect is fully initialized.

Override this method to perform actions that rely on other components being initialized, or when you need to trigger behaviors that should occur after the effect is completely active.

```csharp
public void OnPostActiveEffectAdded(IForgeEntity target, in ActiveEffectEvaluatedData activeEffectEvaluatedData)
{
    // Logic here runs after all initialization and validation is complete
    // For example, attempt activation if not inhibited
    if (!activeEffectEvaluatedData.ActiveEffectHandle.IsInhibited)
    {
        // Custom post-activation logic
    }
}
```

This is also the earliest point at which `ActiveEffectHandle.IsInhibited` is settled, so any component whose initial behavior depends on inhibition must decide here rather than in `OnActiveEffectAdded`.

Use cases:

- Conditionally activating abilities granted by earlier components.
- Synchronizing with other components after full effect application.
- Triggering animations, particles, or gameplay effects that should be delayed until the effect is stable.

#### OnActiveEffectUnapplied

Called when an effect is unapplied or a stack is removed.

```csharp
public void OnActiveEffectUnapplied(
    IForgeEntity target,
    in ActiveEffectEvaluatedData activeEffectEvaluatedData,
    bool removed,
    EffectRemovalReason reason)
{
    // Custom cleanup logic
    if (removed) {
        // Effect was completely removed
    } else {
        // Just a stack was removed
    }

    if (reason == EffectRemovalReason.Expired) {
        // The effect ran its course
    } else {
        // The effect was taken away early
    }
}
```

`reason` distinguishes an effect that ended on its own from one that was taken away:

- `EffectRemovalReason.Expired` — the effect ran out of duration. Only `HasDuration` effects can expire.
- `EffectRemovalReason.Removed` — the effect was removed through one of the `EffectsManager` removal methods before it could expire. Since `Infinite` effects have no natural end, every removal of one reports `Removed` or `Destroyed`.
- `EffectRemovalReason.Destroyed` — the effect's target was [torn down](../../simulation.md#ending-an-entity). A component that shouldn't react to its target's end, such as one that pays the caster back when a curse is dispelled, checks for it.

The same value drives the `interrupted` flag that cue handlers receive in `ICueHandler.OnRemove`: everything but `Expired` is an interruption.

Use cases:

- Removing temporary tags or flags.
- Cleaning up game state.
- Removing event subscriptions.

#### OnActiveEffectChanged

Called when an effect changes. This occurs specifically when:

- The effect level changes.
- Modifier values are updated.
- Stack count changes.
- Inhibition state changes.

```csharp
public void OnActiveEffectChanged(IForgeEntity target, in ActiveEffectEvaluatedData activeEffectEvaluatedData)
{
    // React to effect changes
}
```

Because this fires for every one of those reasons, a component reacting to only one of them — inhibition, typically — has to compare against its own tracked state rather than assuming the callback means what it wants.

Use cases:

- Updating related game systems.
- Adjusting dependent mechanics.

#### OnOwnershipChanged

Called when an active effect's owner or source changes: a stack handed the effect to another owner, or, on a [client](../../networking/effects.md#who-did-it), the owner or source left or came back.

```csharp
public void OnOwnershipChanged(IForgeEntity target, in ActiveEffectEvaluatedData activeEffectEvaluatedData)
{
    // Watch the new owner or source instead of the former one
}
```

Use cases:

- Moving a subscription from the former source to the new one.

A client without the entity sees `null`, though the server still has it. Let go of the former one and keep what the effect has until the next call.

#### OnEffectApplied

Called for all effects when applied, including instant effects and stack applications.

```csharp
public void OnEffectApplied(IForgeEntity target, in EffectEvaluatedData effectEvaluatedData)
{
    // React to effect application
}
```

Use cases:

- Triggering reactions to both instant and duration effects.
- Cross-effect interactions.

#### OnEffectExecuted

Called when an instant or periodic effect executes its modifiers.

```csharp
public void OnEffectExecuted(IForgeEntity target, in EffectEvaluatedData effectEvaluatedData)
{
    // React to effect execution
}
```

Use cases:

- Adding secondary effects based on execution results.
- Tracking execution statistics.
- Triggering additional gameplay reactions.

#### Rollback hooks

An [entity snapshot](../../rollback.md) keeps every active effect with its component instances, and a restore puts each instance's state back into the same object. A component that changes its own fields after `OnActiveEffectAdded`, or holds something outside its effect, such as an event subscription, takes part through four hooks. A stateless component, shared by every application, needs none of them.

| Hook | Called | Does |
|---|---|---|
| `CaptureSnapshot()` | When a snapshot is taken. | Returns what `RestoreSnapshot` needs to put the instance back, copying anything the instance changes in place, such as a list. |
| `OnRestoreDetach(target, data)` | First in a restore. | Lets go of what the instance holds outside its effect. |
| `RestoreSnapshot(snapshot)` | Once every instance has let go. | Puts the instance's fields back from what `CaptureSnapshot` returned. A snapshot can be restored more than once, so it copies out of it anything the instance goes on changing. |
| `OnRestoreAttach(target, data)` | Last in a restore. | Takes hold again, from the restored state rather than by resolving anything again. |

A restore is silent: none of them applies an effect, raises an event or fires a cue. Every component instance on the entity lets go newest first and takes hold again oldest first, each counted from just before its `OnActiveEffectAdded`, so subscriptions come back in the order they were first made, even around an ability an earlier component granted, and handlers sharing an event run in the same order after a restore. A hook that throws doesn't stop the restore, and its exception is rethrown once the restore completes.

```csharp
public class TagCounterComponent : IEffectComponent
{
    private Action<TagContainer>? _handler;

    public int Changes { get; private set; }

    public IEffectComponent CreateInstance() => new TagCounterComponent();

    public bool OnActiveEffectAdded(IForgeEntity target, in ActiveEffectEvaluatedData activeEffectEvaluatedData)
    {
        _handler = _ => Changes++;
        target.Tags.OnTagsChanged += _handler;
        return true;
    }

    public void OnActiveEffectUnapplied(
        IForgeEntity target,
        in ActiveEffectEvaluatedData activeEffectEvaluatedData,
        bool removed,
        EffectRemovalReason reason)
    {
        if (removed && _handler is not null)
        {
            target.Tags.OnTagsChanged -= _handler;
        }
    }

    public object? CaptureSnapshot() => new Snapshot(_handler, Changes);

    public void RestoreSnapshot(object? snapshot)
    {
        var restored = (Snapshot)snapshot!;
        _handler = restored.Handler;
        Changes = restored.Changes;
    }

    public void OnRestoreDetach(IForgeEntity target, in ActiveEffectEvaluatedData activeEffectEvaluatedData)
    {
        if (_handler is not null)
        {
            target.Tags.OnTagsChanged -= _handler;
        }
    }

    public void OnRestoreAttach(IForgeEntity target, in ActiveEffectEvaluatedData activeEffectEvaluatedData)
    {
        if (_handler is not null)
        {
            target.Tags.OnTagsChanged += _handler;
        }
    }

    private sealed record Snapshot(Action<TagContainer>? Handler, int Changes);
}
```

What the component did to the entity, such as tags it added or abilities it granted, comes back with the entity itself; the hooks only put back what the instance remembers about it.

### Creating Custom Components

Example custom component:

```csharp
// Component that tracks damage thresholds and applies additional effects
public class DamageThresholdComponent : IEffectComponent
{
    private readonly float _threshold;
    private readonly Effect _thresholdEffect;
    private readonly Tag _damageTakenTag;
    private float _accumulatedDamage;
    private EventSubscriptionToken? _damageEventToken;

    // damageTakenTag is the event to count, e.g. Tag.RequestTag(tagsManager, "events.combat.damage_taken")
    public DamageThresholdComponent(float threshold, Effect thresholdEffect, Tag damageTakenTag)
    {
        _threshold = threshold;
        _thresholdEffect = thresholdEffect;
        _damageTakenTag = damageTakenTag;
    }

    // Guarantees each effect application has its own unique instance and state
    public IEffectComponent CreateInstance()
    {
        return new DamageThresholdComponent(_threshold, _thresholdEffect, _damageTakenTag);
    }

    public bool OnActiveEffectAdded(IForgeEntity target, in ActiveEffectEvaluatedData activeEffectEvaluatedData)
    {
        _accumulatedDamage = 0f;
        // Count damage through Forge's Events system
        _damageEventToken = target.Events.Subscribe(_damageTakenTag, data =>
        {
            _accumulatedDamage += data.EventMagnitude;
            if (_accumulatedDamage >= _threshold)
            {
                _accumulatedDamage = 0;
                target.EffectsManager.ApplyEffect(_thresholdEffect);
            }
        });
        return true;
    }

    public void OnActiveEffectUnapplied(
        IForgeEntity target,
        in ActiveEffectEvaluatedData activeEffectEvaluatedData,
        bool removed,
        EffectRemovalReason reason)
    {
        if (removed && _damageEventToken is not null)
        {
            target.Events.Unsubscribe(_damageEventToken.Value);
            _damageEventToken = null;
        }
    }
}
```

Once written, document it: copy [effect-component-template.md](../../templates/effect-component-template.md), fill it in, and add a row to the [Built-in Components](#built-in-components) table.

### Accessing Component Instances at Runtime

When you apply a duration (non-instant) effect, you receive an `ActiveEffectHandle` from the `EffectsManager`. This handle provides access to the specific component instances that were created for this effect application.

This is useful if you need to check runtime state, interact with a component that manages resources, or access data (such as granted abilities or custom counters) unique to this particular effect instance.

#### Retrieving a Component Instance

You can retrieve a component instance of a given type using the handle's generic `GetComponent<T>()` method:

```csharp
// Apply an effect and get the handle.
ActiveEffectHandle? handle = entity.EffectsManager.ApplyEffect(new Effect(effectData, ownership));

if (handle is not null)
{
    // Retrieve a specific component instance used by this effect.
    var grantAbilityComponent = handle.GetComponent<GrantAbilityEffectComponent>();
    if (grantAbilityComponent is not null)
    {
        // Access runtime data exposed by the component
        IReadOnlyList<AbilityHandle> grantedAbilities = grantAbilityComponent.GrantedAbilities;
        // ... use grantedAbilities as needed
    }

    // You can also enumerate all component instances for additional logic
    foreach (var component in handle.ComponentInstances)
    {
        // Inspect or interact with component instances
    }
}
```

- `GetComponent<T>()` returns the first component instance of type `T` (or `null` if none exists).
- `ComponentInstances` exposes all component instances for this effect (may hold per-instance state).

**Typical use cases:**
- Accessing granted ability handles from a `GrantAbilityEffectComponent`.
- Inspecting or updating internal state on a custom component.
- Coordinating follow-up logic or queries in gameplay systems.

For more details on the structure of `ActiveEffectHandle`, see the [ActiveEffectHandle documentation](../README.md#activeeffecthandle).

### Advanced Component Integration

Components can be used to implement complex systems that integrate with your game's mechanics:

- **Combat Reaction System**: Components that trigger reactions between elements.
- **Cooldown Management**: Components that track and enforce cooldowns between effect applications.
- **Cross-Effect Coordination**: Components that coordinate between multiple active effects.
- **Attribute Threshold Monitoring**: Components that trigger effects when attributes cross thresholds.
- **AI Behavior Modification**: Components that adjust AI behavior when effects are active.

## Combining Components

Components can be combined to create complex effect behaviors:

```csharp
var complexEffectData = new EffectData(
    "Complex Effect",
    /* other parameters */
    effectComponents: new IEffectComponent[] {
        new ChanceToApplyEffectComponent(randomProvider, new ScalableFloat(0.5f)),
        new TargetTagRequirementsEffectComponent(/* requirements */),
        new ModifierTagsEffectComponent(/* tags to add */),
        new CustomEffectComponent() // Your own custom component
    }
);
```

## Best Practices

1. **Single Responsibility**: Each component should handle one specific aspect of behavior.
2. **Manage Resources**: Clean up any subscriptions or external resources in `OnActiveEffectUnapplied`, and let go of them and take hold again across a restore with the [rollback hooks](#rollback-hooks).
3. **Consider Performance**: Components are called frequently, so optimize for performance.
4. **Use Return Values Correctly**: Return `false` from validation methods only when you want to block behavior.
5. **Leverage Existing Components**: Combine with built-in components when possible.
6. **Component Composition**: Use multiple simple components instead of one complex component.
7. **Avoid Circular Dependencies**: Be careful not to create recursive loops with components that apply effects. See [Application cycles](#application-cycles) below.
8. **Error Handling**: Components should be robust against unexpected states and not throw exceptions. One that throws doesn't keep the effect from landing, changing, or ending whole: everything else follows, and the first exception comes out of the call that set it off.
9. **Documentation**: Document any requirements or assumptions your custom components make.
10. **Testing**: Test components in isolation and in combination with other components.

### Application cycles

Any component that applies an effect can start a chain: A applies B, B applies C. That is the whole point of [AdditionalEffectsEffectComponent](additional-effects-effect-component.md), and it is fine as long as the chain ends. It stops being fine when it closes into a loop — A applies B while B applies A — because each application is a nested call on the same stack.

`EffectsManager` cuts a cascade off once it nests more than 16 deep. The application that would have gone deeper is dropped and `Validation.Fail` reports it, so a development build throws a `ValidationException` naming the effect and a release build degrades to dropped applications rather than a stack overflow. The guard is a safety net, not a feature: a cycle that reaches it has already applied sixteen effects.

The counter lives on each entity's own manager, which still catches a cycle that bounces between entities — `EffectApplicationTarget.Source` aimed back at whoever cast it, say. A cycle by definition returns to a manager it has already entered, and it returns while that first call is still on the stack, so the decrement guarding it has not run yet and the depth keeps climbing. What a longer loop buys is a looser bound: a three-entity cycle gets 16 laps, not 16 applications.

Two things keep chains honest:

- **Gate the loop.** If two effects genuinely need to reference each other, have one grant a tag and the other carry `applicationTagRequirements` with that tag in `IgnoreTags`, so the second pass refuses itself.
- **Prefer one applier with several entries** over a chain of appliers. `onApplication` takes an array; three effects applied from one component are three applications at depth 1, not three levels of nesting.

Effects cannot name each other at construction — `EffectData` is immutable and each needs the other to exist first — so a cycle takes deliberate wiring to build. Mutable component state that is assigned after construction is the usual way one appears.
