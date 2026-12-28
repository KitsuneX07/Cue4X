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
