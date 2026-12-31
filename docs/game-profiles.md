# Game profiles

This design covers setup for the [target CLI](cli.md#commands-and-cost). A profile lets another agent session reopen the same game data without guessing the engine version, scanning the machine or reading FModel settings.

## Select a parser preset

`cue4x games search [text]` searches the pinned CUE4Parse [EGame catalog](https://github.com/FabianFG/CUE4Parse/blob/158f746974212528a4db518ffe7e2bbe10b30e83/CUE4Parse/UE4/Versions/EGame.cs). It works offline without a profile. Match a literal substring of preset names, ignoring case. Omit the text to browse. Use the [CLI paging rules](cli.md#bounded-reads) in ordinal ID order, binding cursors to the catalog version.

For example, `cue4x games search Wuthering` returns a parser choice.

```json
{"items":[{"id":"GAME_WutheringWaves","engine":"GAME_UE4_26","specialized":true}],"next":null}
```

Copy the returned `id` into `game`. The engine field describes the base version. Substituting `GAME_UE4_26` here would discard game-specific behavior. A catalog entry alone cannot confirm that a particular build will parse. See the [compatibility decision](adr/0002-game-compatibility.md).

## Define the inputs

A minimal profile needs an explicit directory and a preset. This illustrative `demo.json` uses the preset above with fictional paths.

```json
{
  "root": "./Demo/Content/Paks",
  "game": "GAME_WutheringWaves",
  "texturePlatform": "DesktopMobile",
  "mappings": "./Demo.usmap"
}
```

| Field | Meaning |
| --- | --- |
| `root` | Single local game directory. Supply exactly one of `root` and `roots`. |
| `roots` | Nonempty ordered array of local directories, for example `["base/Game","extras/Game"]`. Resolve each beside the source JSON. Named profiles save absolute paths. |
| `excludeDirectories` | Optional array of literal relative directories to prune under each root, for example `["ThirdParty/Video","Tools"]`. |
| `game` | Required preset ID. Reject unknown names and numeric enum values. |
| `texturePlatform` | Optional texture platform. Default to `DesktopMobile`. |
| `versioning` | Optional overrides for `customVersions`, `options` and `mapStructTypes`. |
| `mappings` | Optional path to a local `.usmap` for this game build. |
| `keysFile` | Optional private local file of authorized keys. Accept a GUID-to-key map or the FModel main key and GUID-indexed dynamic key structure. |
| `mappingsEndpoint`, `keysEndpoint` | Optional remote sources for a named profile. Each specifies a user-approved HTTPS `url` and an FModel-compatible JSON selection `path`. |

Prefer narrower roots first. Exclusions match whole directory paths from each root before descending into them. A separately configured nested root starts its own scan. Both slash styles work. Windows uses case-insensitive matching and other platforms use ordinal matching. Omit drive names, leading or trailing separators, empty segments, `.`, `..` and wildcards. Rules may name absent directories. Files and paths inside archives are outside this filter.

Run `cue4x schema profile check` for direct JSON and `cue4x schema profile create` for named sources. Read `profileInput.fields` for the accepted names and types. Use unique, case-sensitive names and omit absent optional values. All strings must be nonblank. A direct file accepts local inputs only. For each named source choose at most one of `mappings` and `mappingsEndpoint`, and at most one of `keysFile` and `keysEndpoint`. Both endpoints require string fields `url` and `path`. Creation and replacement with `--from` work offline. Check the saved name offline. Only an explicitly authorized `profile update NAME` without `--from` refreshes configured endpoints.

Use the selected preset's defaults for omitted settings. Follow the [FModel versioning conventions](https://github.com/4sval/FModel/blob/0c760dfd06083879bda7cc4b657ea9d6cff4c76c/FModel/Settings/VersioningSettings.cs) for custom version records, boolean options and map key/value type pairs. Pass them to CUE4Parse as overrides. Reject unsupported settings with the offending field name. Never silently switch presets.

## Reuse a profile

Local profiles are stored under `%LOCALAPPDATA%\Cue4X\profiles`. Setting `CUE4X_CONFIG_HOME` to an absolute private directory places profiles, cache, and secrets under its `Cue4X` subdirectory. Check `cue4x paths` for the [active locations](../skills/cue4x/references/filesystem.md). Keep it outside every game directory. A successful profile check requires access to every configured directory. Mounting can still return partial results when one directory becomes unavailable. Use a single filename component without a leading dash, trailing space or dot, reserved device name, or `.json` suffix. Creation and replacement check all configured local inputs before saving. Only the key file path is copied. Use `profile list --limit 1` and pass the returned `next` to `--cursor` for the next page.


The following sequence registers a local file as a named profile, checks its inputs, and queries the game.

```sh
cue4x profile create demo --from ./demo.json
cue4x profile check demo
cue4x info --profile demo
cue4x search T_Shield --profile demo
```

- For game data commands, select a profile with `--profile` first, then `CUE4X_PROFILE`. A value ending in `.json` denotes a file. A bare name such as `demo` selects a saved profile. Reserve the `.json` suffix for files. A missing selection yields `profile_required`. Never fall back to the last game used.
- Resolve a file argument against the caller's working directory and paths inside it against the file's directory. On creation, save a copy with resolved paths under the user's Cue4X configuration directory. Later edits to the source file do not alter the named profile.
- `profile list` returns saved names and preset IDs only. Page in ordinal name order using the saved profile inventory as the cursor version. `profile create` rejects an existing name. `profile update demo --from ./revised.json` replaces the saved settings after validation. Both return the name and preset ID.
- `profile check` validates the preset, overrides, directory and configured local or cached inputs without mounting or contacting endpoints. Report each configured input's availability. Use exit 2 for invalid settings and exit 5 for unavailable inputs. Use `info` to test mounting and `inspect` to verify a specific object's properties.

## Refresh external data

Local files and endpoints are alternatives for each input. Reject a profile that supplies both for the same input. Use a named profile for remote sources so the cache has an explicit owner.

For mappings, replace `mappings` with `mappingsEndpoint`. This example uses a placeholder URL. Use an approved HTTPS metadata source without credentials, a query, or a fragment. The first JSONPath match must be an absolute HTTPS download URL. Cue4X ignores remote filenames and disables redirects.

```json
{"root":"./data","game":"GAME_UE4_26","mappingsEndpoint":{"url":"https://example.invalid/builds","path":"$[0]['url','fileName']"}}
```

With an existing `data` directory, `cue4x profile create demo --from ./demo.json` saves the configuration offline. Until a mapping is cached, `cue4x profile check demo` reports `mappings: false` and exits with 5. Use a real, approved endpoint before requesting a refresh.

On Windows, configure a team-controlled authorized service with `"keysEndpoint":{"url":"https://localhost/authorized","path":"$.inputs"}`. Use a public configuration URL without credentials, query or fragment. The service must authorize access independently. Select exactly one keysFile object using `$`, member names or array indices. Cue4X refuses redirects and uses normal system certificate validation. A current-user DPAPI file in `secrets` holds the parsed keys and references any paired download in `cache/mappings`. Refresh validates and publishes the mapping before switching the protected record. Clearing mappings preserves the keys. Offline checks use `keysFile` for availability and refresh lists `keysFile` when keys change.

Only `profile update <name>` without `--from` contacts configured endpoints. Follow the [FModel endpoint conventions](https://github.com/4sval/FModel/blob/0c760dfd06083879bda7cc4b657ea9d6cff4c76c/FModel/Api/DynamicApiEndpoint.cs) for selecting mapping metadata or authorized main and dynamic keys. Validate the new inputs before replacing the previous cache. If refresh fails, preserve the last usable set and report the failure. Invalidate cached inputs when their source, game root or preset changes.

Report which inputs changed and which are unavailable. Keep key material in private user storage. Exclude values, raw endpoint responses and authentication details from profiles, logs, receipts and mount tokens. Use local or cached inputs during ordinary queries. A missing required input produces a diagnostic with the next action, never a background download.

## Acceptance scenarios

1. Find a game-specific preset on a machine without game files or FModel. Verify that selecting it preserves its ID and applies only the requested overrides.
2. Register a profile with relative paths, change working directory and reopen it by name. Check that an explicit file selection takes precedence over an environment default.
3. Refresh from a controlled test endpoint with synthetic data. Simulate a failed refresh, verify the prior cache still works offline, and check both output streams for secret values.
4. Change the effective preset, platform, overrides or mapping and reject a previous object ID. Two profiles with identical effective settings must yield the same mount version.
