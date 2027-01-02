# Files on Windows x64

For a location or privacy question, start with the active executable. These queries need no profile or game data. They do not contact GitHub.

```powershell
$exe = "$env:LOCALAPPDATA\Cue4X\bin\cue4x.exe"
& $exe paths
& $exe cache info
```

Use the user's actual executable if it differs. Report the returned paths privately. A location can exist in the report before its directory is created. Cache counts cover managed files only. Avoid pasting personal paths, profile JSON, private URLs, raw tool errors or key material into shared logs.

## Installation

The per-user root is `%LOCALAPPDATA%\Cue4X`, independent of `CUE4X_CONFIG_HOME`. Use `paths.installationRecord` to locate the record. PATH stays unchanged.

| Location | Contents |
| --- | --- |
| `installation.json` | Local agent record with `schemaVersion: 1`, `cli` (executable path and version or null) and `skills` (final directories and versions). Validate against disk before use. |
| `install.lock` | Exclusive file handle during changes. An idle lock file can remain. |
| `bin\` | Default CLI, runtime, libraries and licenses. Texture decoders may add `crunch.dll` or `tegra_swizzle_x64.dll`. |
| `tools\vgmstream\<version>\` | Optional decoder, libraries and inventory installed with explicit consent. |
| `backups\`, `temp\install\` | Older installations can leave backups and staging files here. Check for recovery needs before cleanup. |
| `temp\decode\<id>\` | Temporary audio input and WAV output, normally removed after decoding. User-supplied decoders and Lua libraries stay at their original paths. |

The default skill is `%USERPROFILE%\.agents\skills\cue4x`. Both CLI and skill roots can be customized independently. Each release payload carries `.cue4x-version` and `.cue4x-hashes`. Check [maintenance](maintenance.md) for legacy markers, same-volume backups and removal. Report any agent-created staging or backup paths privately.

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
