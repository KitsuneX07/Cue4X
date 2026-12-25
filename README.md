# Cue4X

**For AI agents:** Open [the Cue4X skill](skills/cue4x/SKILL.md) in this GitHub checkout and follow it with the CLI built below.

Cue4X is a C# CLI and companion skill for AI agents exploring Unreal Engine game data. The goal is to let an agent find a package, inspect its objects and references, and preview or export selected assets without opening a desktop application.

**Current status.** The CLI supports command discovery, offline parser preset search and saved local profiles. Use `search` to find mounted packages, then pass a returned ID to `inspect` to list exports and browse object properties. Use `preview` to compare numbered textures and pass the selected Texture2D object ID to `export` to write PNG, JPEG, WebP or TGA. Use `preview` to create a short WAV clip without playback. Export a SoundWave object or standalone WAV/Ogg Vorbis file with `--format audio` for original bytes or `--format wav` for PCM16. See [the inspection and export workflow](docs/cli.md).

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

Tests check native library loading and run the CLI in separate processes to verify output, diagnostics and exit codes.

## Find a parser preset

After building, run these commands from the repository root. No game installation or profile is required.

```sh
dotnet run --no-build --project src/Cue4X.Cli -- --help
dotnet run --no-build --project src/Cue4X.Cli -- schema games search
dotnet run --no-build --project src/Cue4X.Cli -- games search Wuthering
```

The search returns `GAME_WutheringWaves` with base engine `GAME_UE4_26`. Keep the returned `id` to preserve game-specific behavior. A matching preset does not guarantee compatibility with a particular build.

## Check a local profile

Save this as `demo.json` beside a readable directory named `Paks`.

```json
{"root":"./Paks","game":"GAME_WutheringWaves"}
```

```sh
dotnet run --no-build --project src/Cue4X.Cli -- profile check ./demo.json
```

To reuse the settings from another directory, run these commands with a valid demo.json and accessible inputs.

```sh
cue4x profile create demo --from ./demo.json
cue4x profile list
cue4x profile check demo
cue4x profile update demo --from ./demo.json
```

Paths inside the profile resolve from its directory. The offline check reads only the configured inputs and never mounts archives. A successful result reports the preset and availability of each input. Omitted optional inputs return null. Invalid settings exit with 2. Missing or unreadable inputs and malformed mapping or key files exit with 5 and a diagnostic on stderr.

### Refresh a named mapping

For a named profile, replace `mappings` with a public HTTPS metadata source you approve. Use a credential-free URL without a query, fragment or embedded login. The first JSONPath match must be an absolute HTTPS download URL. Cue4X ignores remote filenames and disables redirects.

```json
{"root":"./data","game":"GAME_UE4_26","mappingsEndpoint":{"url":"https://example.invalid/builds","path":"$[0]['url','fileName']"}}
```

Save the settings offline with `cue4x profile create demo --from ./demo.json`. Run `cue4x profile update demo` to download and validate the mapping. A successful refresh lists `mappings` in `changed` when the bytes change. On failure, check the `mappings` flag on stderr for availability of the previous cache. Run `cue4x profile check demo` offline to verify it. Replacing the source, root or preset with `--from` requires a fresh download.

## Design

Start with the [CLI walkthrough](docs/cli.md#one-task-across-three-processes) or see [game profiles](docs/game-profiles.md) for preset selection and updates. The [glossary](GLOSSARY.md) defines the terms used in both documents.
