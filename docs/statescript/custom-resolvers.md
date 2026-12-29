# Custom Resolvers

Property resolvers provide read-only computed values that nodes can bind to as input properties. Forge ships with several [built-in resolvers](resolvers/README.md), but you can create your own to expose any data source to graph nodes without writing custom node subclasses.

For an overview of the Statescript system, see the [Statescript overview](README.md). For how resolvers fit into the broader data flow, see [Variables and Data](variables.md).

## When to Create a Custom Resolver

Use a custom resolver when you need to expose data that the built-in resolvers don't cover. Typical scenarios:

- **Game-specific state**: Time of day, weather intensity, wave number, difficulty multiplier.
- **External system queries**: Distance to nearest enemy, number of allies in range, inventory item counts.
- **Derived calculations**: Combined values from multiple sources that don't map to a single attribute or tag.
- **Platform data**: Input device state, network latency, frame-rate-dependent values.

The advantage over reading data inside a custom node is **reusability**: a resolver can be bound to any node's input property, combined with `ComparisonResolver` for branching, or used across multiple graphs without duplicating logic.

## Implementing IPropertyResolver

Implement `IPropertyResolver` to create a resolver that returns a single `Variant128` value:

```csharp
public interface IPropertyResolver
{
    Type ValueType { get; }
    Variant128 Resolve(GraphContext graphContext);
}
```

- **`ValueType`**: The type this resolver produces (e.g., `typeof(float)`, `typeof(bool)`). Used at graph construction time for validation when binding properties to node inputs.
- **`Resolve`**: Called at runtime each time a node reads the bound property. Receives the current `GraphContext` for accessing entity data, variables, and activation context.

### Example: Constant Resolver

The simplest resolver holds a fixed value. This is essentially what `VariantResolver` does:

```csharp
public class DifficultyMultiplierResolver : IPropertyResolver
{
    private readonly float _multiplier;

    public DifficultyMultiplierResolver(float multiplier)
    {
        _multiplier = multiplier;
    }

    public Type ValueType => typeof(float);

    public Variant128 Resolve(GraphContext graphContext)
    {
        return new Variant128(_multiplier);
    }
}
```

### Example: Reading from the Activation Context

If you only need to expose a field or property from typed activation data, prefer the built-in `AbilityActivationDataResolver`. Write a custom resolver when you need custom conversion or more complex logic around the activation context.

Resolvers that need entity data should access it through the `GraphContext.ActivationContext`. When a graph is driven by an ability, this is an `AbilityBehaviorContext` containing the owner entity, source entity, and magnitude:

```csharp
public class EntityHealthPercentResolver : IPropertyResolver
{
    private readonly string _healthAttribute;
    private readonly string _maxHealthAttribute;

    public EntityHealthPercentResolver(string healthAttribute, string maxHealthAttribute)
    {
        _healthAttribute = healthAttribute;
        _maxHealthAttribute = maxHealthAttribute;
    }

    public Type ValueType => typeof(float);

    public Variant128 Resolve(GraphContext graphContext)
    {
        if (!graphContext.TryGetActivationContext<AbilityBehaviorContext>(out var context))
        {
            return default;
        }

        if (!context.Owner.Attributes.TryGetAttribute(_healthAttribute, out EntityAttribute? health)
            || !context.Owner.Attributes.TryGetAttribute(_maxHealthAttribute, out EntityAttribute? maxHealth)
            || maxHealth.CurrentValue == 0)
        {
            return default;
        }

        return new Variant128((float)health.CurrentValue / maxHealth.CurrentValue);
    }
}
```

Usage:

```csharp
graph.VariableDefinitions.DefineProperty("healthPercent",
    new EntityHealthPercentResolver(
        "CombatAttributeSet.Health",
        "CombatAttributeSet.MaxHealth"));

// Bind to a node input
timerNode.BindInput(TimerNode.DurationInput, "healthPercent");

// Or use in a comparison for branching
graph.VariableDefinitions.DefineProperty("isLowHealth",
    new ComparisonResolver(
        new EntityHealthPercentResolver(
            "CombatAttributeSet.Health",
            "CombatAttributeSet.MaxHealth"),
        ComparisonOperation.LessThan,
        new VariantResolver(new Variant128(0.25f), typeof(float))));
```

### Example: Reading from Graph Variables

Resolvers can also read from the graph's own mutable variables. This is useful for derived calculations that combine multiple graph values:

```csharp
public class ScaledDamageResolver : IPropertyResolver
{
    private readonly StringKey _baseDamageVariable;
    private readonly StringKey _multiplierVariable;

    public ScaledDamageResolver(string baseDamageVariable, string multiplierVariable)
    {
        _baseDamageVariable = baseDamageVariable;
        _multiplierVariable = multiplierVariable;
    }

    public Type ValueType => typeof(float);

    public Variant128 Resolve(GraphContext graphContext)
    {
        graphContext.GraphVariables.TryGetVar(_baseDamageVariable, out float baseDamage);
        graphContext.GraphVariables.TryGetVar(_multiplierVariable, out float multiplier);

        return new Variant128(baseDamage * multiplier);
    }
}
```

### Fallback Pattern

