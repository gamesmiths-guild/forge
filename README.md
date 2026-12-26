# Forge Gameplay System

[![CI](https://github.com/gamesmiths-guild/forge/actions/workflows/validate-project.yml/badge.svg)](https://github.com/gamesmiths-guild/forge/actions/workflows/validate-project.yml)
[![NuGet](https://img.shields.io/nuget/v/Gamesmiths.Forge.svg)](https://www.nuget.org/packages/Gamesmiths.Forge)
[![License](https://img.shields.io/badge/license-MIT-green)](LICENSE)

**A gameplay framework for C#, bringing Unreal’s Gameplay Ability System concepts to any engine.** Attributes, effects, abilities, gameplay tags, events, cues and visual ability scripting, plus server-authoritative networking with client prediction, with no engine dependency.

Every game rebuilds the same machinery: Health that can't go below zero, a poison that ticks, a buff that stacks to three, a fireball with a mana cost and a cooldown, a shield that blocks one kind of damage. Forge gives you that machinery once, as data and small interfaces, so it works the same in Unity, Godot, a custom engine, a server or a unit test. The same simulation runs on a fixed tick, rolls back and plays over the network, with each client predicting its own player.

```csharp
// A burn: -5 Health every half second, until removed.
var burning = new EffectData(
    "Burning",
    new DurationData(DurationType.Infinite),
    [new Modifier("HeroAttributes.Health", ModifierOperation.FlatBonus,
        new ModifierMagnitude(MagnitudeCalculationType.ScalableFloat, new ScalableFloat(-5)))],
    periodicData: new PeriodicData(new ScalableFloat(0.5f), true, PeriodInhibitionRemovedPolicy.ResetPeriod));

hero.EffectsManager.ApplyEffect(new Effect(burning, new EffectOwnership(hero, hero)));

// Your game loop drives time; Forge never reads a clock.
hero.EffectsManager.UpdateEffects(deltaTime);
```

## How it fits together

```mermaid
flowchart LR
    Effects["Effects<br/>instant · timed · periodic · stacking"] -->|modify| Attributes["Attributes<br/>Health, Mana…"]
    Effects -->|add / remove| Tags["Tags<br/>status.burning"]
    Abilities["Abilities<br/>costs · cooldowns · triggers"] -->|apply| Effects
    Tags -->|require · block · trigger| Abilities
    Events["Events"] -->|trigger| Abilities
    Effects -.->|cues| Presentation["Your particles,<br/>sounds and UI"]
    Abilities -.->|run| Statescript["Statescript graphs<br/>timers · listeners<br/>effects · events · cues"]
```

Attributes and tags only change through effects. That one rule is what lets every change be timed, stacked, blocked by an immunity, reacted to and shown to the player in the same way.

## Systems

- **[Attributes](docs/attributes.md)**: integer stats with min/max, layered modifiers and calculation channels, grouped in attribute sets.
- **[Effects](docs/effects/README.md)**: instant, timed and infinite effects, with [modifiers](docs/effects/modifiers.md), [periodic execution](docs/effects/periodic.md), [stacking](docs/effects/stacking.md), [components](docs/effects/components/README.md) and [custom calculators](docs/effects/calculators.md).
- **[Tags](docs/tags.md)**: hierarchical gameplay tags with queries, requirements and immunity.
- **[Abilities](docs/abilities.md)**: granting, activation, costs, cooldowns, tag rules, triggers and instancing.
- **[Events](docs/events.md)**: tag-routed gameplay events, optionally strongly typed, that can trigger abilities.
- **[Cues](docs/cues.md)**: presentation hooks that keep visuals and audio out of gameplay code.
- **[Statescript](docs/statescript/README.md)**: ability behavior as a graph of nodes and resolvers, built in code or in an engine's visual editor.
- **[Input](docs/input.md)**: one frame of a player's input per tick, abilities that activate from input actions, and graphs that read it.
- **[Simulation tick](docs/simulation.md) and [rollback](docs/rollback.md)**: a fixed, deterministic tick per entity, snapshots, world rewind and replays checked against the original run.
- **[Networking](docs/networking/README.md)**: one server in charge, with [replication](docs/networking/replication.md) of attributes, tags, effects, cues and graphs, client [prediction](docs/networking/prediction.md) with rollback, [predicted spawns](docs/networking/spawning.md), [lag compensation](docs/networking/lag-compensation.md) and lightweight [shots](docs/networking/shots.md).

## Get started

```shell
dotnet add package Gamesmiths.Forge
```

Then follow the **[Quick Start](docs/quick-start.md)**: a hero with Health and Mana, a burning effect, a cue and a heal ability with a cost and a cooldown, in about ten minutes. Its code runs in this repository's test suite.

After that: the [guides](docs/guides/README.md) for recipes and the [documentation overview](docs/README.md) for how each system works.

### Using an engine

Forge runs anywhere .NET 10 runs. Implement `IForgeEntity` on your game objects and advance them with `EntitySimulation.Tick` from your loop. [Simulation Tick](docs/simulation.md) shows what to call each step and each frame.

Using **Godot**? [Forge for Godot](https://github.com/gamesmiths-guild/forge-godot) adds nodes, Inspector resources, a tags editor, a visual Statescript editor, a GDScript API and a networking session node, plus playable samples, three of them networked.

## Installation

Forge targets **.NET 10**. In Unity that takes Unity 7, the first version to run on it.

- **NuGet (recommended):** `dotnet add package Gamesmiths.Forge`, or search for `Gamesmiths.Forge` in your IDE's package manager.
- **Precompiled:** download the `.dll` from the [Releases](https://github.com/gamesmiths-guild/forge/releases) page.
- **From source:** clone this repository and reference `Forge/Forge.csproj` from your solution.

The package ships with [Source Link](https://learn.microsoft.com/en-us/dotnet/standard/library-guidance/sourcelink) and symbols, so you can step into Forge's code while debugging.

## Project status

Forge is **feature complete**: everything planned for it is in. Version 1.0 comes once it has proved stable in a game project, and until then the API may still change between releases. The next milestone is a Unity plugin.

**Available:** attributes, effects (with stacking, periodic execution, components, custom calculators and executions), tags, abilities, events, cues, Statescript with its node and resolver library, input, a deterministic simulation tick with rollback and replays, networking with replication, prediction, predicted spawns, lag compensation and shots, and runtime validation.

## Contributing

Pull requests are welcome. [CONTRIBUTING](CONTRIBUTING.md) explains how to build, test and send a change. For questions and ideas, use the [discussions](https://github.com/gamesmiths-guild/forge/discussions).

## License

Copyright © Gamesmiths Guild. See [LICENSE](LICENSE) for details.
