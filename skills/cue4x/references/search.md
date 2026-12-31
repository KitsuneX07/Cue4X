# Search, inspect and verify paths

Read this before a discovery or lookup task: choosing search modes, interpreting coverage, reading properties, checking incoming references, or verifying virtual paths. Read the CLI help and live schema for option syntax, or [focused schema queries](schema.md) for one type or mode.

## Search basics

Read `cue4x schema search` for required fields by mode. Search defaults to packages.

- Browse with `cue4x search --children --kind all`, then reuse a directory path with `--under` and choose the resource kind.
- For a group repeat without `--group` to get IDs.
- Combine alternatives that share a scope, for example `cue4x search '(Guide[.]ini|Options[.]json)$' --match regex --kind file --under Fixture/Content`.
- Literal, glob and regex discovery ignore case. Literal matches substrings, glob matches the entire path (`*` and `?` can cross `/`), and regex searches anywhere unless anchored. Keep exact spelling for path verification.

Translate the user's concept into likely path fragments and synonyms yourself. Start with a small package page such as `cue4x search Shield --limit 5`. Browse immediate children or narrow by directory before widening the query. Follow `next` with the same options and cursor until enough evidence is available. Pass each returned ID unchanged as one quoted argument. On stale IDs or cursors, recheck the mount, restart discovery and confirm the selection again.

## Scope, coverage and empty results

Prefer narrow `root` or `roots`. For example, add `"excludeDirectories":["ThirdParty/Video"]` to the profile if that subtree is unrelated. This prunes that exact relative directory under each root. Keep possible patches in scope.

Record the mount version and page through `cue4x info --explain` using `--cursor` until `next` is null, including on exit 5 or 6. Check `reasons` and group unresolved `items` by `root`, `path`, `stage` and `reason`. Compare version, skipped counts, conflicts and scan completion on later pages. Recheck changes and restart selection on version changes. Report scope once with `coverage.excludeDirectories`, `excluded` (directories pruned), `ignored` (confirmed foreign archives) and unresolved sources. Limit absence claims to fully checked paths and completed scans. Whole-game coverage stays unknown.

For empty results, `scope` describes the virtual directory before filtering:

- `present` means root or indexed descendants.
- `missing` means no indexed descendants with complete index coverage.
- `unknown` means incomplete index coverage prevents deciding.

Check `partial` and scan coverage separately. An incomplete mount cannot establish absence.

## Properties, values and types

For properties supply text or `--under` and a top-level `--property`. In PowerShell 7.3+ Standard mode use `cue4x search Shield --scan properties --property Score --value '"41"'` for a JSON string. Unquoted `41`, `true` and `null` retain their JSON types.

For component positions run `cue4x search Stage --scan properties --property RelativeLocation`. Follow each hit with `cue4x inspect "$id" --at "$at"` and read `selected.value.vector` in UE XYZ order. Use `cue4x export "$id" --format json --output ./out` for all properties. Compare components locally because `--value` accepts scalars. Check `cue4x schema inspect` for the other struct shapes.

## Text scan

When filenames and property names are unknown, try `cue4x search Farewell --scan text`. The literal searches decoded package and file values by ordinal case-insensitive substring. Narrow with `--under` or `--ext` before loading packages. `--type` filters after reading export slots. For dense results use `cue4x search Farewell --scan text --limit 100` to reduce repeated decoding.

- Check `scan.text`, `partial` and stderr even for empty pages (incomplete scans exit 6).
- Follow `next` with the same query and options even on empty pages. When `scan.resume` is present, a budget stopped the scan. Drain `resultNext` on the job first. Use `scan.hint` to check scope or switch to SQLite inspection.
- Inspect property hits by `id` and `at`. For table hits run `cue4x inspect "$id" --entry "$index"` to check the key and value or `rowName` and fields. Keep `--entry` and add `--at` from a DataTable field hit, or `/0` (key) or `/1` (value) for a long StringTable string.
- Try `cue4x search 开始 --scan text --kind file --ext locres` for translations. Keep each file `id` and path to distinguish languages.
- Pass `id` and `--at` to inspect for JSON and localization, or `id` and `--offset` for plain text and Lua source.
- Use `--kind package` for packages alone. `--type` selects packages only.