Follow the same defensive pattern used by the built-in resolvers: return a sensible default when data is unavailable. This keeps graphs functional even when contexts or data are missing.

```csharp
public Variant128 Resolve(GraphContext graphContext)
{
    // Return a default when the activation context isn't available
    if (!graphContext.TryGetActivationContext<AbilityBehaviorContext>(out var context))
    {
        return default; // zero value
    }

    // Return a default when the expected data isn't present
    if (!context.Owner.Attributes.TryGetAttribute(_attributeKey, out EntityAttribute? attribute))
    {
        return default;
    }

    // Happy path
    return new Variant128(attribute.CurrentValue);
}
```

## Implementing IArrayPropertyResolver

For resolvers that produce multiple values, implement `IArrayPropertyResolver`:

```csharp
public interface IArrayPropertyResolver
{
    Type ElementType { get; }
    Variant128[] ResolveArray(GraphContext graphContext);
}
```

- **`ElementType`**: The type of each element in the array (e.g., `typeof(int)`). Used for validation.
- **`ResolveArray`**: Returns an array of `Variant128` values.

Nodes read array properties through `GraphContext.TryResolveArray()`.

### Example: Array Resolver

```csharp
public class NearbyAllyCountResolver : IArrayPropertyResolver
{
    private readonly float _range;

    public NearbyAllyCountResolver(float range)
    {
        _range = range;
    }

    public Type ElementType => typeof(int);

    public Variant128[] ResolveArray(GraphContext graphContext)
    {
        if (!graphContext.TryGetActivationContext<AbilityBehaviorContext>(out var context))
        {
            return [];
        }

        // Query your game's spatial system for nearby allies
        int[] allyIds = FindAlliesInRange(context.Owner, _range);

        var result = new Variant128[allyIds.Length];
        for (int i = 0; i < allyIds.Length; i++)
        {
            result[i] = new Variant128(allyIds[i]);
        }

        return result;
    }

    private static int[] FindAlliesInRange(IForgeEntity owner, float range)
    {
        // Your game-specific spatial query here
        return [];
    }
}
```

Usage:

```csharp
graph.VariableDefinitions.DefineArrayProperty("nearbyAllies",
    new NearbyAllyCountResolver(10.0f));
```

If you do not need a custom implementation and only want to assemble an array from existing resolvers, prefer the built-in `ArrayResolver` or `EntityArrayResolver`:

```csharp
graph.VariableDefinitions.DefineArrayProperty("constants",
    new ArrayResolver(new PiResolver(), new EResolver()));

graph.VariableDefinitions.DefineObjectArrayProperty("participants",
    new EntityArrayResolver(
        new AbilityOwnerResolver(),
        new AbilityTargetResolver(),
        new AbilitySourceResolver()));
```

## Implementing Object-Lane Resolvers

`IPropertyResolver` and `IArrayPropertyResolver` cover the **value lane**: numbers, booleans, vectors and quaternions, all packed into `Variant128`. References — entities, effects, handles — travel the **object lane** instead, through a parallel pair of interfaces. Anything that returns a reference type belongs here; a spatial query returning `IForgeEntity[]` is the canonical case.

```csharp
// Each generic interface adds a strongly-typed Resolve to a non-generic base that carries the Type.
public interface IObjectResolver
{
    Type ValueType { get; }
    object? Resolve(GraphContext graphContext);
}

public interface IObjectResolver<out T> : IObjectResolver
{
    new T Resolve(GraphContext graphContext);
}

public interface IObjectArrayResolver
{
    Type ElementType { get; }
    object?[] ResolveArray(GraphContext graphContext);
}

public interface IObjectArrayResolver<out T> : IObjectArrayResolver
{
    new T[] ResolveArray(GraphContext graphContext);
}
```

Derive from the abstract bases rather than implementing the interfaces directly — `ObjectResolver<T>` and `ObjectArrayResolver<T>` supply `ValueType` / `ElementType` and the non-generic bridging for you:

```csharp
// A spatial query is engine-side, so this is exactly the kind of resolver a game supplies.
public class EnemiesInRangeResolver : ObjectArrayResolver<IForgeEntity>
{
    private readonly float _range;

    public EnemiesInRangeResolver(float range)
    {
        _range = range;
    }

    public override IForgeEntity[] ResolveArray(GraphContext graphContext)
    {
        if (!graphContext.TryGetActivationContext<AbilityBehaviorContext>(out var context))
        {
            return [];
        }

        return YourSpatialSystem.QueryEnemies(context.Owner, _range);
    }
}
```

Bind them with the object-lane counterparts of the `Define*` methods:

```csharp
graph.VariableDefinitions.DefineObjectProperty("nearestEnemy",
    new ObjectFirstResolver<IForgeEntity>(new EnemiesInRangeResolver(10f)));

graph.VariableDefinitions.DefineObjectArrayProperty("enemiesInRange",
    new EnemiesInRangeResolver(10f));
```

Four things follow from being on the object lane:

