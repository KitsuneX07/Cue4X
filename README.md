# Cue4X

Find, inspect, and export Unreal Engine assets with your AI agent on **Windows x64**.

> Find the shield icons in my game's UI, show me a numbered preview, and save the second icon as a PNG.

Your agent turns a request like this into searches and decides which results to inspect. Cue4X reads the game files locally and gives the agent paths, object IDs, previews, and export results. You can also use the command-line tool directly.

<a id="windows-x64-installation"></a>
## 在 Windows x64 上安装

把这句话发给你的 AI 助手。

> 请按 https://github.com/KitsuneX07/Cue4X/blob/main/INSTALL.md 安装最新稳定版 Cue4X 和技能。

助手会从[同一稳定版](https://github.com/KitsuneX07/Cue4X/releases/latest)下载 CLI（含 .NET 运行时）和技能，分别校验后安装。默认位置是 `%LOCALAPPDATA%\Cue4X\bin` 和 `%USERPROFILE%\.agents\skills\cue4x`。可以分别指定两个目录，也可以只安装 CLI。[安装指南](INSTALL.md)

你可以让助手[查看文件位置](skills/cue4x/references/filesystem.md)、检查更新、升级旧版或[离线卸载](skills/cue4x/references/maintenance.md)。只有在你要求时才检查更新。默认卸载会保留配置、凭据和导出文件。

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
