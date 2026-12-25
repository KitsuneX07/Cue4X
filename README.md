# Cue4X

Cue4X is a C# CLI and companion skill for AI agents exploring Unreal Engine game data. The goal is to let an agent find a package, inspect its objects and references, and preview or export selected assets without opening a desktop application.

**Current status.** The .NET 10 solution builds and includes a native library smoke test. The CLI entry point is a placeholder. The commands in the design documents and the companion skill are planned.

## Scope

- **Agent workflows.** Return compact, structured results with IDs an agent can reuse in later calls. Support targeted queries, format conversion and batch export.
- **Game compatibility.** Use [CUE4Parse](https://github.com/FabianFG/CUE4Parse) for parsing, including its game-specific presets. Reuse [FModel](https://github.com/4sval/FModel) configuration conventions and compatible community data without requiring FModel.
- **Explicit setup.** Use a saved profile for each game installation or build. The user supplies the game directory and any authorized data sources. Cue4X does not scan for installed games or discover or import FModel settings.
- **Read-only game data.** Write profiles, caches and exported files separately. Editing assets in place, repacking archives and creating mods are outside the current scope.

## Build and test

For Windows development, install the .NET 10 SDK, CMake and the Visual Studio C++ build tools. Run these commands from the repository root.

```sh
git submodule update --init --recursive
dotnet build
dotnet test --no-build
```

The smoke test checks that CUE4Parse can load its native library.

## Design

Start with the [CLI walkthrough](docs/cli.md#one-task-across-three-processes) or see [game profiles](docs/game-profiles.md) for preset selection and updates. The [glossary](GLOSSARY.md) defines the terms used in both documents.
