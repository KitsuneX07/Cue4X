---
name: cue4x
description: Use Cue4X to find, inspect, preview and export Unreal Engine assets. Also use for Cue4X installation, paths, storage, privacy, cache cleanup, release notes, update checks, upgrades, uninstallation, bug reports and feature requests.
---

# Cue4X

Cue4X reads authorized Unreal Engine data through an offline C# CLI. This file covers authorization boundaries, coverage judgment, task selection and failure recovery. Command syntax, option limits, formats and field names come from `--help` and the live schema. Read only the reference for the task at hand.

| Task | Read |
| --- | --- |
| Suspected bug, feature request or GitHub issue | [Reporting](references/reporting.md). Default to a sanitized local draft; public submission needs explicit user authorization. |
| File locations, disk usage, privacy or retention | [Files on Windows](references/filesystem.md) |
| Release checks, release notes, updates, cache cleanup or uninstalling | [Maintenance](references/maintenance.md). Only check for updates on request. |
| Discovery, filtering, properties, SQLite files, references or path verification | [Search and inspect](references/search.md) |
| Slow searches, asynchronous exports or job polling | [Background jobs](references/jobs.md) |
| Blueprint pseudocode, metadata, text, Lua, localization, shader caches, Verse, registries or embedded originals | [File formats](references/formats.md) |
| Textures, sprites, flipbooks and image files | [Textures and images](references/textures.md) |
| SoundWave, standalone tracks, CRI, FMOD or Wwise banks, optional audio tools | [Audio](references/audio.md) |
| Materials and material instances | [Materials](references/materials.md) |
| Static or skeletal meshes, sockets, Nanite, landscape or groom | [Meshes](references/meshes.md) |
| Worlds, class scenes or streaming sublevels | [Scenes](references/scenes.md) |
| Skeletons, sequences, poses, montages or composites | [Animation](references/animation.md) |
| Folder exports, ID-list exports, manifests or strict mode | [Batch exports](references/batches.md) |
| Installation snapshots and diffs | [Compare installations](references/snapshots.md) |

