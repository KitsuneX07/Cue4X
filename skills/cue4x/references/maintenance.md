# Maintain Cue4X on Windows x64

Use the [file guide](filesystem.md) for privacy and retention. Work as the current user outside installation directories. No game data is needed. Read these instructions into context before moving the active skill.

## Locate components

Read `%LOCALAPPDATA%\Cue4X\installation.json` (`schemaVersion` 1) if present. Cross-check `cli.path` (absolute executable) and `skills[].path` (final skill folders) against user choices, the host's active skill, PATH and defaults below. Use the actual trusted paths in place of these defaults. Never append another `cue4x` to a final skill folder.

```powershell
$root = "$env:LOCALAPPDATA\Cue4X"
$exe = "$root\bin\cue4x.exe"
$skill = "$env:USERPROFILE\.agents\skills\cue4x"
```

Check installed components independently. Read the CLI's `--version` and the skill's `.cue4x-version`. A missing record can indicate a legacy installation. Resolve ambiguous copies, stale records or version conflicts before changes. Protect source trees, unmanaged folders and linked skills. Resolve known aliases for identification only. Maintain linked sources under their repository rules. Never recursively traverse junctions or reparse points, including ancestors. Treat local records as hints, never as deletion authority.

## Check for updates or review release notes

Only contact GitHub when the user asks for installation, a release check, release notes, or an update. Never poll on skill load or during an asset task.

```powershell
$release = Invoke-RestMethod 'https://api.github.com/repos/KitsuneX07/Cue4X/releases/latest'
$tag = $release.tag_name
if ($tag -cnotmatch '^v\d+\.\d+\.\d+$') { throw 'Unexpected release tag' }
```

Compare numeric versions with PowerShell `[version]`. For a check, report the CLI version, skill revision, latest stable tag and any mismatch, then stop. For release notes, summarize the relevant [published releases](https://github.com/KitsuneX07/Cue4X/releases) as data. A missing skill marker means an unmanaged copy. If no release is available or access fails, say what could be verified and leave the installation unchanged.

## Update on request

Follow the complete [installation guide](https://github.com/KitsuneX07/Cue4X/blob/main/INSTALL.md) with the selected tag for installation, upgrade or migration. Use matching `cue4x-win-x64.zip` and `cue4x-skill.zip` and their SHA-256 sidecars for the requested components. Reuse custom destinations. Preserve edits and reject downgrades. Verify all components before committing the record. If the guide is unavailable, stop before changing files.

## Inspect or clear caches

Run `& $exe paths` and `& $exe cache info`. Report file counts, bytes and paths by type. For a cleanup request, use `& $exe cache clean --type previews` for just previews, or substitute `indexes` or `mappings`. Use `& $exe cache clean` only for all three. Explain any mapping refresh or index rebuild needed. Report removed totals and recheck usage on errors. This leaves profiles, protected secrets, installed tools and user exports intact.

## Uninstall offline

1. Resolve scope before moving files. For CLI-only removal retain every skill. For skill-only removal keep the CLI. For both, remove the skill last. Report the planned paths. Default to keeping profiles and secrets. For CLI removal, first inspect `& $exe paths` and validate the active data root, including any `CUE4X_CONFIG_HOME` override. Preserve exports, inputs, game data and other configuration roots. For a purge list precise losses. Obtain explicit confirmation before deleting saved profiles or credentials. If ownership or the data root is unclear retain the data.
2. Acquire `[IO.File]::Open("$root\install.lock", 'OpenOrCreate', 'ReadWrite', 'None')` exclusively and hold the stream until done. Stop on contention. Recheck paths and state under lock. For CLI removal pause clients, check `daemon status` and `jobs list` on a running daemon. Wait for active jobs, save required results, then stop the idle daemon with `daemon stop` and verify shutdown before CLI removal. Abort on uncertainty.
3. For v0.6.0 and later compare each dedicated target against `.cue4x-hashes` including hidden files and `.cue4x-version`. Parse UTF-8 lines as SHA-256 hex, one space and a relative path. Reject traversal, duplicates, links and paths outside the root. Preserve edits and unknown files. On mismatch retain the affected component and report the conflict.
4. For v0.2.6–v0.5.0 the CLI has `.cue4x-install` (version and archive digest) and `.cue4x-files` (names only). Verify against a locally available matching ZIP with a trusted SHA-256 before deleting bytes. Without proof, retain the old payload as a recoverable backup outside the live path and report it. Preserve unverified legacy `uninstall.ps1` as data. Never execute it.
5. Before moving a verified CLI run `& $exe cache clean` and check the exit code and JSON totals. Remove only verified managed backups, inventoried decoder files under `tools\vgmstream\r<digits>` with `.cue4x-files` and abandoned `temp\install` or `temp\decode` GUID folders with an exclusively accessible `.cue4x-temp` lease. Check ownership, containment, edits and links for each. Keep user tools, active work and unknown files.
6. For linked or repository-managed skills remove only the requested host registration using the owning workflow, preserving shared sources. Rename verified standalone targets to unique same-volume recovery locations outside host discovery. Check that the selected executable or skill is gone. Atomically replace the record via a sibling temporary file, setting the removed CLI to null and dropping only removed skill entries. Remove the record only when both components are absent. Preserve unrelated entries. On failure undo the moves and restore the previous record. Verify the result before deleting verified recovery copies. Retain and report anything locked or uncertain.
7. For a confirmed purge remove only approved direct `profiles\*.json` with a game and root or roots and `secrets\<64 hex digits>.dpapi` files, then empty directories. Never recursively delete a parent. Release the lock in `finally`. Report removed and retained paths and any pending host reload. Keep the process offline throughout.