- **It composes with the built-in object-lane [array operations](resolvers/README.md#array-operations)** — `ObjectWhereResolver<T>`, `ObjectOrderByResolver<T>`, `ObjectExceptResolver<T>` and the rest — so filtering and sorting a custom entity query needs no further code.
- **Returning `IForgeEntity` is worth one more step.** Implement [`IEntityResolver`](resolvers/README.md#entity-resolvers) as well (or derive from a built-in that already does) so the result plugs straight into `AttributeResolver`, `TagQueryResolver` and the other entity-aware resolvers.
- **Arrays never return `null`.** Return an empty array when there is nothing to produce; single-value object resolvers may return `null`, which the graph reads as an absent value.
- **Never refill an object you already returned.** A lasting effect keeps its context data until it ends, so a refilled object would change under it. Build a new one each time you make data. Returning something that exists on its own, such as an entity, is fine.

## Composing Resolvers

Custom resolvers compose with built-in resolvers. The most common pattern is using a custom resolver as an operand in a `ComparisonResolver` to create data-driven conditions:

```csharp
// Custom resolver provides the value
var healthPercent = new EntityHealthPercentResolver(
    "CombatAttributeSet.Health",
    "CombatAttributeSet.MaxHealth");

// ComparisonResolver creates a boolean condition from it
graph.VariableDefinitions.DefineProperty("isLowHealth",
    new ComparisonResolver(
        healthPercent,
        ComparisonOperation.LessThan,
        new VariantResolver(new Variant128(0.25f), typeof(float))));

// ExpressionNode branches on the condition
var expression = new ExpressionNode();
expression.BindInput(ExpressionNode.ConditionInput, "isLowHealth");
```

You can also nest custom resolvers within other custom resolvers, as long as each one implements `IPropertyResolver`.

## Registering Resolvers

Custom resolvers are registered at graph construction time through `GraphVariableDefinitions.DefineProperty` (or `DefineArrayProperty` for array resolvers):

```csharp
var graph = new Graph();

// Single-value property
graph.VariableDefinitions.DefineProperty("timeOfDay",
    new TimeOfDayResolver());

// Array property
graph.VariableDefinitions.DefineArrayProperty("nearbyEnemies",
    new NearbyEnemyResolver(15.0f));
```

Once registered, any node can bind to the property by name:

```csharp
var timer = new TimerNode();
timer.BindInput(TimerNode.DurationInput, "timeOfDay");
```

### Type Validation

Use `ValidatePropertyType` at graph construction time to verify that a resolver's output type matches a node's expected input type:

```csharp
bool valid = graph.VariableDefinitions.ValidatePropertyType("timeOfDay", typeof(float));
// Returns true if the resolver's ValueType is assignable to float
```

## Resolution Order

When a node reads a named value through `GraphContext.TryResolve<T>()`:

1. **Graph variables** are checked first (mutable, per-execution state).
2. **Property definitions** (resolvers) are checked as a fallback (read-only, computed values).

This means a graph variable with the same name as a property definition will shadow the resolver. This can be useful for overriding a computed value with a fixed one during specific graph executions.

## Caching an Expensive Resolver

`Resolve` runs every time a node reads the bound property, which for a resolver bound inside an array lambda means once per element. If a resolver is expensive — a spatial query, a scan of the scene — and you know its answer cannot change within a single update pass, you can cache it against `GraphContext.UpdateStamp`:

```csharp
private GraphContext? _cachedContext;
private ulong _cachedStamp;
private Variant128 _cached;

public Variant128 Resolve(GraphContext graphContext)
{
    if (ReferenceEquals(_cachedContext, graphContext) && _cachedStamp == graphContext.UpdateStamp)
    {
        return _cached;
    }

    _cachedContext = graphContext;
    _cachedStamp = graphContext.UpdateStamp;
    _cached = /* the expensive computation */;
    return _cached;
}
```

`UpdateStamp` is a monotonic counter of update passes, advanced by the processor on both the frame and fixed rails so the two never share a value.

**The context is part of the key, and leaving it out is the mistake that looks like it works.** Resolver instances belong to the shared `Graph`, not to one execution of it, so every processor running that graph calls the *same* resolver object with its *own* context — and two contexts reach the same numeric stamp at different moments. Keyed on the stamp alone, one entity's answer is served to another. The context check is also what makes the first call compute: a stamp-only cache starts with `_cachedStamp` and `UpdateStamp` both at zero, so the very first resolve — during `StartGraph`, before any update pass has run — returns an uncomputed value.

**Only the resolver can decide whether this is safe at all, and for most resolvers it is not.** Nodes also run in cascades *between* passes — an event listener firing, an ability activating, one node's message reaching the next — so a value held for a whole pass can be read after a Set Variable or a Set Position that changed what it was computed from. Anything reading graph variables, entity state, or world transforms is a poor candidate. This is why nothing in the framework caches property definitions on your behalf.

`UpdateStamp` is **not a clock and not a network tick**. It is local to one `GraphContext`, counts up for that context's whole life and is never reset — not even when a reusable `GraphProcessor` is started again, since resetting would let a cache entry from the previous execution match a stamp from the new one. A shared simulation tick is the opposite on both counts: it has to mean the same number on every peer, and it has to be settable, because reconciliation rewinds it. Read a network tick from your networking layer, never from here.
