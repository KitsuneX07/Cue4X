# Background jobs and async work

Read this for slow searches, asynchronous exports, job polling, cancellation or manifest reconciliation.

## Lost connection

For `daemon_unavailable`, check `stage`. A connection can retry once before the first send. For `send` or `response` the daemon may have accepted the work. Check `cue4x jobs list`, saved IDs and files before resubmitting. Restarting discards job history. For a version mismatch, finish or reconcile existing jobs first.

## Background search

On exit 6 keep usable stdout, read the stderr code and hint, and report incomplete coverage or mixed outcomes.

For a slow search, submit one page with `cue4x search --async` and save the top-level `id`. Use that ID alone for status, cancellation and retrieval. The local daemon must be available.

Poll `cue4x jobs status` with that ID at intervals, cancel unwanted work with `cue4x jobs cancel`, and read completed pages with `cue4x jobs result`. A successful status lookup can report failed work. Check `state` and `error` before retrying. Follow `resultNext` within that snapshot.

Use `next` on a new search with the original filters to advance through the mount. Wait on pending jobs; for a single bounded wait use `cue4x jobs result "$job" --wait --timeout 30` as described in [Wait for an async page](wait.md). If the daemon loses the job or it expires, verify the profile and resubmit only if still needed.

## Async batch exports

For large `export --ids-file` requests add `--async`, keep the returned job ID, poll `cue4x jobs status "$job"`, then read `cue4x jobs result "$job" --limit 20` through `resultNext`. Inspect every jobs result page, including pages with only successes. See [Batch exports](batches.md) for the export side.
