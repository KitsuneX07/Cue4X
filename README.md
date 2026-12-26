# Cue4X

Find, inspect, and export Unreal Engine assets with your AI agent on **Windows x64**.

> Find the shield icons in my game's UI, show me a numbered preview, and save the second icon as a PNG.

Your agent turns a request like this into searches and decides which results to inspect. Cue4X reads the game files locally and gives the agent paths, object IDs, previews, and export results. You can also use the command-line tool directly.

## Windows x64 installation

Copy this request into your agent's chat.

```text
Install Cue4X and its skill from the latest stable release of https://github.com/KitsuneX07/Cue4X
```

[Installation instructions for AI agents](INSTALL.md) use the [latest GitHub Release](https://github.com/KitsuneX07/Cue4X/releases/latest). The installer includes the skill and downloads the matching CLI with its .NET runtime. You only need PowerShell.

The default install uses `%LOCALAPPDATA%\Cue4X\bin` for the CLI and `%USERPROFILE%\.agents\skills\cue4x` for the skill. You can ask your agent to show [where files are stored](skills/cue4x/references/filesystem.md), check for updates, clear previews, or [uninstall Cue4X](skills/cue4x/references/maintenance.md). Update checks run only on request.

## What you can ask

| Task | Example request |
| --- | --- |
| Find assets | List the folders that contain menu music and show me a few filenames from each. |
| Trace references | Which packages reference this texture? Show me their paths. |
| Compare previews | Make short audio previews of these two clips so I can pick one. |
| Export a selection | Export the selected meshes as GLB and tell me which ones failed. |

Give your agent the game data directory, the build or engine version if known, and a separate output directory. Cue4X treats game data as read-only. Use files you have permission to access.

Cue4X uses [CUE4Parse](https://github.com/FabianFG/CUE4Parse) and follows [FModel](https://github.com/4sval/FModel) profile conventions. FModel is optional. Some builds require a specific parser preset, mappings, or authorized keys. [Check support by asset type](docs/resource-capabilities.md#cue4x-coverage).

## Try it without a game

The repository includes a [small, synthetic UE 4.27 archive](tests/Cue4X.Tests/Fixtures/Base.pak). Copy `Base.pak` into a new folder named `Paks`. Save `demo.json` next to that folder.

```json
{"root":"./Paks","game":"GAME_UE4_27"}
```

With `cue4x` on your PATH, open PowerShell in the folder containing `demo.json`.

```powershell
cue4x profile check ./demo.json
$results = cue4x search Shield --profile ./demo.json | ConvertFrom-Json
$results.items | Select-Object path
cue4x inspect $results.items[0].id --profile ./demo.json
```

The search finds one package, `Fixture/Content/Shield.uasset`. Inspection shows **two** textures named `Shield`. Each has its own object ID, so you can select either one for export.

## Learn more

- [Choose a preset and save a game profile](docs/game-profiles.md)
- [Follow an asset from search to export](docs/cli.md#one-task-across-three-processes)
- [Build, test, and package Cue4X](docs/development.md)
- [Look up Cue4X terminology](GLOSSARY.md)
