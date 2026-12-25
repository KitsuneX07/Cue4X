# Cue4X

**For AI agents:** Open [the Cue4X skill](skills/cue4x/SKILL.md) in this GitHub checkout and follow it with the installed or locally built CLI.

Cue4X is a C# CLI and companion skill for AI agents exploring Unreal Engine game data. The goal is to let an agent find a package, inspect its objects and references, and preview or export selected assets without opening a desktop application.

**Current status.** The CLI supports command discovery, offline parser preset search and saved local profiles. Use `search` to find mounted packages, then pass a returned ID to `inspect` to list exports and browse object properties. Use `preview` to compare numbered textures and pass the selected Texture2D object ID to `export` to write PNG, JPEG, WebP or TGA. Use `preview` to create a short WAV clip without playback. Export a SoundWave object or standalone WAV/Ogg Vorbis file with `--format audio` for original bytes or `--format wav` for PCM16. See [the inspection and export workflow](docs/cli.md).

## Scope

- **Agent workflows.** Return compact, structured results with IDs an agent can reuse in later calls. Support targeted queries, format conversion and batch export.
- **Game compatibility.** Use [CUE4Parse](https://github.com/FabianFG/CUE4Parse) for parsing, including its game-specific presets. Reuse [FModel](https://github.com/4sval/FModel) configuration conventions and compatible community data without requiring FModel.
- **Explicit setup.** Use a saved profile for each game installation or build. The user supplies the game directory and any authorized data sources. Cue4X does not scan for installed games or discover or import FModel settings.
- **Read-only game data.** Write profiles, caches and exported files separately. Editing assets in place, repacking archives and creating mods are outside the current scope.

## Windows x64 installation

Before the first [GitHub Release](https://github.com/KitsuneX07/Cue4X/releases), build from source below. Get the skill from GitHub now by opening `skills/cue4x/SKILL.md` in a checkout or copying the entire `skills/cue4x` folder into your agent's skills directory under a fresh name. Review local changes before updating that copy.

```powershell
git clone --depth 1 https://github.com/KitsuneX07/Cue4X.git
cd Cue4X
Get-Content .\skills\cue4x\SKILL.md
```

Once releases are available, review the checkout's installer and run it as a regular user in PowerShell. The self-contained CLI includes the .NET runtime. Run the same script again to upgrade to the latest stable release. To select a specific tag such as `v1.2.3`, use `.\install.ps1 -Version 1.2.3`. The script rejects downgrades.

```powershell
.\install.ps1
$bin = "$env:LOCALAPPDATA\Cue4X\bin"
$env:Path = "$bin;$env:Path"
Get-Command cue4x
cue4x --help
cue4x schema search
```

This PATH change lasts for the shell session. For persistent access add the bin directory once to your user Path in Windows Environment Variables and restart the agent. Use the full executable path if another command takes precedence.

Keep profiles, caches and output outside `bin`. Pause clients across sessions and let jobs finish before upgrading. The installer verifies SHA-256 and tests the staged CLI, checks for queued or running jobs and stops the current session's idle Daemon, discarding job history. It retains the previous directory as `backup-*` under `%LOCALAPPDATA%\Cue4X` and restores it on a failed switch. After an interrupted switch, inspect backups and rename the desired one to `bin` when that path is free.

For portable use download `cue4x-win-x64.zip` and `cue4x-win-x64.zip.sha256` from the same trusted release. Both methods rely on GitHub for the checksum. In the download directory run the following and keep the extracted files together.

```powershell
$zip = '.\cue4x-win-x64.zip'
if ((Get-FileHash $zip -Algorithm SHA256).Hash -ne (Get-Content "$zip.sha256" -Raw).Trim()) { throw 'Checksum mismatch' }
Expand-Archive $zip -DestinationPath .\portable
.\portable\cue4x.exe --help
.\portable\cue4x.exe schema search
```

## Build and test

For Windows development, install the .NET 10 SDK, CMake and the Visual Studio C++ build tools. Run these commands from the repository root.

```sh
git -c core.longpaths=true submodule update --init --recursive
dotnet build
dotnet test --no-build
```

In a new linked Windows worktree, you can replace the first command with `.\init-submodules.ps1` if the main worktree already has the submodules. Git still contacts the upstream repositories but copies cached objects into independent repositories with `--reference --dissociate`. Missing caches use the standard Git update.

Tests check native library loading and run the CLI in separate processes to verify output, diagnostics and exit codes.

### Local packaging check

From a fresh checkout with the recursive submodules initialized, run the following in PowerShell. Each build needs a fresh version directory under `artifacts`. The packager writes the ZIP and SHA-256 sidecar there. The test substitutes local files for GitHub downloads and uses a disposable profile and PATH in a child process.

```powershell
.\package.ps1 0.1.0
.\package.ps1 0.2.0
powershell.exe -NoProfile -ExecutionPolicy RemoteSigned -File .\tests\install.ps1
```

For clean-machine acceptance, copy the two artifact pairs, installer, test script and raw fixture directory with the same tree layout to a fresh Windows x64 VM without .NET or build tools. Run the last command as a standard user and check all PASS lines. Repeat the portable steps there and mount the sample with `.\portable\cue4x.exe info --profile <demo.json> --no-daemon` using the printed sandbox path. Expect two mounted archives.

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

On Windows a named profile may also use a user-controlled HTTPS service for authorized keys. Replace `keysFile` with `"keysEndpoint":{"url":"https://localhost/authorized","path":"$.inputs"}` to select a keysFile object. Use a credential-free URL. The current Windows user protects the combined cache with DPAPI. Look for `keysFile` in refresh changes and offline checks.

Save the settings offline with `cue4x profile create demo --from ./demo.json`. Run `cue4x profile update demo` to download and validate the mapping. A successful refresh lists `mappings` in `changed` when the bytes change. On failure, check the `mappings` flag on stderr for availability of the previous cache. Run `cue4x profile check demo` offline to verify it. Replacing the source, root or preset with `--from` requires a fresh download.

## Design

Start with the [CLI walkthrough](docs/cli.md#one-task-across-three-processes) or see [game profiles](docs/game-profiles.md) for preset selection and updates. The [glossary](GLOSSARY.md) defines the terms used in both documents.
