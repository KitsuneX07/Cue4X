# Choose the next action

Read each diagnostic and failed item's `code`, `message`, `hint`, `field` and available `stage`. Record the inspected type, ID, format and options for conversion failures. Keep unknown causes unresolved when stages share a code.

For a default batch where every item failed, stdout can be empty with one JSON diagnostic per input on stderr. The first error determines the exit. With `--summary` read counts and the manifest even on total failure.

Exit 6 can reflect missed sources, an unfinished scan or mixed item outcomes. Check coverage, `scan.resume` and individual receipts independently. Keep valid rows, report conflicts and skipped sources, and follow [batch reconciliation](batches.md#reconcile-one-chunk) before retrying writes.

- **Continue** with the same filters and `next` even after an empty scan page. For `job_pending` keep the job and cursor. For `queue_full` wait for capacity.
- **Correct inputs** for `invalid_argument` or `invalid_cursor` using the original fields, filters and live schema. For oversized inspect pages (`result_too_large`) narrow to one ID and project `--fields`. For `mount_failed` check info, archives and profile. Check mappings on `mapping_required`, slots and dependencies on `not_found`, and type, options and decoder evidence on `unsupported` or `decode_failed`. Preserve raw bytes where needed. Follow [Audio](audio.md) for optional decoder approvals.
- **Rebuild selection** for `stale_id` or `stale_cursor`. Compare `mountChange.previousVersion` and `currentVersion` with `info.version`. For a changed job cursor restart retrieval from its first page. Drop old mount cursors, search again and confirm targets with inspect. Use returned IDs verbatim.
- **Reconcile first** for `output_exists`, cancellation, lost results or interrupted writes. Inspect the destination and receipts. Use a fresh directory for confirmed failures. Hold ambiguous IDs.

For `daemon_unavailable` inspect `stage` when available:

| Stage | Action |
| --- | --- |
| `startup` | Check daemon status and startup permissions. |
| `connect`, `handshake` | The CLI already retries transient I/O once before sending. Check daemon readiness before any further attempt. |
| `request` | Check options and reduce the input size. The request has not been sent. |
| `version` | Resolve CLI and daemon compatibility first. |
| `send`, `response`, missing or unknown | Work may have started. Before another write or submission, check `jobs list`, status, receipts and files. Replay a safe read once if needed. |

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

## Canceled or missing exports

`job_canceled` (4) may return receipts. Terminal jobs expire after five minutes, eviction beyond 16 retained jobs, or daemon exit/restart. On `not_found` (3) check `cue4x jobs list`. On export failures use the saved ID list, JSONL and files to [reconcile the chunk](batches.md#reconcile-one-chunk). Retain any missing or contradictory evidence for review.
