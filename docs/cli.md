# Cue4X CLI design

This document defines the target CLI v1 contract. Examples use fictional game data and shortened version tokens. See the [glossary](../GLOSSARY.md) for the distinction between packages, objects, and artifacts.

## One task across three processes

An agent wants the shield texture, but the package also contains a thumbnail. With `CUE4X_PROFILE` pointing to the game profile, the agent can search by path, select the object, and export it.

```sh
cue4x search T_Shield --limit 5
```

```json
{"items":[{"id":"pkg:7c91:Demo/Content/UI/T_Shield.uasset","path":"Demo/Content/UI/T_Shield.uasset"}],"next":null}
```

```sh
cue4x inspect 'pkg:7c91:Demo/Content/UI/T_Shield.uasset'
```

```json
{"items":[{"id":"obj:7c91:Demo/Content/UI/T_Shield.uasset#0","name":"T_Shield","type":"Texture2D"},{"id":"obj:7c91:Demo/Content/UI/T_Shield.uasset#1","name":"Thumbnail","type":"Texture2D"}],"next":null}
```

```sh
cue4x inspect 'obj:7c91:Demo/Content/UI/T_Shield.uasset#1' --fields name,value --limit 1
```

```json
{"items":[{"at":"/0","name":"Score","value":50}],"next":"..."}
```

Repeat the same projection with `--cursor` and the returned token. If the next row is also named `Score`, use its own selector.

```sh
cue4x inspect 'obj:7c91:Demo/Content/UI/T_Shield.uasset#1' --at /1
```

```json
{"selected":{"at":"/1","name":"Score","type":"IntProperty","value":51}}
```

```sh
cue4x export 'obj:7c91:Demo/Content/UI/T_Shield.uasset#0' --format png --output ./out
```

```json
{"items":[{"id":"obj:7c91:Demo/Content/UI/T_Shield.uasset#0","written":true,"path":"C:/out/T_Shield.png","bytes":18342}]}
```

Each ID is a complete argument. An agent with an object ID can export it immediately. No prerequisite `info` call, active selection, or implicit choice of the first object is required.

## Resource identity

Treat IDs as opaque and pass them back verbatim as one argument. [Why the mount version matters](adr/0001-package-and-object-identity.md).

| Target | Representation | Resolution |
| --- | --- | --- |
| Package | `pkg:<version>:<path>` | Exact visible provider path with forward slashes, original case and extension. |
| Standalone file | `file:<version>:<path>` | Exact visible non-package entry excluding package payloads. |
| Object | `obj:<version>:<path>#<slot>` | Zero-based decimal export slot in that package. |
| Property or collection element | Object ID plus `--at <selector>` | Follow the selector returned by object inspection within that object. |
| Reference | Target ID when resolvable | Otherwise return the original reference text and an unresolved reason. |

Escape literal `%`, `#`, `:` and control bytes in the path with UTF-8 percent encoding. Decode once. Resolve paths only against the mounted index. Never interpret an ID as a host file path. Use the package stem for discovery when starting from a display name or a `/Game` alias. Exact commands require returned IDs.

