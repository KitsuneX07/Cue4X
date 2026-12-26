# Files on Windows x64

For a location or privacy question, start with the active executable. These queries need no profile or game data. They do not contact GitHub.

```powershell
$exe = "$env:LOCALAPPDATA\Cue4X\bin\cue4x.exe"
& $exe paths
& $exe cache info
```

Use the user's actual executable if it differs. Report the returned paths privately. A location can exist in the report before its directory is created. Cache counts cover managed files only. Avoid pasting personal paths, profile JSON, private URLs, raw tool errors or key material into shared logs.

## Installation

The per-user installation root is `%LOCALAPPDATA%\Cue4X`. The installer leaves the system and user PATH unchanged.

| Location | What writes it and what remains |
| --- | --- |
| `bin\` | CLI, .NET runtime, libraries, version/checksum marker `.cue4x-install` and file inventory `.cue4x-files`. Certain texture decoders can unpack `crunch.dll` or `tegra_swizzle_x64.dll` here. The `licenses` subdirectory contains bundled third-party notices. |
| `uninstall.ps1` | Offline removal script from the matching release bundle. |
| `tools\vgmstream\<version>\` | Optional decoder executable, libraries and inventory. Installed only after explicit approval. User-provided decoders and Lua libraries stay where the user put them. |
| `backups\backup-<version>-<id>\` | After an upgrade the previous binary installation remains available. Older managed payloads are pruned after success. Unrecognized files are retained. |
| `install.lock`, `temp\install\<id>\` | Exclusive installer lock, downloaded ZIP, checksum and staging files. Normal completion releases the lock and removes staging. |
| `temp\decode\<id>\` | External audio decoding may write `track.<codec>` and `track.wav`, removed on completion. |

The CLI checks for abandoned installation and decoding directories on startup. Only marked, inactive directories older than 24 hours qualify. Locked or inaccessible files can remain. Atomic writes can briefly place a temporary file next to its destination.

The default skill lives at `%USERPROFILE%\.agents\skills\cue4x`. An explicitly selected skills directory takes precedence. The installed folder contains `SKILL.md`, `references\`, and for a managed release, `.cue4x-version` and `.cue4x-hashes`. During a switch the installer stages a sibling directory in the same skills directory. The [installation guide](https://github.com/KitsuneX07/Cue4X/blob/main/INSTALL.md) stages the release installer ZIP, checksum and extracted scripts and skill in `%TEMP%\cue4x-<guid>` until verification completes.

## Configuration and cache

The default data root is also `%LOCALAPPDATA%\Cue4X`. If `CUE4X_CONFIG_HOME` is set to an absolute directory, the data root is `<that directory>\Cue4X`. This redirects the following locations only. There is no automatic migration from older builds.

| Location under the data root | Creation and retention |
| --- | --- |
| `profiles\<name>.json` | Named profile creation or replacement. Contains game settings, absolute paths and possibly source URLs. Local mappings and key files are referenced by path. Direct JSON profiles stay in place. |
| `secrets\<hash>.dpapi` | Explicit authorized profile refresh. Windows DPAPI protects the keys for the current user and a reference to any paired mapping. Moving the protected record can make it unreadable. |
| `cache\mappings\<hash>.usmap` | Approved mapping downloads. Clearing these keeps the keys. The affected profile may need an explicitly authorized refresh before use. |
| `cache\indexes\` | `index build` writes a per-profile `.refs` file. A specialized Pak reader can generate text indexes in a per-archive `GeneratedIndex` folder here. Rebuild or regenerate after cleaning. |
| `cache\previews\` | PNG images and WAV clips may contain private asset data. The next preview write removes managed previews older than 24 hours and makes room within 256 MiB. Idle files can outlive a day. |

## Other locations

- `export --output` writes to the selected directory. `snapshot` writes the requested inventory file. Relative destinations resolve from the caller's directory. Keep these and any agent-created reports outside game and installation directories. The user controls their retention.
- The daemon keeps its active jobs and mount state in memory. Cue4X writes results to stdout and diagnostics to stderr. A host agent, shell, or external utility can persist its own transcripts, redirects or temporary files independently.
- For cleanup, upgrades, and removal, see [maintenance](maintenance.md). Never clear an entire parent directory to reclaim space.
