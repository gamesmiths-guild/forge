# Contributing to Forge

Pull requests are welcome, from typo fixes to bug fixes and features.

## Before you start

- **A bug:** [open an issue](https://github.com/gamesmiths-guild/forge/issues/new/choose), or send the fix right away if it's small.
- **A vulnerability:** report it privately, as [SECURITY.md](SECURITY.md) explains.
- **A feature, or a change in how something works:** start a [discussion](https://github.com/gamesmiths-guild/forge/discussions) first. It's better to agree on it before you write it.
- **Something in Godot:** nodes, resources, editors and samples live in [Forge for Godot](https://github.com/gamesmiths-guild/forge-godot).

## Building and testing

You need the .NET 10 SDK, 10.0.200 or later. An older one can't run the analyzer that checks line lengths.

```bash
dotnet build
dotnet test
dotnet format --verify-no-changes
```

The last one checks the style, and has to print nothing. Without `--verify-no-changes`, it fixes most of what it finds.

Every pull request runs all three, plus a NativeAOT build of `Forge.AotTests`, and can't be merged until they pass. On your first one, they start once a maintainer approves the run.

## What a change needs

- **Tests.** A fix comes with a test that fails without it, and a feature with tests of what it does.
- **Docs.** `docs/` describes what Forge does now, so update the pages your change affects and the XML comments of the public members it touches. The code in the Quick Start and the guides runs as tests in `Forge.Tests/Samples`: change the two together.
- **No warnings at all.** The build runs the Menees, Roslynator, Sonar and StyleCop analyzers, and `dotnet format` adds .NET's own style rules, all set in `.editorconfig`. Neither reports anything now, so whatever you see comes from your change, and CI fails on it. Turn a rule off only where it's wrong, with a `#pragma` around those lines and a comment that says why.
- **Lines of up to 120 columns**, counting a tab as four. The build warns about longer ones, and so does your editor.

The library also keeps to a few rules:

- **No engine dependency.** Code for one engine goes in that engine's plugin.
- **No runtime reflection.** Forge runs under NativeAOT, and a trimming or AOT warning fails the build.
- **Repeatable ticks.** Clients predict, roll back and replay, so the same state and input must give the same result: no wall clock, and random numbers only from an `IRandom`. See [Simulation Tick](docs/simulation.md).
- **Few allocations.** Code that runs every tick avoids them, and `Forge.Tests/Performance` keeps watch.
- **A new protocol version** when a network message's layout or what the prediction checksum covers changes: raise `Protocol.Version`, unless it's already higher than in the last release. It goes up once per release at most, so two builds of `develop` can share it and still not match: rebuild both ends when you test.

## Pull requests

- Branch from `develop` and open the pull request against it, with one change in each. `main` is the last release. When you fork Forge, untick **Copy the `main` branch only** to get `develop` too.
- The title goes into the release notes as it is, so write it as a sentence in the past tense: "Added game channels for a game's own traffic."
- Say what changed, why, and how you tested it.
- Commit messages follow `type(scope): summary`, such as `fix(net): cap the loopback free buffer pool`.
- You can write a change with AI, as long as you understand every line, have tested it, and answer the review yourself.
- CodeRabbit or Greptile may review your pull request. Fix what they get right, and say so when they're wrong.

Your contribution is licensed under the project's [MIT license](LICENSE), and everyone taking part follows the [Code of Conduct](CODE_OF_CONDUCT.md).