Use 64 uppercase hexadecimal digits for the mount version and ASCII decimal slots through Int32.MaxValue without leading zeros. Use uppercase escapes only for reserved characters and controls. Reject rooted paths, backslashes, empty or dot segments and drive prefixes. Malformed selections yield `invalid_argument`. A well-formed missing entry, wrong case or kind, or absent slot yields `not_found` in a complete mount. On `stale_id` or a validated stale mount cursor, diagnostics and failed items can include `mountChange.previousVersion` (the selection version) and `mountChange.currentVersion` (the resolving mount's `info.version`). Job results retain the versions at execution. Restart without the cursor, search again and inspect to confirm the target before using a new ID. Other inventories such as jobs have their own paging tokens.

A valid cursor with a different mount version yields `stale_cursor`, malformed versions yield `invalid_cursor`.

Enumerate visible [provider entries](https://github.com/FabianFG/CUE4Parse/blob/158f746974212528a4db518ffe7e2bbe10b30e83/CUE4Parse/FileProvider/Objects/GameFile.cs#L14-L27). Keep maps and assets with the same stem distinct. Exclude all provider package payload extensions even without a visible owner. Group duplicate paths using the provider's comparer and respect [archive read order](https://github.com/FabianFG/CUE4Parse/blob/158f746974212528a4db518ffe7e2bbe10b30e83/CUE4Parse/FileProvider/Vfs/FileProviderDictionary.cs#L201-L234). Expose the effective entry once. If two distinct sources tie for highest precedence, report `ambiguous_source` with their names and withhold that ID. Never break ties by mount timing.

## Commands and cost

Use verbs for asset operations. Keep resource types in results and format choices in arguments. Group preset discovery and persistent configuration under `games` and `profile`. These setup commands follow the [game profile design](game-profiles.md) and never mount game data.

| Call | Work and result |
| --- | --- |
| `paths` | Report the actual CLI directory and managed paths without requiring a profile. |
| `cache info` | Report files and bytes for generated previews, mappings and indexes, with absolute paths for each category. |
| `cache clean [--type previews\|mappings\|indexes]` | Remove managed files in the selected category or all three by default. Return counts and bytes removed. Profiles, keys, tools and exports remain. |
| `games search [text]` | List available engine and game-specific parser presets from the installed reader. |
| `profile list` | List saved profiles without inspecting installed games. |
| `profile create <name> --from FILE` | Save settings from an explicit JSON profile. |
| `profile check <name-or-file>` | Validate settings and report local input availability offline. |
| `profile update <name> [--from FILE]` | Replace settings from a file or, when omitted, refresh configured remote inputs. On Windows, `keysEndpoint` shares the `keysFile` availability flag and change label. |
| `info` | Mount and report version, mounted and unavailable archive counts, mapping availability and bounded diagnostics. A unique metadata-only IoStore global archive counts as mounted when its script metadata loads even without a directory index. Successful mounting alone says nothing about property decoding. |
| `search [text] [--under prefix]` | Filter visible package paths by literal substring and optional directory prefix at a segment boundary, both ordinal case-insensitive. Omit text to browse. Read only the index unless --scan is explicit. |
| `inspect --ids-file FILE [--cross-bank] [--limit N] [--cursor TOKEN]` | Read root pages of mixed package, object and standalone IDs in input order, including repeats. |
| `inspect <file-id> [--table NAME] [--columns LIST] [--where COLUMN=VALUE] [--find TEXT] [--blob-strings]` | List SQLite tables, preview rows or search TEXT cells in one mounted database. See [SQLite files](#sqlite-files). |
| `inspect <file-id> [--at selector]` | Slice mounted text (including plain Lua source) or page through JSON, localization or shader metadata documents. |
| `inspect <package-id>` | List export slots in ascending order with name and type when known. Prefer export metadata. Keep unknown types explicit as `null`. |
| `inspect <object-id> [--at selector]` | Decode the selected object as needed. List one level of properties or elements, or return a selected scalar. Do not follow references automatically. |
| `index build` | Explicitly replace the traditional Pak import index for one profile. |
| `refs <package-id>` | Find direct incoming package imports. The target selects `iostore-imports` or `pak-imports`. |
| `preview <audio-id> [--audio-format KEY] [--duration-ms N]` | Write the first 1–30000 ms of one track as PCM16 WAV (default 5000 ms). |
| `preview <image-id>... [--size N]` | One image at source size or fit within N pixels without enlargement (64–512). For 2–16 IDs, render a numbered row-major sheet (default 256 per cell). |
| `export <id>... --format media [--media-index N] --output DIR [--overwrite]` | Extract FMOD PCM16 ranges as .pcm and PCM8/32 as native-depth WAV, full GCADPCM (1, 2, 6 or 8 channels), IMA ADPCM or FADPCM blocks as PCM16 WAV, single-stream Layer III as MP3, Vorbis as Ogg or indexed Wwise BNK/PCK ranges as opaque .wem files. |
| `export <id>... --format embedded --output DIR [--overwrite]` | Extract original object payloads or embedded script text from one exact slot or every applicable slot of a package. |
| `export <id>... --format cpp --output DIR [--overwrite]` | Write UTF-8 Blueprint pseudocode for a package (`Name.cpp`, class exports in slot order) or one class object (`Name.<slot>.cpp`). |
| `export <id>... --format metadata --output DIR [--overwrite]` | Write a legacy or IoStore package summary and ordered import and export maps. |
| `export <id>... --format json --output DIR [--overwrite]` | Write all package exports, one exact object slot, or one parsed standalone JSON, localization, asset registry, binary configuration, shader, pipeline-cache, Verse path lookup or Oodle dictionary header document per explicit ID. |
| `export <id>... --format heightmap\|weightmap\|gif\|png\|jpeg\|webp\|tga\|hdr\|audio\|wav\|glb\|psk\|usda\|pskx\|uemodel\|abc\|psa\|ueanim\|uepose\|material\|material-png [--audio-format KEY] [--quality N] [--lod INDEX\|all] [--nanite none\|only\|first\|last] [--morph-targets] [--streaming-level OBJ] [--mip INDEX\|all] --output DIR [--overwrite]` | Write one primary per ID in input order (1–20). PNG and WebP also accept PaperSprite and PaperFlipbook. GIF accepts only PaperFlipbook. Static texture formats accept Texture2D, Texture2DArray and TextureCube object IDs. `material` and `material-png` accept MaterialInstanceConstant object IDs; `usda` accepts Material or MaterialInstanceConstant for a standalone preview. PSKX and UEMODEL accept Skeleton object IDs. ABC accepts GroomAsset object IDs. UEPOSE accepts additive PoseAsset object IDs. PSA, UEANIM and USDA accept AnimSequence, AnimMontage and AnimComposite object IDs. GLB, USDA and UEMODEL accept StaticMesh and SkeletalMesh object IDs. GeometryCollection object IDs support GLB, USDA, PSKX and UEMODEL at conventional LOD 0 (default, 0 or all). Piece-local vertices use the Transform parent hierarchy and positive scales. Nanite and sockets are unavailable for collections. Landscape proxies and LandscapeComponent object IDs also accept heightmap and weightmap. They accept GLB, USDA, PSKX and UEMODEL for terrain geometry in component-relative coordinates. ActorX uses PSKX for static meshes and PSK for skinned meshes. Audio accepts SoundWave object IDs and standalone track file IDs. |

**Inspection.** A child row carries an `at` selector, a name or index, a type and a scalar value, reference, or child count when known. Selectors are slash-separated zero-based child ordinals in serialized order, e.g. `/3/0`. They are relative to the object root, independent of pagination and projection. Preserve repeated property names and distinguish a missing child from a null value. Represent maps as ordered key/value entries. If order cannot be reproduced, report the limitation instead of issuing unstable selectors.

For example, an object page can contain the following rows. Reuse the object ID with `--at /1` to list the array elements. Page two still uses ordinals relative to the original collection.

```json
{"items":[{"at":"/0","name":"Label","type":"StrProperty","value":"Shield"},{"at":"/1","name":"Variants","type":"ArrayProperty","count":4}],"next":null}
```

**Coverage.** The pinned [ScanForPackageRefs](https://github.com/FabianFG/CUE4Parse/blob/158f746974212528a4db518ffe7e2bbe10b30e83/CUE4Parse/FileProvider/Vfs/AbstractVfsFileProvider.cs#L560-L580) can return an empty list for an unsupported target. Check the target and eligible headers first. Return `unsupported` if there is no applicable index. Report skipped sources as partial coverage. Even complete results within this scope make no claim about soft references or individual properties. Outgoing object references are visible through inspection.

Run `cue4x search Target` on the generated IoStore fixture in `RefsTests.cs`, then copy a package ID into `cue4x refs "$package" --limit 1`. Follow `next` with the same target and fields. Each row retains the importing package ID. Use `cue4x inspect "$source"` on a returned ID, then inspect an export ID to check outgoing object values when payloads are available.

For an IoStore target, read only primary store entries in IoStore headers. A missing target entry returns `unsupported` (5). For a traditional Pak target, run `cue4x refs "$package" --fields path` to query effective cooked Pak packages. This reads summaries, names and imports without mappings or exports. Match top-level /Script/CoreUObject Package imports by full mounted path. Pak extraction may read a whole entry. Entries over 64 MiB, unsupported layouts and malformed tables count as failed. The default `source: "live"` scans each page. Mount, info, search and refs never build an index.

For repeated Pak queries run `cue4x index build --profile ./demo.json`. This foreground scan atomically replaces `Cue4X/cache/indexes/<SHA256-of-absolute-profile-path>.refs` under the caller’s local application data directory or absolute `CUE4X_CONFIG_HOME`, outside all data roots. Both saved names and explicit files use the resolved JSON path (UTF-8, case-sensitive). Keep this directory private and writable. Rebuild explicitly after upgrading. Cue4X ignores legacy files beside external profiles. It stores package paths and incoming IDs in plaintext. Allow disk space for both old and new files. Exit 6 publishes partial coverage including conflicts, other formats, unavailable sources and failed reads. Exit 5 with index_unavailable indicates mount or storage failure. Interruption before publication leaves the previous file usable.

Each Pak page checks the checksum and mount version, including ordered roots and archive metadata. A match returns `source: "index"` and build coverage. Missing, unreadable, corrupt or stale files trigger live scanning. Rebuild after changes, especially replacements preserving size and modification time. IoStore always reports live. An empty partial page leaves incoming usage uncertain.

`coverage.scanned` counts successfully checked effective packages. `coverage.skipped` includes unavailable archives, ambiguous paths, packages outside the selected format (`outside`) and unusable entries in it (`failed`). Mixed mounts therefore return partial results in either direction. Any skip yields `partial` (6) even on an empty page. Only a complete empty first page establishes zero direct imports in that scope. Soft references, optional segments, transitive edges and property-level usage require separate evidence.


### Manage local mounts

Run `cue4x daemon status` to see `running`, completed provider opens (`opens`) and validated reuses (`hits`) since startup. Polling leaves the idle deadline intact. Use `cue4x daemon stop` before replacing binaries or archives and `cue4x daemon restart` to start empty. Use `cue4x info --no-daemon --profile ./demo.json` or `cue4x search --no-daemon --profile ./demo.json --limit 1` for an independent comparison. Search evaluates each page against the effective resource index of the validated mount. A new mount discards that index and invalidates cursors when the version changes. A busy or incompatible endpoint can return `daemon_unavailable` (5). Compare elapsed CLI time separately from opens and hits.

For `daemon_unavailable`, read the diagnostic `stage`. Startup, connection, greeting and version checks report `startup`, `connect`, `handshake` and `version`. A transient connection or greeting I/O failure can trigger one fresh connection before sending. A version mismatch requires compatible binaries. Check active jobs before restarting. A `request` failure occurs during request preparation. Once a write begins (`send`) or a reply is expected (`response`), the CLI never resends automatically. Check jobs, manifests, receipts and output files before retrying failed or unattempted work.

### Check a mount

Run `cue4x info --profile ./demo.json` to open local Pak and IoStore indexes and loose files. For example, the generated Pak pair can produce the following summary (version abbreviated).

```json
{"version":"...","mounted":2,"unavailable":0,"looseFiles":0,"mappings":false,"partial":false,"coverage":{"sourceScope":"profile-root","gameCoverage":"unknown","mounted":2,"looseFiles":0,"scanned":2,"skipped":0}}
```

For info and search, `coverage.sourceScope` is `profile-root`. Only recognized sources under configured directories count. For multiple directories, the first occurrence of an overlapping file sets its loose mount point. Each directory uses its own project or folder prefix. Changing directory order changes the version. Archive read order decides patch precedence. Ties at the highest order block fallback and dependency lookup. A package uses its own archive’s `.uexp` and `.ubulk` first, then global fallback. Ambiguous fallback payloads block the affected package. Coverage lists inaccessible directories in `unavailableRoots` by one-based position and flags competing global IoStore metadata with `globalConflict`. Use `globalSources` to narrow the profile to one global source. Multiple global candidates disable IoStore registration before metadata loading. Independent Pak and loose sources remain available. Usable partial mounts return 6 and no usable mount returns 5. `coverage.gameCoverage` stays `unknown` even with `partial:false`. Compare `coverage.mounted` and `coverage.looseFiles` across operations. Search reports `coverage.conflicts` across the entire mounted index before filtering, counting paths with equal-priority sources that cannot be resolved. Search lists up to four sources for the first conflict in `coverage.conflictSources`. Info skips this check, so an omitted count is unknown.

Info and search list normalized profile rules in `coverage.excludeDirectories`. `coverage.excluded` counts distinct directories pruned across roots, including each matched subtree once without reading its contents. Absent rules match zero directories. Excluded directories contribute to none of `ignored`, `skipped` or `scanned`. Changing the rule set changes the mount version, invalidates IDs and cursors and requires rebuilding the Pak reference index, even when the same files mount.

Coverage counts sources. Each mounted archive and each indexed loose file contributes one to `scanned`. Each unavailable archive contributes one to `skipped`. A companion .ucas file belongs to its .utoc source. A loaded mapping sets `mappings` to true. Check individual properties separately. If no archive mounts and no loose package is available, expect `mount_failed`. Use `profile check` to diagnose missing local inputs.

Info and search count confirmed foreign archives in `coverage.ignored`. They contribute
to neither `scanned` nor `skipped`. An unregistered file with a ZIP local header,
an end record and a readable central directory can be ignored. This bounded check
covers standard ZIPs without comments (up to 4,096 entries and a 1 MiB directory).
It does not extract files or verify payloads. Inconclusive checks still affect coverage.

Run `cue4x info --explain` to count unavailable sources by reason and read `items` in pages.
Match each `rootN` to the one-based position in the profile. Paths are relative to that directory,
with `.` for a directory scan failure. A missing companion means the reader requested a file
that could not be found. An unreadable archive without specific evidence stays `unknown`.
Use `--limit` and repeat with `--cursor` from `next` until null. Counts cover all pages.
Exit 6 means partial coverage. On exit 5, check stdout for diagnostics even when no mount
was usable. Failures before source discovery can leave stdout empty. Run mapping probes separately.

When configured, `profile check` and a successful endpoint refresh report `keys.main`
(presence) and `keys.dynamic` (valid non-main entries). With no source, `keys` is null.
`keysFile` keeps its offline availability meaning. In `info --explain`, `keys.required`
counts registered sources needing an external key for their index. `matched` counts
those with a corresponding configuration and `missing` counts the rest. A match
does not establish that the archive opened successfully.

### Mapping evidence

Use `cue4x profile check ./demo.json` for offline availability and parsing. In `cue4x info`, `mappings:true` confirms that the mount loaded a table. To investigate actual use, run `cue4x info --profile ./demo.json --probe-mappings`. Only this option adds `mappingProbe`. It uses local inputs and up to two additional isolated mounts shared across the sample. A broken configured mapping still fails the mount. A skipped archive still gives partial output and exit 6.

Read `status` first. Only `sampled` completed the scan. `notLoaded` skips comparison, `sourceChanged` means the mounts differed, and `probeFailed` leaves the result unknown. In `effective-packages` scope, `scanned` counts up to the first 16 unambiguous package paths in ordinal order after overrides. `truncated` signals additional packages. Only slot zero of each resolved unversioned package is eligible. `attempted` counts object comparisons. Package IDs record earlier skips or failures. Object IDs identify the exact export for follow-up with `inspect` on the same version.

| Sample reason | Evidence |
| --- | --- |
| `emptyTableMissingType` | The same export failed directly on its class lookup with an empty type table. The loaded table decoded one or more properties. Only these objects count toward `succeeded`. |
| `missingType` | Both readers lacked the required class mapping. |
| `unknownPropertyIndex` | The supplied table could not resolve the index of a property with a nonzero value for this sample. Check the preset and schema together. |
| `tagged`, `noExport`, `noDifferenceObserved` | Tagged properties, no export or a readable control leave use unobserved. |
| `sourceChanged`, `unresolvedExport`, `decodeFailed`, `inconclusive` | The comparison lacks reliable evidence. |

`properties` counts decoded properties supporting positive evidence. `buildCompatibility` remains `unknown` because no verified build identity binds the mapping to the game. Zero attempts, matching reads and successful samples all leave unsampled objects undetermined.

## Mount lifetime

For `info`, `search`, `inspect`, `placements`, `index build`, `refs`, `preview` and `export`, select a [saved profile or explicit JSON file](game-profiles.md#reuse-a-profile) with `--profile <name-or-file>` or `CUE4X_PROFILE`. Resolve relative output paths against the caller's working directory. Treat every configured game data directory as read-only, even with `--overwrite`.

1. Validate arguments before accessing game data. Acquire one exclusive provider lease per invocation, enumerate archives and loose files under the configured root, load local or cached inputs, and mount available archives.
2. Derive a repeatable version token from the resolved root, parser preset, platform, effective overrides, reader version, mapping identity, sorted source inventory and mount outcomes. Include relative paths, sizes, modification times and precedence of data files including payloads. Ignore the profile name, enumeration order, process IDs and secret values. Treat a detected change as `stale_id` or `stale_cursor` before reading a slot or writing output.
3. Reuse the mount and loaded packages across a batch. Release the lease after each call. Independent execution disposes the provider immediately. On Windows x64, `info` and `search` acquire it from a demand-started, current-user, session-local named pipe server scoped to this installation. Resolve the profile in the caller. Revalidate effective settings, local mappings, effective keys and sorted inventory on every request. Reuse the mount and its index even with authorized keys or incomplete coverage. Evict on change or failed validation. The private in-memory key comparison stays out of public versions and cursors. If archive access recovers without any input change, restart the daemon to retry skipped sources. Keep package state request-local. Persist profiles and refreshed inputs only.

The server serializes foreground work and retains one foreground mount (including any submitted keys) for up to 30 idle seconds. The idle clock runs only between requests. In #10 two tiny generated Paks took 126 ms to open initially and about 0.47 ms to reopen in-process. One foreground slot captures short bursts while bounding retained providers and avoiding a pool of open installations. Inventory scanning and IPC can dominate warm calls. Real installation latency and memory remain unmeasured. Status probes never launch a server. Stop drains current work. Restart replaces only a verified peer. A build mismatch requires restart or independent execution. Setup and discovery stay client-side.

This assumes the installation stays quiescent during a call. The metadata token cannot detect in-place replacement with identical metadata. It is a change detector, not proof of identical content. Record cold and repeated mount time separately from query and decode time.

## Background search (Windows x64)

`search --async` requires the daemon and excludes `--no-daemon`. Submit exactly one search page with the original filters, cursor, fields and limit. The worker reads the selected profile file at execution. Use the returned search `next` with the original search options for another job.

```sh
cue4x search Shield --async --limit 5
cue4x jobs list
cue4x jobs status <id>
cue4x jobs result <id> --wait --timeout 30 --limit 2
cue4x jobs cancel <id>
```

Accepted async submissions, status and cancel return a job with a random id, state and counts. Pass the top-level `id` positionally to status, cancel and result. Jobs reject --profile. A missing job id returns `invalid_argument` (2) with `field:"id"` and a shortest example. List returns all retained jobs newest first. One worker owns a separate mount session (excluded from foreground opens and hits), with up to eight waiting requests (queue_full, exit 5, retry later). Jobs go from queued to running to completed or failed. Cancel removes queued work immediately or requests cooperative cancellation (poll until canceled, provider calls may take time). Terminal states are immutable. Canceled exports may retain receipts. Before retrying a canceled or lost job, check retained receipts with `jobs result`, the manifest and written files, then retry only failed or unexecuted IDs. A completed page may still report partial coverage (6) or conflicts (4). Counts measure published pages (succeeded) and failed attempts (failed), with no estimated total. Status succeeds even for failed work and reports its error code.

Search result returns the synchronous page including coverage and diagnostics. Its extra resultNext cursor pages only within that snapshot via jobs result --cursor. By default a pending result returns job_pending (4) immediately. With --wait the client retries for up to 30 seconds. Set --timeout to 1–3600 whole seconds with --wait. On timeout stdout is empty and stderr reports job_pending (4) with the last observed jobs status under `job`, including `job.id` and `job.state` (queued or running). If the daemon never responds before the deadline, expect daemon_unavailable (5). The job continues; keep polling the same ID and cursor instead of resubmitting. For job_canceled (4), check existing receipts, the manifest and written files before retrying only failed or unexecuted IDs. Restart stale cursors or failed requests after correcting the cause. Reduce the search limit on result_too_large (5). Keep at most 16 terminal jobs (8 MiB for search results, export receipts paged by item) for up to five minutes or until daemon exit. Active jobs prevent idle shutdown and completion resets the 30 second clock. Stop and restart cancel and drain work and discard history. After exit, crash, eviction or expiry, list is empty for missing entries and lookup returns not_found (3). Check `jobs list`, existing receipts, the manifest and written files before retrying only failed or unexecuted IDs.

## Output and recovery

Setup and data commands write one compact UTF-8 JSON value plus a newline to stdout on success. No prompts, progress, color or library logs on stdout. Diagnostics use one JSON object on stderr for each failed invocation. Report missing prerequisites without echoing raw configuration or upstream exceptions. Callers branch on exit status and `code`, never on message text.

| Exit | Meaning | Examples of stable codes |
| ---: | --- | --- |
| 0 | Complete success, including zero search matches | Empty stderr |
| 1 | Unexpected internal failure | `internal` |
| 2 | Invalid request | `invalid_argument`, `invalid_field`, `invalid_cursor` |
| 3 | Exact target absent in the available, complete scope | `not_found` |
| 4 | Selection or write conflict | `stale_id`, `stale_cursor`, `ambiguous_source`, `output_exists` |
| 5 | Data, capability or I/O unavailable | `profile_required`, `mount_failed`, `mapping_required`, `unsupported`, `decode_failed`, `io_error` |
| 6 | Usable results with incomplete coverage or mixed batch outcomes | `partial` |

For example, `search Shield --fields type` exits 2 with empty stdout and this diagnostic on stderr.

```json
{"code":"invalid_field","message":"Unknown search field.","field":"type","hint":"Choose id, path or kind."}
```

- On failure without results, leave stdout empty. Include the offending field and a concrete recovery hint when known. Missing ID or output directory diagnostics keep `code: "invalid_argument"` (2), name the argument or option in `field`, and put the shortest usable syntax in `hint` without guessing a target or path. For example, `inspect` without an ID suggests `cue4x inspect <id>` or `cue4x inspect --ids-file <file>`, and `export` without `--output` suggests `cue4x export <id> --format <format> --output <dir>`. A stale ID requires rediscovery. A stale cursor requires restarting the query.

For preview, export and export receipts from jobs result, use the diagnostic code to decide how to recover. Failed items include a message and hint alongside code and the original item identity. A known stage may appear as `stage` (`mount`, `selection` or `decode`). A mount diagnostic may include `unavailable`, the integer archive count reported by that mount. Check coverage with info. For partial results, read failed items even when the summary covers more than the current page. Only `vgmstream_missing` and `radadec_missing` indicate the corresponding missing decoder. Obtain explicit user approval before installing tools.
- When only part of the mount is available, return useful discovery results with `partial:true`, `coverage` counts (`scanned`, `skipped`) and exit 6, even for an empty page. With no usable mount, fail with exit 5. Never turn incomplete coverage into a definitive absence.

To search a list of mounted SQLite files, run `cue4x inspect --ids-file databases.txt --find "target text"`.
Only the supplied IDs are opened. Each item has its ID and a page status of `matched`,
`no_match`, `incomplete` or `failed`. Check `error.code` for each failure. Hits include table,
zero-based scoped row, matching column names and text around the first hit in up to four
columns. The row ordinal can be checked using the same unfiltered database search scope.
Each result row or database without hits uses one slot in `--limit`. `remaining` counts
unstarted list entries. Follow `next` even at zero remaining to finish the current file.
Each call opens at most 64 MiB of database images. Exit 6 indicates a budget stop,
incomplete coverage or a failed entry. Reuse the exact list and query for continuation.

For a table missing from an opened SQLite database, check the exact spelling with
`inspect ID`. Complete mounts return `not_found` with `field:"--table"`. Partial mounts
keep exit 6 and `partial` with `coverage` and a `cause` carrying that code and field on stderr.
An invisible file cannot establish whether a table exists.

### Preview

With PowerShell and a configured profile, choose cell 2 after reading the PNG at `$sheet.path`:

```powershell
$package = (cue4x search Shield | ConvertFrom-Json).items[0].id
$ids = (cue4x inspect $package | ConvertFrom-Json).items.id
cue4x preview $ids[0]
cue4x preview $ids[0] --size 128
$sheet = cue4x preview $ids[0] $ids[1] | ConvertFrom-Json
cue4x export $sheet.items[1].id --format png --output ./out
```

Read preview paths promptly. PNGs and WAVs share the `cache/previews` directory under the [active data root](../skills/cue4x/references/filesystem.md). Each new preview write triggers cleanup before saving the file. Idle files can remain past 24 hours. Cue4X considers only top-level files named `preview-<32 hex digits>.png` or `preview-<32 hex digits>.wav` and skips reparse points. It reserves space for the incoming preview, then checks existing files newest first by last modification time. It deletes files older than 24 hours and any that exceed the remaining 256 MiB budget. Even recent previews can disappear on the next write. Use `export` to save selected assets outside the cache.

Each object contributes one PNG image. Texture2D uses the first available mip. Texture2DArray shows slice 0 of that mip and TextureCube projects its six faces into a panorama. PaperSprite uses the baked atlas crop at the first available sheet mip. PaperFlipbook shows only the first key frame’s sprite. Use export for animation, additional slices or explicit mip selection. The preview pixel budget includes all decoded slices or faces. Each item reports number, id and original width and height or a failure code. The page reports PNG width, height, bytes and path. Limit each first available mip to 16,777,216 pixels and 8192 per side.

Malformed IDs fail the request. Missing and stale IDs retain their original cells by default. Preserve one-based numbers even on decode failures (empty cells). Mixed results return partial (6). Total failure emits diagnostics only. Read the absolute PNG path promptly. Each call creates a fresh per-user cache entry, eligible for removal after one day or under quota pressure. Pass the chosen item's original id to export.

### Audio preview

With a profile selected, use a standalone file ID from search or a SoundWave object ID from inspect.

```powershell
$track = (cue4x search Impulse --kind file | ConvertFrom-Json).items[0].id
cue4x preview $track --duration-ms 25
$package = (cue4x search Pulse | ConvertFrom-Json).items[0].id
$sound = (cue4x inspect $package | ConvertFrom-Json).items[0].id
cue4x preview $sound
```

The Audio.pak fixture yields 200 and 800 frames respectively. Preview accepts one SoundWave with a single or explicitly selected format or standalone track (see Optional single-track decoding below), up to 64 MiB. Omit `--size`. The default is 5000 milliseconds, maximum 30000. Round down to complete frames at the source rate, rejecting a limit below one frame. Short tracks end without padding. Read the top-level `id`, `sampleRateHz`, `channels`, clip `frames`, actual `durationMs`, `bytes` and absolute `path`. Each request writes a fresh PCM16 WAV under the shared PNG preview quota and expiry policy. The CLI never starts playback. Use export for a durable copy.

### SQLite files

Copy a current file ID from `cue4x search --kind file --limit 100` into `db`. The examples use the synthetic Terms.sqlite fixture in DatabaseTests. Replace its table and column names with those returned by the first command.

```sh
cue4x inspect "$db"
cue4x inspect "$db" --table terms --columns id,label --limit 1
cue4x inspect "$db" --table terms --where language=en --blob-strings
cue4x inspect "$db" --find hello
cue4x inspect "$db" --find hello --table terms --columns label
```

Use a mounted standalone .db, .db3, .sqlite or .sqlite3 file up to 64 MiB with the SQLite 3 header and rollback journal format. The bundled SQLite engine reads a pinned read-only memory image. The Windows x64 release contains e_sqlite3.dll and its managed provider, so it works without a system SQLite installation. Database pages and temporary storage stay in memory. WAL images, encrypted files and sidecars are outside this mode. Cue4X quotes identifiers from metadata, compares values as data and accepts no user SQL. SQL source documents retain their text behavior.

The root lists ordinary tables in ordinal name order. Each item gives table, withoutRowid and columns with name, declared type and primaryKey (one-based key position, zero for other columns). The scope excludes views, virtual and shadow tables, internal tables and generated columns. Schema limits are 256 tables, 4096 ordinary columns in total, 128 per table, and 256 UTF-8 bytes per name or type. A mixed `--ids-file` page includes the database root. Use its inner next with that single ID. SQLite-specific flags require a single ID and exclude regular selectors and projections.

Use exact names. Rows follow the mounted primary tree in rowid order or the primary key order for WITHOUT ROWID. The zero-based row is a scoped scan ordinal before filtering. Preview returns the first 16 ordinary columns by default. Use `--columns` to select 1–16 distinct comma-separated names in order. The equality filter matches exact text or the invariant decimal representation of a number. NULL and BLOB do not match. Repeat `--where COLUMN=VALUE` on the same exact column for alternatives (up to 1024 characters per argument). Each matching row appears once in scan order. An empty value matches empty text. Even for primary keys and unique indexes, one traversal preserves pre-filter row ordinals and cursor positions while avoiding SQLite coercion and collation.

Use `--find` for a literal ordinal case-insensitive substring up to 256 characters across TEXT cells, including values beyond preview limits. Narrow it with a table or columns. A column list across tables includes only tables with a named column and searches their matching columns. Each hit lists matching names in matches. A row can match outside the 16 preview columns. Repeat with the table and matching columns to see those values. Choose either --where or --find.

NULL stays null. Numbers and short strings keep their JSON types. Long strings give text (256 Unicode scalars), bytes (UTF-8 length) and truncated. BLOBs report bytes, up to 64 bytes of hex and truncated. With --table and --blob-strings, heuristicStrings lists up to eight readable UTF-8 runs of at least four bytes in the first 1024 bytes. Offsets are zero-based byte positions within the BLOB. Invalid encodings, controls, format characters, line and paragraph separators, private-use and unassigned scalars split runs. Each preview ends at a complete Unicode scalar. A run has truncated=true when it exceeds 64 scalars or reaches the 1024-byte scan boundary with more BLOB bytes available. An exact BLOB end completes the run. These are candidates for manual review.

database.tables counts tables in scope. database.scanned counts tables or input rows checked on this page. database.truncated marks clipped previews or omitted preview columns. Follow the top-level next with --cursor and the same ID and options. database.stoppedAt gives the first table with unexamined rows. A page stop is normal. A budget stop at 500000 rows or 128 MiB of compared text (checked between rows) can yield empty items, partial=true, exit 6 and next. Continue until next is null to cover the scope. Independent hard limits of 8 MiB per SQLite value or record and about 30 million VM instructions can fail a request with unsupported. Narrow the scope after a failure. Mount coverage remains separate.

### Standalone documents

Use a current file ID from the selected mount. With the generated Pages.pak mounted, run `cue4x search Guide --kind file` and copy the ID into `guide`. Run `cue4x inspect "$guide" --offset 300 --length 2` to read 🚀e. Continue at nextOffset (302) with the same ID. Plain text extensions from the pinned FModel lazy-text dispatch are inert text: TXT, INI, CSV, TSV, YAML, YML, XML, MD, LOG, CFG, JSON5, VERSE, USDA, UPROJECT, UPLUGIN, PY, JS, HTML, CSS, CS, SQL and the other unguarded upstream text extensions. Plain Lua source (.lua or .luac) keeps its existing handling, and project- or preset-guarded upstream text cases (`data`, `non`, `cam`) stay unsupported. The reader decodes strict UTF-8 or BOM-marked UTF-16, rejects NUL bytes, never resolves entities or follows links, and never executes Lua or other text. For ordinary unencrypted standard little-endian Lua 5.3 chunks with 64-bit size_t, integer and double, inspect can show approximate source through the same text slices. On Windows x64 set CUE4X_UNLUAC to the absolute local path of a trusted FModel-compatible unluac.dll (pinned ABI v1.0.0) before starting Cue4X. Restart an existing daemon after configuration. Cue4X checks the header, then runs the decompiler in a separate process with a 30 second deadline and 8 MiB input and output limits. It never runs the script or installs tools. Missing configuration or unsupported headers (including LuaJIT) return unsupported. Conversion failures and non-text input return decode_failed. Preserve exact original bytes with `cue4x export "$guide" --format raw --output ./original`.

Run `cue4x search Options --kind file`, set `options` to its file ID and run `cue4x inspect "$options" --limit 1`. Follow next for more children. Use `cue4x inspect "$options" --at /1` to list the array containing null, 42 and true. Selectors use zero-based ordinals in document order, including repeated names. Omit --at for a root scalar (empty at). Field names preview up to 256 Unicode scalars. Use `cue4x export "$options" --format json --output ./out` to read full keys and values from the receipt path. JSON keeps the original root type. Folder JSON batches select packages. Use explicit IDs or --ids-file for documents.

For `cue4x search Words --kind file`, use the returned ID in `cue4x inspect "$words"` and `cue4x export "$words" --format json --output ./out`. Standard LOCRES gives an array of namespaces with entries containing key, sourceStringHash and translation. LOCMETA gives nativeCulture, nativeLocRes, compiledCultures and isUGC. Pages.pak exercises version 3 LOCRES and version 2 LOCMETA with the pinned readers. Game-specific layouts remain unverified.

With Pages.pak and GAME_UE4_27, run `cue4x search SampleAssetRegistry --kind file`, assign the returned ID to `registry`, then run `cue4x inspect "$registry" --at /1/0/4` for the first asset’s tags and `cue4x export "$registry" --format json --output out`. The document contains version, assets (package name/path, class, tags, chunks and flags), dependencies and packages. Dependency arrays index the dependencies list from zero. The pinned v6 reader combines hard and soft edges. Search the mount separately for a usable ID. Registry names alone establish no availability.

Run `cue4x search SampleBinaryConfig --kind file`, then `cue4x inspect "$binary"` and `cue4x export "$binary" --format json --output out` with the result. Read KnownFiles.Branches[0].InMemoryFile.ConfigFileMap.Display.ConfigSectionMap.Mode[0].SavedValue for Night. The cache has no independent format version. The reader accepts the ten-branch layout under GAME_UE4_27, GAME_UE5_8 and GAME_UE6_0 with an optional four-byte trailer. The two modern profiles use byte-counted UTF-8 hierarchy paths and omit KeyGen. Their BinaryConfig coverage uses synthetic caches.

Following FModel’s CUE4ParseViewModel at 0c760df, filenames containing AssetRegistry with .bin or BinaryConfig with .ini select binary readers (case-insensitive here). Registry input requires the UE GUID and either v6 (GAME_UE4_27) or cooked v24 (GAME_UE5_8 or GAME_UE6_0) with editor data filtered and an ANSI text-first tag store. Expanded name and tag string references are limited to 8 MiB, with at most 100,000 tag references for v24. BINs matching none of AssetRegistry, GlobalShaderCache or GameFeatureVersePaths and unsupported registry versions return unsupported. Malformed layouts return decode_failed. Raw export preserves the source.

For mounted `.bin` names containing `GlobalShaderCache` (case-insensitive, after AssetRegistry), inspect and JSON return `headerOnly: true` and `declaredResourceCount` across presets. The signed count must be 0–100,000 within the 8 MiB limit. Empty caches end after four bytes. Nonempty caches require at least 36 bytes per declared resource beyond the count. This lower bound cannot validate the body or identify its version. Use raw for original bytes.

Following the same FModel dispatch, the extensions `.stinfo`, `.ushaderbytecode` and `.ushadercode` select shader readers with no filename or preset guard (matched case-insensitively here). Run `cue4x search ShaderTypes --kind file`, then `cue4x inspect "$shader"` and `cue4x export "$shader" --format json --output out`. A `.stinfo` document has `data`, an array of groups of 16-digit uppercase 64-bit hashes read by the pinned FShaderTypeHashes reader. Shader archives have `archiveVersion` and `serializedShaders`. Archive version 2 uses the pinned FSerializedShaderArchive layout with `shaderMapHashes`, `shaderHashes`, `shaderMapEntries`, `shaderEntries` (offset, size, uncompressedSize, frequency), `preloadEntries` and `shaderIndices`. Archive version 1 works on UE5 and newer through the pinned FShaderCodeArchive and FIoStoreShaderCodeArchive reader, with `shaderMapHashes`, `shaderHashes`, 24-digit uppercase hex `shaderGroupIoHashes`, `shaderMapEntries`, `shaderEntries` (frequency, shaderGroupIndex, uncompressedOffsetInGroup), `shaderGroupEntries` and `shaderIndices`. UE5.8 and newer use 8-byte hashes (16 hex digits); earlier versions use 20-byte hashes (40 hex digits). MarvelRivals keeps the pinned 28-byte shader hash stride and exposes the first 20 bytes. These readers need no mappings, keys or companion files, and FHashedName values stay raw hashes rather than resolved names. Version 1 before UE5 and versions other than 1 or 2 return unsupported. The JSON document exposes only metadata; shader code bytes are never included in output or decoded. For version 2, shader entry offsets and sizes must fit the bytes after metadata and the sizes must cover them exactly; version 1 metadata must end the file. Use raw to preserve the archive or type-hash bytes.

Following the same extension-only FModel dispatch, `.upipelinecache` (case-insensitive, no filename or preset guard) selects the PSO pipeline-cache reader. `.bin`, `.stinfo`, `.ushaderbytecode` and `.ushadercode` keep their existing dispatch and are never treated as pipeline caches. Run `cue4x search Compute24 --kind file`, then `cue4x inspect "$cache"` and `cue4x export "$cache" --format json --output out`. The JSON document has `header`, `toc` and `psos`. `header` gives `version`, `gameVersion`, `platform`, `guid`, `tableOffset` and optional `lastGCUnixTime`. `toc` gives `sortedOrder`, optional `sharedGuid`, and `entries` with `key`, `fileOffset`, `fileSize`, `fileGuid`, `stats` (`firstFrameUsed`, `lastFrameUsed`, `createCount`, `totalBindCount`, `psoHash`), 40-digit uppercase `shaders`, `usageMask`, `engineFlags` and optional `lastUsedUnixTime`. `psos` lists supported entries in TOC order with `key` and `type`: `compute` has `compute.shader`; `graphics` has `graphics.shaders` (`vertex`, `fragment`, `geometry`, optional `hull` and `domain`, `mesh`, `amplification`), `vertexDescriptor`, `blendState`, `rasterizerState`, `depthStencilState`, render target formats, flags and active count, MSAA samples, primitive and depth formats, load/store actions, subpass and multiview fields. Version-specific fields appear only when serialized (`hull`/`domain` at version 20, `depthClipMode` from version 25, `enableLineAA` before version 27, `depthBounds` from version 28). The reader reuses the pinned FPipelineCacheFile layout for format versions 20–28 when the validated TOC and descriptor sizes match that layout; hash width follows the real file version (20 bytes for this range), not the profile preset. Versions below 20 or above 28 and caches containing any RayTracing entry are currently blocked by the pinned FPipelineCacheFile layout and return unsupported; mixed caches are rejected rather than dropping entries. Malformed headers, magic values, duplicate keys, counts, offsets, overlaps, truncation, trailing bytes and PSO size mismatches return decode_failed before the pinned reader allocates from untrusted counts. Shader code bytes are never included. Use raw to preserve the cache bytes for supported, unsupported or malformed inputs. The three upstream reader differences and their unblock conditions are recorded in [resource capabilities](resource-capabilities.md#pipeline-cache-reader-limits).

Following the same extension-only FModel dispatch, `.udic` (case-insensitive, no filename or preset guard) selects the Oodle dictionary header reader. Run `cue4x search Dictionary.udic --kind file`, then `cue4x inspect "$dictionary"` and `cue4x export "$dictionary" --format json --output out`. The JSON document has `magic`, `dictionaryVersion`, `oodleMajorHeaderVersion`, `hashTableSize`, `dictionaryData` and `compressorData`; both payload records give `offset`, `compressedLength` and `decompressedLength`. The reader reuses the pinned FDictionaryHeader layout after checking the 40-byte header, the dictionary magic `0x1B1BACD4`, `dictionaryVersion` 0 or 1 (newer versions return unsupported), paired zero or nonzero compressed and decompressed lengths, the pinned 2,146,435,072-byte buffer bound, payload ranges inside the file after the header, non-overlapping payloads and at least one non-empty payload. Empty, short, truncated, out-of-range, overlapping, mismatched or wrong-magic input returns decode_failed. Only the header is inspected: dictionary payload bytes are never included in JSON, never decompressed and no Oodle native library is loaded or downloaded. Use raw to preserve the original bytes.

Following FModel’s filename guard, `.bin` filenames containing `GameFeatureVersePaths` (case-insensitive, no preset guard) select the pinned FGameFeatureVersePathLookup reader; `.bin` names containing `AssetRegistry` keep their earlier registry dispatch. Run `cue4x search GameFeatureVersePaths --kind file`, then `cue4x inspect "$lookup"` and `cue4x export "$lookup" --format json --output out`. The JSON document has `version` (1), `versePathToGfpMap` mapping each Verse path to a GFP name, and `gfpInfoMap` mapping each GFP name to tagged property values. The pinned reader accepts `StrProperty`, `NameProperty` and `ArrayProperty` of those types; other property types return unsupported. Tagged property fields follow the profile preset (UE4 layouts for UE4.27, complete type-name tags for UE5.8 and UE6.0). The reader requires magic `0x50564647` and version 1; a bad magic returns decode_failed and other versions return unsupported. Map counts, string lengths, array counts and property counts are bounded before pinned allocations; duplicate Verse paths, case-insensitively equal GFP names, duplicate output property names, negative or oversized counts, malformed tags, truncation and trailing bytes return decode_failed. Metadata only: content is never executed and the original bytes stay available through raw.

The decoded mounted input limit is 8 MiB per file. JSON permits 64 nested levels and inspection supports numeric tokens up to 256 characters. Localization, shader, pipeline-cache and Verse lookup metadata counts are bounded at 100,000 per collection and repeated string table references have an 8 MiB combined storage budget. Unsupported formats and size limits return unsupported. Malformed data returns decode_failed. Use raw for original text or opaque bytes.

### Export and retries

1. Validate the whole request first. Reject malformed IDs, unsafe paths and conflicting destinations before any writes. Report stale IDs individually by default. Require complete sources and valid selections with `--strict`. Derive a safe basename from each object name and confine artifacts to the output directory.
2. Handle decoding, existing files and I/O per item. Stage each file locally and publish it atomically. Existing files require `--overwrite`. Report paths and byte counts only after publication. A successful write confirms bytes on disk, not visual correctness.
3. For a mixed batch, exit 6 and return one row per input. Retry only failed rows after addressing their errors. If every item fails, return the first failure's exit class with per-item diagnostics on stderr. A lost receipt requires checking destinations before retrying.

For Blueprint pseudocode use `cue4x export "$package" --format cpp --output ./code`. A class object ID selects only that declaration. The upstream decompiler reads serialized defaults, fields and available Kismet bytecode without executing scripts. Cooked metadata exports are matched to a class by their serialized Outer, so same-named metadata and shared function names across classes do not mix. Only function metadata owned by the class can supply annotations, and the pinned decompiler emits only `Category`, `ToolTip` and `ModuleRelativePath`; class metadata is decoded but not rendered. Output may be incomplete or non-compilable: a function without serialized bytecode makes the pinned decompiler return from that class early without inventing a body. A declaration alone is valid. No matching class returns `unsupported`, empty output or decoding errors return `decode_failed`, and existing files require `--overwrite`.

Use `cue4x export "$package" --format metadata --output ./meta` with a package ID from search. Open the receipt path (`Shield.metadata.json` for Shield). Legacy UE4/UE5 packages expose header size, numeric package flags and name/import/export counts under `summary`. The pinned loader requires mappings for unversioned properties even when reading metadata (`mapping_required`). Metadata reads the header without decoding properties or following references. In legacy `imports` and `exports`, signed package indices start at −1 for imports and +1 for exports. Zero denotes a null reference. Use the zero-based export `slot` and object `id` for selection. Serial offsets and sizes describe logical package bytes.

IoStore adds `format: "ioStore"`. Import `slot` indexes the import map. Each import’s `reference` and each export’s `class`, `super`, `template` and `outer` carry a `kind` and the full 16-digit hexadecimal `raw` value. `Export` points directly to a zero-based export slot. `ScriptImport` uses the global script table. `PackageImport` retains the imported package and hash table indices when available, with the public export hash in hexadecimal. Imported package names stay null because resolving them would load dependencies. `Null` uses `FFFFFFFFFFFFFFFF`. Unavailable names and inapplicable fields are null. Exports include cooked serial offsets and sizes, a public hash where stored and a global import reference for older layouts. The pinned parser exposes only base maps, so packages with additional optional exports return `unsupported` to avoid incomplete results.

Run `cue4x search Shield`, then `cue4x inspect "$package"` with the returned package ID. Use `cue4x export "$package" "$object" --format json --output ./out` with the package and one inspected object ID. Open the receipt paths (`Shield.json` and `Shield.1.json` for slot 1). Each UTF-8 document has the requested `id` and an `objects` array in export order. Each object carries its exact `id`, zero-based `slot`, `name`, `type`, ordered `properties` and nullable `table`.

Properties use the inspect tree (`at`, `name`, `type`, `value`, `children`) without paging or text slicing. Preserve repeated names by position. Map entries contain key then value. References retain IDs or descriptions without expanding the target. Unsupported native values carry `reason: unsupported`. DataTable adds `rowStructName` and `rows` with names and properties. StringTable adds `tableNamespace`, key/value `entries` and per-key `metadata` when available. Missing decoded tables fail the item. Verification covers tagged UE4.27 fixtures and UE5.8 and UE6.0 Tagged and mapped Unversioned DataTables. Unversioned properties require compatible mappings; missing mappings report `mapping_required`. Independent package metadata such as the summary and import map, native media payloads and localized text histories are outside this format.

For CRI AFS2 or ACB, run `cue4x search Voices.awb --kind file`, set `bank` to the returned file ID, then run `cue4x inspect "$bank"` and `cue4x export "$bank" --format media --output tracks`. Match duplicate wave IDs by directory index. For `Memory.acb`, use the same workflow. An `acb/adx` offset is relative to the ACB for embedded `AwbFile`, or to the mounted sibling AWB identified by `owner` for a single StreamAwbAfs2Header matching its complete AFS2 directory in the same folder with the same stem. Mixed banks and nested stream tables are unsupported. Each `awb/adx` artifact preserves the ADX header and footer and excludes inter-track padding. Only version 1 with 16-bit IDs, 16/32-bit offsets, power-of-two alignment, zero subkey and standard mono/stereo ADX v3/v4 revision zero is supported.

Run `cue4x search Pulse.fsb --kind file` or `cue4x search Pair.bank --kind file`, then `cue4x inspect "$bank"` with the returned file ID. For plaintext FSB5 v1 or RIFF FEV with a top-level SNDH table and matching SND chunks, each `fsb/pcm8`, `fsb/pcm32`, `fsb/gcadpcm`, `fsb/pcm16`, `fsb/imaadpcm`, `fsb/fadpcm`, `fsb/mpeg` or `fsb/vorbis` row gives a global zero-based index, absolute offset, bytes, rate in Hz and channels. Names are ordinal strings. GCADPCM supports 1, 2, 6 or 8 channels in stored order with one terminal DSPCOEFF chunk (46 bytes per channel), zero initial history and full 8-byte frames (14 samples per channel). The default interleave is two bytes. Flag 0x02 selects contiguous channel planes, which require an exact track range without padding for multiple channels. All tracks require standard rates. Fixed eight-byte sample headers support mono or stereo PCM8/16/32, IMA ADPCM (64 samples per channel per 36-byte channel block) or FADPCM (256 per 140-byte channel block) (64 MiB input, 100000 tracks). For single-stream mono or stereo MPEG Layer III with fixed sample headers, inspect counts the entire track range. Media export preserves MPEG frame padding and strips four-byte FSB frame alignment and trailing zero fill under 32 bytes. Vorbis supports up to 100000 audio packets per track and requires one terminal VORBISDATA chunk with a setup CRC known to Fmod5Sharp. Source bytes include packet lengths and the terminator, excluding zero alignment fill. Export checks packet structure and Ogg termination. Compressed payloads can still fail to decode.

Use `cue4x export "$bank" --format media --output ./clips` for FILE.INDEX.pcm (PCM16) or FILE.INDEX.wav (unsigned PCM8 or signed little-endian PCM32 at original depth, full ADPCM blocks decoded to PCM16). Inspect reports source bytes excluding padding. Artifact sizes include the WAV header for decoded tracks. Match artifacts by owner and index. The first is primary and subsequent roles are media. PCM files contain the exact signed little-endian samples without alignment padding or WAV headers. Use inspect for playback parameters and raw for the complete bank. Audio and WAV conversions require a supported single track. Empty banks, other codecs and unsupported layouts return `unsupported`. Truncation, overlap and out-of-range offsets return `decode_failed`. A failed range check prevents publication for that file.

Run `cue4x search Toolbox.bnk --kind file`, then `cue4x inspect "$bank" --limit 1` and follow `next` with `--cursor`. For mounted little-endian BNK (version >125) or AKPK v1 PCK files (64 MiB input, 64 MiB cumulative bank scans, 100000 rows maximum), each row gives the decimal ID as `name`, the source as `type` and `value` with zero-based index, absolute offset, bytes and optional folder. HIRC type 4 rows (unresolvedEvent, zero media bytes) precede DIDX rows. Package order is nested banks (folder and ID in source), streams then external entries with in-package bytes. Repeated IDs and ranges retain separate ordinals.

For one confirmed BNK/PCK row, run `cue4x export "$bank" --format media --media-index "$index" --output ./clips`. Pass one positional file ID and its original zero-based `value.index`, including across cursor pages. Event rows count toward the index but have no extractable bytes. Negative, out-of-range and event selections fail with `invalid_argument`. The same selection works with `--async`. Verify the single artifact’s owner, index, mediaId, offset and bytes. Omit the option to export all media. Repeated media IDs may identify distinct rows.

On event rows read `value.association` even though the legacy type ends in `unresolvedEvent`. Versions 140 and 172 follow direct non-bus Play actions to codec Sound source headers in the same bank. Each link preserves actionId, soundId, mediaId and available record offsets. Match an embedded or prefetch index to the same listing. Streaming candidates use PCK stream indices or visible decimal-ID WEM fileIds in this mount. Conflicting paths have no selectable fileId. No other bank is opened. A prefetch row contains only the beginning of a stream.

### Unreal struct properties

Object inspection, batch inspection and JSON export use the same property `value`. Read the whole value at the property's `at`. For example, Stage's first static mesh component reports `RelativeLocation` as `{"vector":[30,20,0]}` in UE coordinates. USDA converts that translation to `(30,-20,0)`.

| UE value | JSON members |
| --- | --- |
| Vector | `vector` in XY, XYZ or XYZW order |
| Rotator, Quat | `rotator` in pitch, yaw, roll order (degrees) or `quat` in XYZW order |
| Transform | `translation` XYZ, `rotation` quaternion XYZW, `scale3D` XYZ |
| Box | `min` and `max` in XY or XYZ order, boolean `isValid` |
| Guid | `guid` with 32 uppercase hexadecimal digits |

Numeric components retain the parser's units and precision. Non-finite components use `"NaN"`, `"Infinity"` or `"-Infinity"`. These objects are leaves. Property scans with `--value` require scalars and count object comparisons as failures. Text scans skip supported structs. Tagged fallback structs expose their parsed fields as ordinal children. Other unknown structs count as unsupported and report `reason=unsupported` with the tagged `structType` or parser type when available.

### Inspect several roots

Run `cue4x inspect --ids-file ids.txt --limit 10` with 1–10000 exact IDs, one per line in UTF-8 (4 MiB maximum). Select either a positional ID or the file. Use single-ID inspect for SQLite options, --entry, --at, --fields, --offset and --length. Keep the same list and --cross-bank setting when passing the outer next token to --cursor. Changes to the mount invalidate that cursor.

Each items row carries the input id and either result or error.code. A bad ID leaves later rows available. Check partial and coverage once per page. Keep stdout and next even on failure. A complete page with all successes exits 0. Mixed outcomes or an incomplete mount set partial=true and return exit 6 with a partial diagnostic on stderr. When all rows fail on a complete mount, partial=true and the first row sets the stderr code and exit class (invalid_argument 2, not_found 3, stale_id or ambiguous_source 4, other failures 5). Root previews include up to 20 children and 64 KiB of serialized rows. For result_too_large retry the positional ID with a smaller projection. Pass result.next to single-ID inspect with the same bank flag for a BNK/PCK, or use result.selected.nextOffset with --offset for a string. Retain result.audioFormats when present.

The page shares one mount, index and mounted WEM lookup. With explicit --cross-bank, BNK/PCK inputs share one scan including the source banks (256 files, 64 MiB and 100000 records). Check complete on each event. Package streams keep their own local indices.

### Cross-bank evidence

Use `cue4x inspect "$bank" --cross-bank` on BNK/PCK to scan other mounted banks on demand. Keep the flag on every cursor page. In v172 the event count follows seven limit and cooldown bytes. CAkActionPlay reads BankId after the curve in both versions, followed by BankType in v172. Sound records in v172 include CacheId after SourceId. For direct non-bus Play, require its nonzero BankId to equal BKHD, then match ReferencedId to a Sound and SourceId to media. Even one `candidate` is evidence only. Check `targetFileId` and `bankOffset` for the target bank, then use its original `index` with media export or use the stream’s `fileId`. Preserve ambiguous paths and language variants. Conflicts, unreadable banks or scan limits (256 additional files, 64 MiB total additional input, 100000 combined records, banks and entries) give `complete=false`. A skipped bank can hide more candidates.

Check status (candidate, matched, partial, ambiguous, unresolved, noActions, unsupportedVersion, malformedEvent or limit) and each link’s reason before using a candidate. For one event missing its sole action, singleEventSingleSound identifies the unique validated Sound source with no competing media. Read soundId and mediaId even when missingMedia reports an absent stream. A single event with one missing action or Sound, no Sound records and one DIDX row can yield a separate candidate with basis singleEventSingleMedia. Keep the original failure link. Repeated actions retain separate paths. Missing references, default cross-bank targets, cycles and unsupported nodes stop that branch. Above 100000 indexed HIRC records per input or 256 links per event, complete is false and status is limit. Event titles require an explicit event ID reference.

Use `cue4x export "$bank" --format media --output ./clips` to save every indexed range as FILE.INDEX.ID.wem. Artifacts give owner file ID, index, mediaId (decimal string), source, offset, optional folder, path and bytes. The first clip is primary. Remaining clips have role media. The 64 MiB output limit applies per input, including repeats. An invalid range fails the item before publication. Empty or event-only banks return unsupported. Media export copies only indexed ranges. Use inspect for event references and stream candidates. Stream completeness and codec decoding remain unverified. Use raw for the entire file, embedded for package objects, audio or wav for supported single tracks.

Run `cue4x search Toolbox`, then `cue4x inspect "$package"`. Use `cue4x export "$object" --format embedded --output ./exact` for one returned slot or `cue4x export "$package" --format embedded --output ./out` for all slots. Folder, ID file and job workflows also accept embedded. The pinned extractor returns original Houdini HDA, Scaleform SWF, readable Wwise bank/media bytes and typed script text from `LuaScript` and `VerseDigest` objects. Non-prefetch Ak media chunks are concatenated in order. External references without embedded data are skipped. Nothing is executed or transcoded.

Embedded `LuaScript` objects encode the `Code` text field as strict UTF-8 to `NAME.lua` without adding a BOM. Embedded `VerseDigest` objects copy `ReadableCode` bytes verbatim to `NAME.verse` when they are valid UTF-8 text; raw bytes, including any BOM, are preserved. Text is limited to 64 MiB. Invalid encoding, NUL bytes and other non-text input fail with `decode_failed`, compiled Lua bytecode prefixes in `Code` return `unsupported`, and empty or missing code contributes no file. Only these typed upstream fields are read: generic objects with similarly named properties are not treated as scripts, and no script is run, decrypted, deprotected or decompiled.

Empty or unrelated slots contribute no files. An empty selection returns `unsupported` and a missing required media chunk fails decoding. Each artifact includes its exact object ID in `owner` and a zero-based `index` within that owner. The first file in slot and reader order is primary and appears first on success. Duplicate names within a selection take case-insensitive suffixes starting at `_2`. Unsafe names and cross-selection collisions fail flat request validation even with overwrite. Files publish atomically with primary last. Check failure receipts for surviving files and retry the whole selection in a fresh directory.

Use package or standalone file IDs from search for `raw`. For example, run `cue4x search Set` and `cue4x search LICENSE --kind file`, then pass the returned IDs to `cue4x export "$package" "$file" --format raw --output ./out`. Raw copies mounted bytes, keeping full basenames. The provider resolves available exports, bulk and optional data and IoStore optional segments. An absent companion is omitted. A read failure fails the item.

All destinations share one case-insensitive namespace. Check every member for conflicts before staging a group. Publish companions before the primary, atomically per file. A successful multi-file receipt lists the primary first, then exports and path-sorted bulk/optional data, then the optional segment in the same order. Item path and bytes match the primary. On failure, `artifacts` lists any files already published in publication order. Earlier replacements persist. After interruption or partial publication, inspect the directory and retry the entire failed ID in a fresh directory or explicitly overwrite the group.

For a standalone track, run `cue4x search Impulse --kind file` and copy the file ID into `track`. For a SoundWave, search for its package and use the exact object ID from `inspect`.

```sh
cue4x export "$track" --format audio --output ./out
cue4x export "$track" --format wav --output ./out
```

For a non-streamed SoundWave with multiple platform formats, run `cue4x inspect "$wave"` on the object ID. Copy one exact, case-sensitive key from the top-level `audioFormats` array (ordinal order, including suffixes). For example, with the PairWave.pak Duet object:

```sh
cue4x preview "$wave" --audio-format PCM_Main --duration-ms 25
cue4x export "$wave" --audio-format OGG_Alt --format audio --output out
cue4x export "$wave" --audio-format PCM_Main --format wav --output out
```

Omitting the key on a multi-format wave gives `ambiguous_source` (4). An absent key gives `not_found` (3). Use one object ID per selection. Use separate output directories to keep alternate encodings with the same filename. Omit the option for single-format waves, streams and standalone files.

`audio` writes the original track bytes to `.audio` using the object name or file stem. Identify the payload by its header. A SoundWave contributes only its audio payload. `wav` validates PCM16 RIFF/WAVE or decodes Ogg Vorbis into a PCM16 WAV. Both formats accept mono or stereo, 1–384000 Hz, from single-format SoundWave objects, explicitly selected SoundWave formats or standalone .wav, .ogg and the additional tracks below. Verified fixtures use 8 kHz mono PCM16 in UE4.27 SoundWave and standalone WAV, plus standalone Ogg Vorbis. Streamed PCM16 SoundWave exports and previews use the ordered audio bytes of every chunk, excluding padding. Unsupported codecs return `unsupported`. Damaged input can return `decode_failed`. Receipts contain paths and sizes. Keep binaries on disk.

#### Isolating animation and material failures

Record the exact object ID, package inspect row (`type` and `slot`), format and options. On exit 6 read each failed stdout item's `code`, `message` and `hint`. When all items fail read stderr diagnostics in order. Include `stage` when present. If the evidence fits several stages, report the stage as unknown.

| Observation | Next check |
| --- | --- |
| PSA, UEANIM or USDA returns `codec_unavailable` | One source sequence reached track validation with neither raw tracks nor a loaded compressed structure. For a montage or composite isolate referenced sequences. Inspect available compression properties and dependencies. A codec name alone cannot establish that tracks loaded. All three writers share this check. |
| Animation returns `missing_skeleton` or `decode_failed` | Verify the skeleton resolves and each segment uses the same rig. For decode failures check segment references, timing and track maps where available. Conversion can also fail with this code. |
| Material export returns `unsupported` | Check the type matrix below. For instances check global parameter association, parent types and the limit of 128 distinct Texture2D targets. Even parameter JSON resolves texture IDs. USDA can additionally traverse base material textures. |
| Material returns `not_found` or `decode_failed` | Verify the selected slot, then follow parent and texture references. Missing targets can yield `not_found`. Cycles, chains exceeding 32 objects and malformed parameter values can yield `decode_failed`. Compare parameter JSON with material-png on the same instance to isolate PNG processing and file publication. |
| Mesh fails with `--materials` | Use static or skeletal USDA. Compare the same LOD without bindings in a fresh directory, then test referenced materials as standalone USDA. Successful layers still leave slot resolution and binding to check. |

Investigate property mappings on `mapping_required`. A successful property read alone cannot verify native track or texture decoding. For `output_exists` choose a fresh destination. For `io_error` check the destination and access before attributing the failure to a writer.

For a Material or MaterialInstanceConstant object, `usda` writes a standalone UsdPreviewSurface material and sibling PNGs with the same texture receipts as `material-png`. A base Material supplies a neutral surface and available texture references. Instances inherit global overrides. Exact parameter names Roughness, Metallic and Opacity drive clamped scalar inputs, BaseColor supplies linear RGB or an sRGB texture sampled at st. Other values and assets (including unclassified masks and packed maps) remain under `inputs:ue` with their names. The preview does not evaluate Unreal graphs, infer alpha or reproduce blend modes.

Use an exact MaterialInstanceConstant object ID for `material` (parameter JSON) or `material-png` (also first available mip PNGs). The primary records the selected ID, child-first chain and effective global parameters. Each entry gives kind, name, source object ID and value (scalar, linear RGBA, Texture2D object ID or Boolean `staticSwitch`). Texture file is a sibling filename or null. Match it to the texture receipt by basename. The primary comes first in artifacts. Shared texture IDs share a PNG within a flat request. Batch directories are self-contained.

Scope covers serialized instance overrides through up to 32 chain objects and 128 distinct effective textures. A base Material terminates inheritance. A static switch contributes only when its override flag is set, including explicit false values. Graph defaults, layer parameters and shader evaluation are outside this scope; the `usda` preview maps resolved values to a neutral UsdPreviewSurface without evaluating Unreal graphs, inferring alpha or reproducing blend modes. Local slots, direct legacy imports and direct IoStore imports with a unique mounted package ID and top-level public export hash resolve. Missing references fail even in parameter-only mode. Cycles fail with decode_failed, duplicate matches with ambiguous_source. Use json for ordinary properties and refs for dependency inspection.

For a standalone Skeleton and its AnimSequence, select each exact object ID from inspect. Pair ActorX `pskx` with `psa`, or UEFormat `uemodel` with `ueanim`. Each request writes one file per object. Use `--format usda` on the sequence without `--lod` to embed its referenced Skeleton and SkelAnimation in one file. The UE4.27 raw and UE4.24 compressed samples verify two bones and three frames of translation keys. Sequences require one track per bone, either raw or decoded through FUECompressedAnimData. Curve preservation is format-dependent. A missing or unresolved skeleton returns `missing_skeleton`. Absent raw tracks and unavailable compressed data return `codec_unavailable`. Invalid timing or track maps return `decode_failed`. ACL sequences, streaming animation and DNA remain outside this coverage.

Select an additive PoseAsset object ID from inspect and use `--format uepose`. The file stores named poses, local transforms keyed by bone name and sparse curve weights (absolute values below 0.001 are omitted). The writer uses the stored influence indices directly. Skeleton, reference pose and base pose index are external to the file. Non-additive assets return `unsupported`. Missing pose data or an empty set of bone keys returns `decode_failed`.

Select an AnimMontage or AnimComposite object ID from inspect. PSA and UEANIM write the full source clips in slot order and then segment array order, including repeated references. For two segments the files are NAME.psa and NAME_SEQ1.psa (or .ueanim). For multiple files, join the receipt ID and each artifact's zero-based `index` to that order. The first role is `primary` and subsequent roles are `sequence`. Each entry reports its own path and bytes. USDA writes a single timeline for contiguous full clips starting at zero with equal frame rates, unit playback and one pass. Other timing or overlapping slots return `unsupported` for USDA. Every segment must resolve to an AnimSequence on the same Skeleton. Unresolved sequences return `decode_failed` before publication. Section jumps, blending and notify playback are outside this coverage.

### Actor placements

Use `cue4x placements "$world"` for a World object ID, or `cue4x placements --ids-file worlds.txt --limit 100` for a list of World IDs. Each call examines at most one page of inputs and yields at most one page of actors, in input then level order. Follow `next` even on empty or partial pages. A changed selection invalidates the cursor. Inspect `code` on each row. A failed list input retains its ID and returns partial coverage. A single missing World on a complete mount exits 3.

Each row identifies the requested World (`id`), owning World (`sourceWorld`), actor and unattached root component. Null slots, WorldSettings and LevelScriptActor are skipped. This reads serialized root placement only. It does not traverse attachments, create geometry, load mesh dependencies or simulate construction scripts. A successful placement makes no claim about whether the mesh can be exported.

For one direct instance use `cue4x placements "$world" --streaming-level "$link"` with the same selection rules as USDA below. Preserve the instance ID when joining actors from repeated sublevels. Apply `transform` first, then `levelTransform` (identity for the persistent level). In each step multiply by scale componentwise, rotate by quaternion [x,y,z,w], then add translation. Values use Unreal axes and centimeters. Convert both axes and units for the target format. See `cue4x schema placements` for fields and defaults.

### Static scenes

Select the exact World or BlueprintGeneratedClass export slot with inspect. Run `cue4x export "$world" --format usda --output ./scene` or `cue4x export "$class" --format usda --output ./scene`. Omit `--lod`. Open the primary and keep its sibling files together. The default receipt lists primary then mesh companions in first-use order. Each scene owns its mesh companions. Within it, instances reference the same resolved mesh slot by relative path. Actor suffixes are zero-based export slots, including the class default object for a Blueprint. Transforms use centimeters, Z up and mirrored Y. Use ASCII letters, digits, dots, underscores and hyphens in scene names.

Plain Actor scene roots can also carry directly attached ISM and HISM instance components. Static mesh foliage uses the same component data once per component. Actor and Component Xforms preserve local transforms. Instance suffixes are zero-based data indices. Missing instance data fails the scene.

World export defaults to the persistent level. To export a single direct traditional sublevel in parent coordinates, run `cue4x inspect "$package"` on the parent map. Select the World ID and the exact LevelStreamingAlwaysLoaded object ID from that package. Inspect each candidate object for WorldAsset and LevelTransform when multiple instances reference the same map. Run `cue4x export "$world" --format usda --streaming-level "$link" --output ./sublevel`. Use one explicit World per invocation and a separate directory for each instance. The receipt identifies the parent in `id` and the selected instance in `streamingLevel`. The root Xform applies LevelTransform once above local actors in Z-up centimeters. Only the selected instance contributes geometry. Nested streaming, LevelInstance and partition cells are unsupported. A nonmember slot returns `not_found`.

The following rules apply to the selected level. Null actor slots, WorldSettings and LevelScriptActor are skipped. Remaining actors must be StaticMeshActor with one unattached StaticMeshComponent or SplineMeshComponent root or Landscape proxies with a local unattached root and local heightmaps. Each proxy contributes one mesh with component offsets baked into its points and the root transform applied once in the scene. BlueprintGeneratedClass uses the serialized class default object's static mesh root only. Construction scripts, template graphs, attachments, splines, skinned actors and landscape layer images are unsupported in scene export. Scene export uses the highest conventional geometry. Add `--materials` to bind the selected static mesh sections to sibling preview layers and PNGs, including instances and selected sublevels. Receipts also list shared material and texture files. Each used slot takes its component override when present and non-null, otherwise the mesh default. Different override sets can produce separate mesh files for the same geometry. Unused slots are ignored. Missing effective references return `not_found`. Landscape geometry has no preview bindings. Missing or ambiguous mesh dependencies fail the scene before publication. Empty scenes are unsupported.

The pinned scene DTO can follow parent classes and construction nodes. Supporting those paths requires a cooked template graph with inherited overrides and independent hierarchy checks. Landscape holes need visibility data and splines need deformed geometry. The triangle fixtures exercise none of those paths. Supply representative cooked fixtures and verify composed geometry and resolved bindings before extending the scope.

### Groom curves

Use the inspected GroomAsset object ID with `cue4x export "$groom" --format abc --output ./out`. The Windows x64 package includes the native Alembic writer. One Ogawa archive contains the cooked strands and guides available across groups. Omit `--lod`. Bindings, transcoded positions and missing native support return `unsupported`. Empty or malformed curve buffers return `decode_failed`.

### Mesh selection

Select an exact SplineMeshComponent object ID for bent component-local geometry in GLB, PSKX, USDA or UEMODEL. Conventional LOD selection and USDA material overrides apply. Omit sockets, morphs and Nanite options. Each vertex uses the spline slice rotation and positive scale for its tangent frame. A missing base mesh fails the export. StaticMeshActor roots and Blueprint default roots apply component placement once in USDA and keep separate geometry for different spline components.

Use an exact StaticMesh or SkeletalMesh object ID from inspect. `cue4x export "$mesh" --format glb --output ./out` writes the highest available conventional LOD as `NAME.glb`. The same default applies to these mesh writers.

| Format | StaticMesh | SkeletalMesh | Dependencies |
| --- | --- | --- | --- |
| `glb` | Binary glTF 2.0 | Embedded skin and bones | Placeholder materials, no external buffers or textures |
| `pskx` | ActorX static geometry | Unsupported | Material slot names only |
| `psk` | Unsupported | ActorX bones and weights, up to 65,536 vertices per selected LOD | Material slot names only |
| `uemodel` | UEFormat | Embedded skeleton and weights | May retain Unreal object paths as metadata, no dependency files |
| `usda` | ASCII USD | Embedded skeleton and skin binding | Local material prims by default, external preview layers with --materials |

Use `--lod 1` for source LOD 1 or `--lod all` for all available conventional levels in source order. Explicit requests write `NAME.LOD<index>.<format>` even for a single level. Source indices start at zero and can have gaps. An unavailable index returns `not_found` (3), malformed selectors and selectors on non-mesh inputs return `invalid_argument` (2). For multiple files, inspect `artifacts` in order, primary first then `lod` members. The item path and bytes describe the primary. Each UEMODEL embeds just the corresponding level. The group uses raw export's conflict checks, primary-last publication and per-ID retry rules.

For StaticMesh GLB, PSKX, USDA and UEMODEL, `--nanite none` selects conventional levels (the default). Use `--nanite only` alone for decoded geometry in `NAME.Nanite.<format>`. Use `--nanite first` or `--nanite last` to place that file before or after the conventional selection. Only conventional levels follow `--lod`. The first file is primary and later members have role `nanite` or `lod`. Missing Nanite resources return `unsupported`, unreadable pages fail the export. A conventional fallback cannot satisfy a Nanite request.

Use `--morph-targets` on SkeletalMesh exports to include position and normal deltas in GLB, USDA, PSK or UEMODEL. Each selected LOD must have at least one nonempty target with nonzero deltas or the request fails with `unsupported`. Targets absent on that level are omitted. Morphs default to off. GLB uses metres and X/Z/Y, USDA mirrors Y in centimetres, and ActorX morph chunks and UEModel retain Unreal deltas.

The UE4.27 fixtures exercise both LODs of a static triangle and a two-bone skinned triangle. The pinned ActorX writer changes extension above 65,536 skinned vertices. These levels remain unsupported pending a large fixture and independent wide-index validation. Use `--materials` with static or skeletal USDA to bind each selected section by source material index. Keep the sibling `material` USDA layers and `texture` PNGs with the mesh. Slots have distinct prims even when sharing a layer. Preview parameters follow standalone USDA material rules. Missing references fail the item. Other formats return `unsupported` because the pinned GLB, ActorX and UEFormat mesh writers ignore material paths. Within a multi-ID request, models in one directory share files by resolved object ID. Each successful receipt lists its dependencies.

Use the exact PaperSprite object ID to crop its baked atlas region to a static PNG or WebP. Mount the source Texture2D with the sprite. A PaperFlipbook object produces one animated file per ID (APNG with `.png`, animated WebP or GIF). Each key frame holds for FrameRun / FramesPerSecond seconds, including repeated sprites. GIF rounds to centiseconds and has palette colors and binary transparency. WebP rounds to milliseconds. Use APNG for fractional timing and alpha. These exports take no mip selection. Missing sources, blank keys, fewer than two keys, invalid crops and unrepresentable delay ranges fail with `decode_failed`. The animation canvas budget is 67,108,864 pixels across all keys.

SVG previews use a transparent 512×512 canvas fitted from the top left. Svg.Skia renders static groups, paths and basic shapes with presentation attributes. The input limit is 128 KiB with up to 1024 elements, 32 levels and 16384 characters per attribute. CSS, references, scripts, text, images and DTDs are excluded. For a packaged SvgAsset, embedded export copies SvgData verbatim using the SourceFile basename. Missing data or filename fails decoding.

Use `--format hdr` with floating-point Texture2D or Texture2DArray objects for Radiance RGBE (linear nonnegative RGB, no alpha). PF_FloatRGBA, R16F and R32_FLOAT require widths 8–32767 for scanline RLE. BC6H decodes to eight bits and is unsupported for HDR output, as are virtual textures and cube projections. Use `--mip INDEX` or `all` within these limits.

For standalone PNG, JPG, JPEG, BMP and SVG, use file IDs from `search --kind file` directly in preview or alongside texture object IDs. Export with `png`, `jpeg`, `webp` or `tga` without mip selection. Use `raw` to preserve source bytes. Static bitmap inputs are limited to 64 MiB, 8192 pixels per side and 16,777,216 pixels total. Decoding uses stored pixel order without EXIF rotation.

For Texture2D, export the first available mip. PNG keeps its existing lossless compression (level 3). TGA writes lossless 32-bit RLE. Both preserve alpha. JPEG writes a lossy .jpg and discards alpha. WebP preserves alpha and uses lossless compression at 100 or lossy RGB below 100. Fully transparent WebP pixels may lose hidden RGB. Only JPEG and WebP accept integer `--quality` from 1 to 100 inclusive (default 100).

Use `--mip 1` for the second stored level or `--mip all` for available levels in ascending zero-based order. Missing requested indices return `not_found`. Omit the option for the first available level and the original Texture2D filename. Explicit selections append `.mipN` before the extension. Arrays add `.sliceS` for every layer in order. Cubes add `.panorama` for an equirectangular projection. Read `artifacts` in mip then slice order, primary first, with `mip` and array-only `slice`. Retry failed IDs in a fresh directory or with `--overwrite` after checking existing files.

Windows fixtures cover cooked PF_B8G8R8A8. Each decoded level is limited to 67,108,864 pixels across at most 2048 array slices or a cube face up to 2048 square. Virtual Texture2D and UDIM preview and PNG/JPEG/WebP/TGA export use the first available mip by default. Modern single-layer raw GPU layouts require complete tiles matching the logical dimensions. `--mip all` skips unavailable levels in ascending order and retains stored indices. Legacy layouts, multiple layers, incomplete grids, partial tile tails and levels requiring decoder substitution are unsupported. Explicit unavailable levels return `unsupported`, out-of-range indices return `not_found`. Paper2D and HDR output are described above.

The caller resolves the directory before contacting the daemon. Keep it outside the game root and use ordinary directories without links or Windows short names. The object name becomes the filename stem. Unsafe names and case-insensitive collisions invalidate the request. Export same-named slots in separate directories.

The single-file receipt uses an absolute path and a byte count. Multi-file results include an ordered `artifacts` array of `{role,path,bytes}` entries per successful item, with the primary file first. Keep item-level `path` and `bytes` equal to the primary entry. Check the command schema before requesting a format.

In this mixed batch the first line goes to stdout and the second to stderr.

```jsonl
{"partial":true,"items":[{"id":"obj:7c91:Demo/Content/UI/T_Shield.uasset#0","written":true,"path":"C:/out/T_Shield.png","bytes":18342},{"id":"obj:7c91:Demo/Content/UI/Thumbnail.uasset#0","written":false,"code":"output_exists"}]}
{"code":"partial","message":"One destination already exists.","hint":"Retry only the failed object in a new output directory."}
```

### Bounded reads

Paged results use `items` and `next`. Default to 20 rows, accept `--limit 1..100`, and use ordinal path order for package lists. Return `next:null` only at the end of available results. Repeat the same query with `--cursor TOKEN` to continue. Bind the opaque cursor to the version of the queried mount or catalog, command, filters, target, selector, projection and position. Reject malformed or mismatched cursors. Pagination alone never signals partial failure.

Use `--fields` to project row fields on search (`id`, `path`, `kind`), inspect (package rows: `id`, `slot`, `name`, `type`; object or file rows: `at`, `name`, `type`, `count`, `value`, `truncated`) and refs (`id`, `path`). Always retain IDs or selectors. Commands without field selection do not offer `--fields` and report an empty schema `fields` array. Invalid fields fail before expensive work. Truncate long text previews at 256 Unicode scalar values with `truncated:true`. For a selected string, `--offset` and `--length` read a slice in the same units (default 256, maximum 4096) and return `nextOffset` or null. Keep identifiers intact and binary data out of stdout.

## Discovery and implementation

- `cue4x --help` gives a short task example and points to `cue4x help <command>`. Full help covers arguments, defaults, cost, examples and failure recovery. Help and `--version` are plain text.
- `cue4x schema [command]` returns JSON without a profile or mount. Index and detail expose `execution.exitCodes` and the stderr diagnostic shape. Async commands describe the top-level response under `submission.required`. For jobs result select `result.modes` by submitted command. The index lists implemented commands and contract major version. Per-command details include arguments, selectable fields, result shapes, supported conversions and error codes. `fields` is a string array of accepted `--fields` names from the shared command definition, empty when the command has no field projection. Generate help and schema from shared command definitions. Additive fields are compatible. Changing existing meanings, types or exit codes requires a new contract major version.
- Use `cue4x schema export --type Texture2D` for one exact object type and its common format candidates. Use `cue4x schema search --mode properties` for one exact result mode. Both work without a profile. Omit the filter for full options, execution details and available names.
- For inspect, refs, preview and synchronous export, combine `result.required` with the matching `result.modes` requirements on stdout. Apply `itemRequired` to each row or the selected leaf. Projection can omit optional fields. A null `next` or `nextOffset` ends paging. For an inspected export type, look up `schema export` → `result.modes.object.formats` and include `common` candidates. The table uses default object matching. Explicit component selection, asset data and option constraints still apply.
- Mixed image or export results retain successful items on exit 6. Read each failed cell or receipt and the stderr diagnostic. When every conversion fails, read one JSON line per failed item on stderr and use the first code for the exit class. Strict preflight failures can produce a single diagnostic before conversion. An incomplete mount can yield exit 6 with empty stdout for an absent inspect or refs target.
- The agent skill teaches selection, follow-up and retry decisions. It should link to live help for syntax. Advertise only working capabilities.
- `Cue4X.Core` owns mounts, selection, traversal and conversion. Its interface returns bounded domain results and explicit outcomes. `Cue4X.Cli` owns command definitions, profile input, JSON formatting and process exits. Keep parser types and raw exception text out of the public contract.

## Acceptance scenarios

Test through the executable with independent stdout, stderr and exit assertions. Use a small redistributable fixture with two same-named objects, sidecar data and a second package.

1. Discover the search syntax and schema with no game installed. Check that help examples parse and that invalid fields fail without a mount.
2. Page through a patched index at limit one. Verify every effective path appears once, no payload appears, no package was decoded and a changed query rejects the cursor.
3. Pass a returned ID to a fresh process. Select the second same-named object and inspect a repeated property. Change the source version and verify the old ID cannot write a file.
4. Distinguish an empty search, an absent ID, an unsupported reference index and an incomplete scan by exit status and response shape.
5. Export two textures in one mount with one occupied destination. Check unchanged existing bytes, decode the new PNG independently, and retry just the failed item.

### Search filters

Use `cue4x search --paths-file paths.txt` to check a list of virtual paths. Supply 1–10,000 UTF-8 lines (up to 4 MiB). Include the extension and preserve case and forward slashes. Omit search text, filters, fields, grouping and scans. Each page keeps the input order and duplicates. Repeat with the same list and `--cursor` until `next` is null. Changing a line invalidates the cursor.

Each row includes `input` and `status`. Only `found` provides a usable ID, canonical path and kind. A unique alternative spelling returns `candidate`, its path and reason `case`. Check that spelling explicitly. A miss returns `not_found` within complete profile coverage or `unknown` on partial mounts. An invalid path returns `invalid_argument` on that row. A tied source returns `ambiguous_source` with the path and source names. Inspect all rows even on exit 4 for conflicts or 6 for incomplete mounting. A completed check can include misses or malformed paths.

### Search distributions and object scans

Use `--group directory` (immediate containing path, empty for root) or `--group size` (keys `<1KiB`, `1KiB..<1MiB`, `>=1MiB`) with package or file paths. Both read the index. Count each effective entry once and sum its indexed logical file size in bytes, excluding separate payloads, archive compression and decoded memory. Groups have fixed fields `group,count,bytes` and reject --fields. Stop at the first new key beyond 10,000 groups and report partial coverage.

Use `cue4x search Farewell --scan text` to find content without knowing a property name. The required literal is an ordinal case-insensitive substring of a decoded value. Path text, property labels, references and JSON member names do not participate. The default scope is the mount. Restrict candidates with --under, --children, --ext or exact --type. Use literal mode without --group, --property or --value. The same package and export bounds below apply.

Each matching value emits one hit in decode order, including repeated slots and selectors. Read `source` and up to 96 Unicode scalars of `context` plus ellipses. For `property`, pass id and at to inspect. For StringTable and DataTable hits use `cue4x inspect "$id" --entry "$index"` with the zero-based index in JSON table.entries or table.rows. Keep --entry when paging or selecting. StringTable gives key (/0) and value (/1), each sliceable with --at. DataTable gives a rowName preview (256 scalars) and paged properties. Copy a field hit’s row-relative at into --at. Omit --entry for ordinary object selectors. Decoded strings, names and display text include nested arrays, sets, maps and fallback structures. Arbitrary native payloads are outside this scope.

Text defaults to --kind all in ordinal resource path order. Directories are skipped. Use --kind package or --kind file to isolate one source. --under, --children and --ext apply to both. --type selects packages only and conflicts with --kind file. For example, use `cue4x search 开始 --scan text --kind file --ext locres`. File hits retain the exact file id and path so separate language folders remain distinct. Use inspect with id and --offset for plain text (including Lua source, Unicode scalar offsets), or --at for JSON string values, LOCRES namespace, key and translation, and LOCMETA nativeCulture, nativeLocRes and compiledCultures. No culture is inferred from the path.

Use `cue4x schema search` for per-mode fields and inspect selectors. Synchronous scans emit `resultNext: null`. For jobs result exhaust resultNext on the job before following next on search.

Scan at most 100 candidate files up to 8 MiB each and 32 MiB combined. files counts attempts and fileBytes counts admitted sizes. Oversized files, unreadable text and compiled Lua count as failures. Unrelated binary formats are skipped. The files and fileBytes limits stop the combined traversal. Async packagesRead includes file attempts.

Result pages recompute `scan.text` over the current bounded window. Use `--limit 100` for dense matches to reduce replays. Changing filters such as `--ext` or `--type` requires a fresh search. See [scan measurements](scan-cost.md). visited counts document and property nodes and table entries or rows, matches counts matching values before paging, unsupported counts unsupported values or tables and mappingRequired counts missing-mapping failures included in failed. limit identifies the first excluded work (packages, exports, 100000 nodes or depth 32). Incomplete coverage yields partial (6) with usable items even on an empty page. At a budget stop, `scan.resume` identifies the zero-based input and export slot and the number of nodes already visited there. Drain result pages first. Follow `next` with the original search and `--cursor` even on an empty page. Continuation skips completed inputs and walks the current tree prefix without emitting it again. A depth limit requires narrower inspection. Check `scan.hint` for excluded SQLite files or an empty scope. Tagged tables can work without external mappings. Unversioned fields require their mappings.

Object scans require a path expression or --under and package kind. Narrow first. Every page reopens at most the first 100 matching packages in ordinal path order and reads up to 10,000 export slots in slot order. Use `--scan exports` for metadata, optionally with `--group type` to count export slots per class (group,count). Use `--scan properties --property Score` to decode direct tags on each candidate object, up to 4096 tags per object. Neither traverses nested properties or follows references. Both accept --type for exact class equality. Class and tag names are case sensitive. --value accepts one JSON scalar compared to the inspect value, including explicit null. Omit it for presence. Missing tags never match. Unsupported comparisons and decode failures count as incomplete. Repeated names retain separate ordinal selectors. Pass id and optional at to inspect. Object rows retain id,type and applicable at alongside projected path and kind.

Groups sort by ordinal key. Use next with identical filters, scope, grouping and fields. Each page repeats the scan. A limit bounds emitted rows only. The scan object counts packages attempted, exports visited and failed operations, with incomplete for failures or truncation and truncated for a reached bound that excluded candidates. Incomplete scans return partial, exit 6 and a diagnostic even with no hits. Narrow the scope to recover omitted candidates. Index mount coverage remains separate. Async status packagesRead advances after each attempted package. Cancellation is cooperative between packages, slots and tags.

Run `cue4x search --kind all --children` at the root, then pass a returned directory path to `--under` without a trailing slash. Directories retain path and kind and have no ID. Resource rows retain id with any comma-separated projection of id, path and kind. Choose package (default), directory, file or all with `--kind`. Combine filters by intersection. `--ext` accepts a final extension with optional dot and excludes directories. Literal matching treats punctuation literally. `--match glob` matches the entire path with * and ? spanning separators. `--match regex` uses non-backtracking expressions with a 100 ms per-path timeout. Matching ignores case.

Coverage counts scanned archives and loose files, skipped archives and conflicting paths across the mount. Conflicts are omitted and set partial, with exit 4 (ambiguous_source) unless missing archives take precedence (exit 6). Repeat filters and projection on continuation.

## Version comparison

Run `cue4x snapshot before.json` before updating, then `cue4x diff before.json` against the selected profile or `cue4x diff before.json --to after.json` offline. Use a new file outside the installation for each snapshot. Publication is atomic and refuses replacement. Keep the installation stable while scanning.

Format 1 is a local JSON document with format, parser scope fingerprint, archive name hashes, mount version, sorted entries (virtual path and SHA-256 digest), and a checksum over the preceding data. Treat it as private inventory. The checksum detects accidental corruption. Only compare trusted snapshots of the same game and scope. Paths are data only. Match exact ordinal effective paths across the complete resource index, including standalone files. Hash framed raw member names and bytes including package companions and optional segments. No metadata estimates or object decoding. A rename counts as removal and addition. A changed loose project prefix changes virtual paths. Unavailable archives, conflicts or unreadable members abort the scan. A missing or renamed baseline archive or UCAS file fails with missing_source (5). Additional patches are allowed. Loose paths absent from a complete scan count as removals. Verify the expected installation and virtual project prefix first.

Each live page reads all effective content again, using memory for inventory and the largest member. Offline comparison reads both inventories. Counts span all paths. Changes page in ordinal order with --limit and --cursor bound to both checksums. Only currentId selects live data. For repeated pages save both snapshots explicitly. Live commands support --no-daemon or --async. Poll jobs status (packagesRead counts resources here), cancel between reads and use jobs result for the submitted page. A committed snapshot survives job expiry or late cancellation.

### Export batches

Choose one selector. Positional IDs retain the flat layout and 1–20 limit. For larger selections use a local UTF-8 file containing 1–10,000 exact IDs (4 MiB maximum) in request order, one per line, with the same input rules as positional IDs. For recursive selection copy the version from a current package ID and specify a nonempty mounted folder. Raw includes packages and standalone files. Embedded, JSON and metadata select packages. Other conversion formats except media scan up to 100 packages and select up to 100 matching object slots by declared class, in ordinal mounted path then numeric slot order. Standalone conversions and bank media require explicit IDs. Each selected object gets its own ID receipt and slot directory, including any companion files. Unrelated classes are skipped. Unsupported payloads and output conflicts remain item failures. Empty selections return not_found. Ambiguous sources, unreadable export tables and either limit exceeded stop selection before writing. Narrow the folder when either scan limit is exceeded. ID lists run in groups of 100 on the same mount.

```sh
cue4x export --folder "${version}:Fixture/Content" --format raw --output ./tree
cue4x export --ids-file ids.txt --format json --output ./many --async
cue4x jobs status "$job"
cue4x jobs result "$job" --limit 20
```

Standalone raw batch files now mirror the mounted path directly without an extra filename directory. Packages and conversions retain their layout. Optional `--manifest receipts.jsonl` writes one UTF-8 JSON receipt per input in order, including errors and canceled rows after interrupted publication. Choose a separate path outside game data. Existing manifests require `--overwrite`.

Package and conversion batch directories mirror each resource's mounted path including extension, then object slot when present. Repeated destinations fail even with overwrite. Review member receipts on incomplete raw groups. Retry failed IDs alone in a new list with a fresh output directory. A group publishes companions before its primary, each by atomic rename.

For a compact synchronous receipt run `cue4x export --ids-file ids.txt --format raw --output ./out --manifest rows.jsonl --summary`. The stdout object reports succeeded and failed item counts, errors keyed by code, bytes across published files (including members of failed items), the absolute manifest path, partial and optional unavailable source count. Read the JSONL for individual receipts. Mixed results retain exit 6. When all items fail the summary still appears and stderr reports the first failure with its usual exit code. If manifest publication fails after writes, keep the full stdout items and reconcile their paths and artifacts before retrying (io_error, exit 6). Preflight errors can have empty stdout.

Use `cue4x jobs result "$job" --failed --limit 20` for attempted export failures in input order. Repeat --failed with each resultNext cursor. A successful batch yields an empty items array. The partial flag, diagnostic and exit code describe the whole job even on empty pages. Check artifacts for members already published on failed or canceled items.

Async export requires the daemon. Check packagesRead for attempts and succeeded/failed for terminal item counts. Use resultNext as --cursor on jobs result. Each page reports overall partial status. Cancellation stops at publication boundaries and retains receipts for attempted items, including published members. Queued cancellations have no receipts. Recheck job state before retrying after a lost reply, and verify retained receipts, the manifest and written files before retrying only failed or unexecuted IDs. Results expire with the normal jobs history; a lost job id returns not_found (3).

### Optional single-track decoding

Both preview and WAV export also accept WEM, BINKA, OPUS, FLAC, AT9 and XVAG via vgmstream and RADA via radadec. HCA and ADX use built-in readers for compatible unencrypted tracks. Payload export preserves these bytes without decoding. Preview limits apply after conversion, which can decode the entire file. External processes have 30 seconds and a 512 MiB WAV output limit. Check per-item codes including `vgmstream_missing`, `radadec_missing`, `decoder_timeout` and `decode_failed`.

Configure trusted absolute paths in CUE4X_VGMSTREAM (vgmstream-cli.exe with adjacent DLLs) or CUE4X_RADADEC (radadec.exe) before starting the daemon or standalone CLI. For offline deployment extract the official archive into a trusted directory and configure its executable. Only after explicit user permission run `cue4x install-vgmstream --consent` for Windows x64. This verifies the official r2168 vgmstream-win64.zip against SHA-256 692d45070852a35c1fa42726aa3c9de528e44eec925d37d99b1074256b99a229 before publishing under %LOCALAPPDATA%/Cue4X/tools/vgmstream/r2168. Success returns the absolute managed executable `path` and `status`: `installed` after publishing the verified download or `reused` when the executable already existed and no download occurred. Neither status establishes track support or decoder use.

### Landscape images

Select a Landscape proxy or LandscapeComponent object ID. Use `--format heightmap` for a 16-bit grayscale PNG of stored heights (R × 256 + G, local Z = (sample − 32768) / 128). Use `--format weightmap` for one 8-bit grayscale PNG per allocated layer. Read each artifact's `source` for the resolved layer object path. Ordinal path order determines the primary .weightmap.png and subsequent .weightmap.1.png etc. A layer absent on a component contributes zero. No allocations return `unsupported`.

Columns increase with section X and rows with section Y from the minimum section base. Shared vertices appear once. Only complete rectangular grids with matching seams and desktop/mobile linear BGRA8 mip zero are supported. Weight textures must match the component's packed subsection dimensions. Invalid allocations or conflicting samples fail with `decode_failed`. World USDA exports geometry only.
Search defaults to packages. Try `cue4x search --children --kind all` to see immediate folders too. Use `cue4x search --under Fixture/Content` without a trailing slash. All path modes ignore case. Literal searches substrings, glob matches the entire path (`*` and `?` can cross /), and regex searches anywhere unless anchored. Try `cue4x search '*Shield.uasset' --match glob` or `cue4x search '^Fixture/Content/Shield[.]uasset$' --match regex`.

For empty results, `scope` describes the virtual directory before filtering. `present` means root or indexed descendants, `missing` means no indexed descendants with complete index coverage, and `unknown` means incomplete index coverage prevents deciding. Check partial and scan coverage separately. For properties supply text or --under and a top-level --property. In PowerShell 7.3+ Standard mode use `cue4x search Shield --scan properties --property Score --value '"41"'` for a JSON string. Unquoted 41, true and null retain their JSON types.

## Preview and export batches

Read stdout and stderr even on nonzero exit. Exit 6 preserves usable files and original input order, including preview cell numbers. Check each receipt and the unavailable source count on stderr. Missing sources can hide newer versions. Refresh IDs after mount changes. For asynchronous exports inspect every jobs result page, including pages with only successes.

Use --strict to require a complete mount and validate selections before writing. Runtime failures can leave published files. Positional duplicates and conflicting destinations reject the request. In a default ID manifest only the first occurrence attempts publication, even with overwrite. Later duplicates have individual failure receipts. Strict mode rejects duplicate manifests before publication.

Use `cue4x inspect "$db" --find-blob TEXT` for exact UTF-8 bytes (1–256 UTF-16 units) in BLOBs only. Optionally restrict with `--table` and `--columns`. Each matching row lists up to eight overlapping blobMatches in column and byte order with column, zero-based offset, contextOffset and hex (up to 16 surrounding bytes per side). Excess matches set truncated. Follow next for subsequent rows even on empty budget pages.

SQLite images above 67,108,864 bytes return database_too_large before reading the image. Single-ID diagnostics give actual and maximum bytes. Batch item errors include actualBytes, maxBytes and hint. Use `cue4x export "$db" --format raw --output ./original` to preserve the file.
