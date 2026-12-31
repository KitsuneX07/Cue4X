# Text scan paging cost

At `923d9a7`, each search cursor replayed the full bounded scan. For four hits,
a search limit of one quadrupled package loads, decode attempts and node visits.
Paging one retained job with `resultNext` kept scan work at one pass.

## Synthetic replay

Windows x64, .NET SDK 10.0.202, Debug CLI. Copy only
`tests/Cue4X.Tests/Fixtures/Tables/Tables.pak` into an empty data directory.
Set CUE4X_PROFILE to a sibling JSON file containing
`{"game":"GAME_UE4_27","root":"data"}`. Use an isolated CLI copy and daemon.
For each row start a fresh daemon with a warm-up
`cue4x search e --scan text --limit 100`. Run three complete traversals.
Follow each next with the same query and --cursor. In async mode submit
each search page with --async and drain `jobs result ID --wait --limit N`
using resultNext as --cursor before advancing search.

| Mode | Search limit | Result limit | Loads | Decodes | Visits | Scan ms | Wall ms | Peak MiB |
|---|---:|---:|---:|---:|---:|---:|---:|---:|
| Sync | 4 | — | 4 | 4 | 135 | 0.843 | 210 | 56.34 |
| Sync | 2 | — | 8 | 8 | 270 | 1.716 | 399 | 58.27 |
| Sync | 1 | — | 16 | 16 | 540 | 3.308 | 817 | 61.79 |
| Async | 4 | 4 | 4 | 4 | 135 | 0.782 | 361 | 57.67 |
| Async | 2 | 2 | 8 | 8 | 270 | 1.558 | 719 | 61.02 |
| Async | 1 | 1 | 16 | 16 | 540 | 3.036 | 1451 | 65.06 |
| Async | 4 | 1 | 4 | 4 | 135 | 0.935 | 927 | 59.62 |

Work counts are cumulative per traversal. Temporary probes in ScanOptions.Run
counted Inspection.Load and TextScan.Read calls (one Inspection.Decode attempt
each), recorded TextScan.Visited and timed entry through the end of traversal
before logging. Times are medians of three totals. Wall time includes dotnet
client startup, IPC and retrieval. PeakWorkingSet64 is the highest daemon
working set observed at scan boundaries across the three runs, including warm-up
and retained history. It excludes clients and can miss peaks after the last scan.
Package calls measure logical reads. Physical disk bytes and OS cache hits are unknown.

All 21 traversals matched the warm-up's ordered JSON items, scope, coverage,
partial and scan objects. Each scan reported four packages, four exports, one
failure, one unsupported value, four matches and no truncation. Exit 6 was
expected. Reusing a limit-one cursor with query Bye or --kind package yielded
invalid_cursor (2). Stopping the daemon, adding Fixtures/Base.pak and replaying
the original query with that cursor yielded stale_cursor (4).

Prefer a larger search limit (up to 100) and smaller job result pages when
response size matters. This fixture is dominated by client startup. Before
adding a cache, measure a larger decode-heavy synthetic corpus and retained
memory across concurrent jobs. Any reuse must preserve mount and query
validation, ordering, coverage and scan limits.

## 10,000 loose packages

Windows x64, .NET 10.0.6, Debug, baseline `26b47bb`. A temporary test mounted
Tables.pak as above and copied each Records component to
`Group{i/10:D4}/{i:D5}.{extension}` for i = 0..9999. Keeping the four originals
gave 10,004 packages. With one warm index per process, time ScanOptions.Run
after a one-window warm-up for `e`. Use default all scope, limit 100 and
follow Resume until exhausted. Repeat twice per build. For dense paging
use offsets 0..90 by tens in the first window. Allocations are process-wide
GC.GetTotalAllocatedBytes deltas on traversal two.

| Work | Package loads | Before ms (1 / 2) | After ms (1 / 2) | Allocated MiB before / after |
|---|---:|---:|---:|---:|
| absent, 101 pages | 10004 | 4195 / 3507 | 3919 / 2658 | 288 / 162 |
| absent, --type Other | 10004 | 3851 / 3786 | 4191 / 2339 | 238 / 113 |
| e, ten pages of ten | 1000 | 366 / 241 | 235 / 284 | 26 / 16 |

Both full passes visited 50,135 nodes each. The type filter reduced visits
to zero while still loading every package. Scans now skip directory synthesis
and reuse indexed files. Process peak working set including setup was 125.8
and 125.9 MiB respectively. Canceling in the package 50 progress callback
over 50 runs took 0.022 / 0.037 ms median and 0.246 / 0.207 ms maximum to
throw. This measures cooperative cancellation between small packages.
Mounting, IPC, client startup and interruption inside a large decode are
outside these timings.

Timing varied, especially for dense hits. Ten small pages decoded the same
100 packages ten times (6,150 visits versus 615 for one page of 100).
Use `--limit 100` and drain job result pages for smaller responses.
Keep the existing budgets and scan counters. Larger windows would also
increase dense replay work. These measurements cover one sequential search
on small synthetic tables and leave concurrent cache costs open.
