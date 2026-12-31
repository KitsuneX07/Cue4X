# Batch and manifest exports

Read this before recursive folder exports, ID-list exports, manifest reconciliation or strict-mode validation. For asynchronous polling see [Background jobs](jobs.md); for a summary receipt or failed job items see [Review a large export](export-summary.md).

## Folder exports

For a bounded recursive raw copy, take the version from a current package ID and run `cue4x export --folder "${version}:Fixture/Content" --format raw --output ./tree`. For matching texture objects run `cue4x export --folder "${version}:Fixture/Content" --format png --output ./images`. Narrow to 100 packages and 100 matching slots. Check each object ID and artifact path in the receipts.

## Batch exports from an ID list

For exact selections put up to 10,000 IDs (4 MiB) in `ids.txt`, one per line. Run `cue4x export --ids-file ids.txt --format json --output ./many --manifest rows.jsonl --async`, poll `cue4x jobs status "$job"`, then read `cue4x jobs result "$job" --limit 20` through `resultNext`. Add `--summary` to compare succeeded and failed counts with the input, and `jobs result "$job" --failed --limit 20` to page failed items as in [Review a large export](export-summary.md). Standalone raw files follow mounted paths directly. Use the ordered JSONL rows to locate files and errors. Reconcile canceled work against member receipts and retry only failed or unattempted IDs.

## Partial results and receipts

Read stdout and stderr even on nonzero exit. Exit 6 preserves usable files and original input order, including preview cell numbers. Check each receipt and the unavailable source count on stderr. Missing sources can hide newer versions. Refresh IDs after mount changes.

## Same-named files in several directories

For same-named files in different language directories, put the verified file IDs in `ids.txt` and use `cue4x export --ids-file ids.txt --format raw --output ./out --manifest rows.jsonl`. Match each JSONL row to its input. Read successful files by their returned absolute paths using a long-path-capable reader. If a reader cannot open a file, check that exact path and the reported byte count before treating it as missing. Avoid reconstructing paths or counting files by walking the output tree.

## Strict mode

Use `--strict` to require a complete mount and validate selections before writing. Runtime failures can leave published files. Positional duplicates and conflicting destinations reject the request. In a default ID manifest only the first occurrence attempts publication, even with overwrite. Later duplicates have individual failure receipts. Strict mode rejects duplicate manifests before publication.

## Terrain

For [terrain exports and previews](terrain.md), join each actor receipt to its placements and check adjacent edges.