For a new installation, follow [INSTALL.md](https://github.com/KitsuneX07/Cue4X/blob/main/INSTALL.md). Use the verified installer and matching CLI from one stable GitHub Release. Never install from a checkout or build from source. No game profile is needed for installation or maintenance.

## Authorization boundaries

Start with the user's authorized data directory, build information, target and allowed output location. Ask for missing inputs. Never scan for installations, import FModel settings or fetch data automatically. Keep game data read-only. Keep configuration, caches and output outside that tree. Use private local files for authorized keys. Keep private paths and sensitive data out of shared reports. Inspect only the presence, field names or counts of secret inputs. Avoid printing their contents or passing through raw exception messages. Keep previews and exports local unless sharing is explicitly authorized.

## Run the CLI

Use the executable the user specified. When working from a trusted unpacked release, resolve `.\bin\cue4x.exe` relative to that release. For a standard installation, check `$env:LOCALAPPDATA\Cue4X\bin\cue4x.exe`. The installer leaves PATH unchanged. A failed PATH lookup alone does not establish that the CLI is missing. Ask before installing it.

Keep the resolved absolute path in `$exe` across directory changes. In the examples, replace `cue4x` with `& $exe` in PowerShell. Check `cue4x --help` and the live contract (for example, `cue4x schema search`) before choosing arguments, projections or conversions. Capture the exit code immediately. Parse JSON stdout even on failure and read stderr separately. Use `cue4x schema inspect` to distinguish package rows, children and selected leaves.

## Establish coverage

1. Search the offline preset catalog by title or known engine version. For example, `cue4x games search UE4_27` looks up a version. Prefer a matching specialized ID. Fall back to a generic preset only with evidence for that engine version. Resolve ambiguous builds with the user.
2. Use an authorized profile confined to the supplied root or write a private temporary JSON file with `root` and the exact returned `game` ID. For several authorized directories supply an ordered nonempty `roots` array in place of `root`. Relative inputs resolve beside that file. Add local `mappings` and `keysFile` paths only as supplied. Run `cue4x profile check ./demo.json` offline, substituting your file. Set `CUE4X_PROFILE` to its absolute path for subsequent calls in this task.
   Check `cue4x schema profile check` for direct file fields. For an authorized named source with `mappingsEndpoint` or `keysEndpoint`, inspect `cue4x schema profile create` and use `cue4x profile create demo --from ./demo.json` offline, then check the saved name. For `invalid_field` inspect `field` and `hint` and confirm how the file was supplied before diagnosing endpoint support.
   For a supplied named Windows profile with a user-controlled authorized HTTPS `keysEndpoint`, run `cue4x profile check demo` offline. Only on explicit refresh authorization run `cue4x profile update demo`, then check again. Substitute the saved name. Check `keysFile` and `mappings` availability after a failure. Keep endpoint details private.
3. Run `cue4x info` to test the actual mount. Compare `coverage.mounted`, `looseFiles` and `skipped` in info and search for the same version. Check `coverage.unavailableRoots` and narrow the directories on `globalConflict`. Limit claims to the configured directories even when `partial` is false. Check search for index-wide conflicts, which info leaves unmeasured. If loading fails, verify the preset, companion files and authorized inputs before proceeding. Search sees effective paths after patch overrides. Ambiguous paths can be omitted. Report skipped sources and conflicts even on empty pages. An incomplete mount cannot establish absence.
   The daemon can reuse partial mounts and hold submitted keys until eviction or shutdown. If access recovers without file changes, compare with `cue4x info --no-daemon` and use `cue4x daemon restart` to retry. Use `cue4x daemon stop` to release the mount immediately.
   Report profile check mappings as offline parsing and info mappings as mount loading. When asked to verify use, run `cue4x info --probe-mappings` with the same profile. It reuses local inputs and adds up to two isolated mounts. Report `status`, `scanned`, `truncated`, `attempted` and `succeeded`. Cite only `emptyTableMissingType` object IDs and property counts as evidence of use: the empty table failed on that class and the configured table decoded properties. Use inspect on that ID for follow-up. Report `missingType` as a missing class and `unknownPropertyIndex` as a sample conflict. Tagged objects, equal reads, generic errors and empty samples leave use unconfirmed. Keep `buildCompatibility` unknown and explain partial coverage.

## Select the target

Read `cue4x schema search` for required fields by mode, then [Search and inspect](references/search.md) for the selection and verification workflows: filters and scope, property and text scans, SQLite files, references and path verification.

Start narrow. Follow `next` with the same options and cursor until enough evidence is available. Pass each returned ID unchanged as one quoted argument. An empty result is evidence only when scope and scan coverage are complete.

## Choose the export

Run `cue4x schema inspect` to distinguish package rows, children and selected leaves. Copy the package row's object ID and look up its type in `cue4x schema export` under `result.modes.object.formats`. Check the format description and constraints before writing. Use `cue4x schema preview` to choose image or audio fields and `cue4x schema refs` to check import scope.

Then follow the task reference for the object type. Give export a fresh output directory. Verify each successful ID, written flag, path and byte count against the file. On partial success (6), retain successes and isolate failed IDs by code. For an occupied path, retry only the failed selection in a fresh directory. Require explicit permission to overwrite. Stop if correction needs new inputs. Report what was written and what failed.

## Failure recovery

For preview, export and jobs result, check each failed item's `code` and `hint`, including partial pages. Use `stage` and `unavailable` when present.

- `mount_failed`: run info with the same profile and check coverage.
- `stale_id` or `stale_cursor` with `mountChange`: compare `previousVersion` and `currentVersion` with `info.version`. Drop the cursor, search again and inspect to confirm the target before using a new ID. Never splice versions into IDs.
- `invalid_cursor`: check the original filters and fields.
- `unsupported`: compare the inspected type and options with the requested conversion. Only act on decoder-specific missing codes under the approval rules in [Audio](references/audio.md).
- `not_found`: check the slot and referenced targets.
- `mapping_required`: investigate mappings before retrying.
- `output_exists`: retry only the failed selection in a fresh directory.
- `result_too_large`: retry with the individual ID and `--fields`.
- `decode_failed`: check the input and decoder diagnostics; preserve bytes with raw.
- For failed exports record the package inspect row's type, object ID, format and options. Read `code`, `message`, `hint` and any `stage` from stderr or each failed stdout item on partial success. Report unknown causes when several stages share a code.

On any nonzero exit read stderr and keep usable stdout. Report skipped sources, conflicts and partial coverage even for empty pages. Never turn an incomplete mount into a claim of absence.
