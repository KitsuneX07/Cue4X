# Recover from missing arguments or job results

Read stderr JSON for `code`, `message`, `field` and `hint`. Use the hint's shortest syntax with a real target from prior output; do not guess IDs or paths.

## Missing ID or output directory

- `inspect` without an ID or `--ids-file` returns `invalid_argument` (2) with `field: "id"`. Supply `cue4x inspect <id>` or `cue4x inspect --ids-file <file>`.
- `export` without a selection returns `invalid_argument` (2) with `field: "id"`. Supply positional IDs, `--folder <version>:<path>` or `--ids-file <file>`; for example `cue4x export <id> --format <format> --output <dir>`.
- `export` without `--output` returns `invalid_argument` (2) with `field: "--output"`. Add `--output <dir>` with a fresh directory outside game data.
- An unreadable or empty `--ids-file` returns `invalid_argument` (2) with `field: "--ids-file"`. Write 1–10,000 UTF-8 IDs, one per line, up to 4 MiB.
- `jobs status`, `jobs cancel` and `jobs result` without an ID return `invalid_argument` (2) with `field: "id"`. Use the top-level id from `--async` stdout.

## Pending jobs

`job_pending` (exit 4) means the original job still exists. Keep the same ID and cursor; do not resubmit.

```sh
cue4x jobs status "$job"
cue4x jobs result "$job" --wait --timeout 30
```

A `--wait` timeout leaves the job running and reports `job.id` and `job.state` on stderr. Retry the same command and cursor, or poll `jobs status`. Continue within the job with `resultNext` as `--cursor`.

## Canceled jobs

`job_canceled` (exit 4) can retain partial results. Verify before retrying:

1. Read retained receipts with `cue4x jobs result "$job"` and `--failed`, following `resultNext` with `--cursor`.
2. Check the `--manifest` JSONL rows and the files and `artifacts` already written.
3. Retry only failed or unexecuted IDs in a fresh output path. Do not replay the whole batch.

## Expired or lost jobs

Terminal jobs expire after five minutes, eviction beyond 16 retained jobs, or daemon exit/restart. Lookup returns `not_found` (exit 3).

1. Run `cue4x jobs list` and check whether the ID remains.
2. Reconcile saved receipts, the manifest and written files before resubmitting.
3. Retry only the failed or unexecuted IDs still needed. If no receipt or file exists, resubmit only the selection required for the current request.