## Counts, grouping and scan cost

For counts and indexed bytes use `cue4x search Shield --group directory`. Narrow by path before reading export metadata with `cue4x search Shield --scan exports --group type`. Decode only when needed, for example `cue4x search Shield --scan properties --property Score --value 41`. Recheck the returned object ID and `at` with inspect. Check `partial` and scan coverage before inferring absence. Narrow incomplete scans and use `--async` for slow pages.

## Inspect packages and objects

Inspect a matching package ID to distinguish exports by type, name and slot, including duplicate names. Inspect an object ID for specific properties, paging or drilling into a value as needed. Follow outgoing links there.

## Incoming references

For incoming dependencies use `refs` on the package ID. Report `scanned` and `skipped` counts with the results. Run `cue4x refs "$package" --fields path`.

- IoStore targets use container headers and Pak targets scan cooked Pak import tables when source is live.
- For repeated Pak queries run `cue4x index build` with the same profile, then repeat refs and verify `source` is `index`.
- Use the same private writable configuration home (`CUE4X_CONFIG_HOME` or user application data) outside all game roots for both calls. Indexes store plaintext paths under `Cue4X/indexes`.
- Rebuild after upgrading from adjacent indexes or replacing archives, including changes preserving size and modification time.
- Follow every `next` with the same query. Check `scope` and `coverage.outside` (other formats), `failed` (unreadable in scope) and `skipped`. Only an exhausted, complete scan with no failed or skipped sources and no hits rules out direct package imports within that scope. Report outside packages separately. Exit 6 leaves usage uncertain.
- Soft references and property-level usage require separate evidence. An unsupported index leaves incoming usage unknown.

## Inspect several IDs from a file

For several root pages, put exact package, object and file IDs in a UTF-8 list, one per line (1–10000 lines, up to 4 MiB). Run `cue4x inspect --ids-file ids.txt --limit 10`.

- Keep stdout and `next` on nonzero exits.
- Mixed results or incomplete mounts return exit 6 with a partial diagnostic. If every ID fails on a complete mount, the first error determines the exit and diagnostic.
- Preserve order and duplicates, check each `id` and `error.code`, and follow outer `next` with the same list.
- For a row's `result.next` use the positional ID and `--cursor`. For `selected.nextOffset` use `--offset`.
- Repeat an explicit `--cross-bank` on batch pages and bank continuations.
- Retry `result_too_large` with the individual ID and `--fields`.
- Check `partial` and coverage before interpreting missing results.

## Mounted SQLite databases

For a mounted SQLite file, use `cue4x inspect "$db"` to get exact table names, column types and primary-key positions. For example, preview with `cue4x inspect "$db" --table terms --columns id,label --limit 1`, or read one exact value with `cue4x inspect "$db" --table terms --where language=en --blob-strings`. Replace the sample names and values with evidence from the schema and the user's request.

To find text across one database or a list of database IDs, follow [SQLite searches](sqlite.md). Run `cue4x inspect --ids-file databases.txt --find "target text"`, check each status, keep hits from partial pages and repeat with the same list, text and `--cursor` until `next` is null. A failure or unstarted ID cannot establish absence. Follow up with `--table` and `--find` on the matching file ID.

Report `database.scanned` and `stoppedAt`, follow `next` even on an empty partial page, and distinguish matched columns from truncated previews. Treat `--blob-strings` previews as heuristic UTF-8 evidence; check the byte offset and truncated flag. Inspect mixed roots first, then continue each database separately.

## Verify virtual paths

When a table or media ID suggests several paths, put the exact virtual paths in a UTF-8 list and run `cue4x search --paths-file paths.txt`. Follow every page. Use only IDs from found rows. Recheck a candidate with the proposed spelling, report conflicts and keep unknown paths separate from verified misses. State how many paths you actually checked.

For example, if 378 event names match bank names and you verify three WEM paths, report those two counts separately. A constructed path remains an inference until checked. A found file confirms visibility in the current mount. Check the event links separately before claiming that the event plays it.
