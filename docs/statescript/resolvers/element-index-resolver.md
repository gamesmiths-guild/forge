# ElementIndexResolver

> **Type:** `Gamesmiths.Forge.Statescript.Properties.ElementIndexResolver`
> **Output Type:** `int`

Resolves the zero-based index of the array element currently being iterated by an enclosing array resolver, or of the target an effect's [context data](effect-context-data-resolver.md#reading-the-target) is being resolved for. Use it inside nested "lambda" resolvers for index-aware predicates and projections.

## Constructor

```csharp
new ElementIndexResolver()
```

*(no parameters)*

## Behavior

- Reads the innermost element frame published on the graph context by an enclosing array resolver, or by an effect node for each of its targets.
- Returns a default `Variant128` (zero) when evaluated outside both.

## Usage

```csharp
// The current element's position in the iterated array
new ElementIndexResolver()
```

## Composition

```csharp
// Keep only the elements at even positions: numbers.Where((x, i) => i % 2 == 0)
new WhereResolver(
    new ArrayVariableResolver("numbers", typeof(int)),
    new ComparisonResolver(
        new ModuloResolver(new ElementIndexResolver(), new VariantResolver(new Variant128(2), typeof(int))),
        ComparisonOperation.Equal,
        new VariantResolver(new Variant128(0), typeof(int))));
```

## See Also

- [Resolvers Overview](README.md)
- [ElementValueResolver](element-value-resolver.md)
- [WhereResolver](where-resolver.md)
