# Batch and manifest exports

Read this before recursive folder exports, ID-list exports, manifest reconciliation or strict-mode validation. For asynchronous polling see [Background jobs](jobs.md); for a summary receipt or failed job items see [Review a large export](export-summary.md).

## Folder exports

For a bounded recursive raw copy, take the version from a current package ID and run `cue4x export --folder "${version}:Fixture/Content" --format raw --output ./tree`. For matching texture objects run `cue4x export --folder "${version}:Fixture/Content" --format png --output ./images`. Narrow to 100 packages and 100 matching slots. Check each object ID and artifact path in the receipts.

## Batch exports from an ID list

Use [the chunk workflow](export-summary.md) for disk estimates, synchronous summaries and asynchronous receipts. Standalone raw files follow mounted paths. Keep each attempt's input and manifest together.

## Reconcile one chunk

Use the same PowerShell session as [the export](export-summary.md). For a restart restore `$attempt.inputFile` and `$attempt.manifest` from that attempt. If the manifest failed, substitute retained stdout items, individual failure receipts from stderr or saved job pages for `$rows`. Check for conflicting evidence first.

```powershell
$requested = @(Get-Content -LiteralPath $attempt.inputFile -Encoding utf8)
$rows = @(Get-Content -LiteralPath $attempt.manifest -Encoding utf8 -ErrorAction Stop |
    ForEach-Object { ConvertFrom-Json -InputObject $_ -ErrorAction Stop })
if ($rows.Count -gt $requested.Count) { throw 'Extra receipts' }
$review = for ($i = 0; $i -lt $requested.Count; $i++) {
    $id = $requested[$i]
    $row = if ($i -lt $rows.Count) { $rows[$i] }
    $action = 'verify'
    if ($row) {
        if ($row.id -cne $id) { throw "Unexpected ID at $i" }
        if ($row.written -eq $true -and $row.path -and $null -ne $row.bytes) {
            $members = if ($row.artifacts) { $row.artifacts } else { $row }
            $action = 'keep'
            foreach ($member in $members) {
                if (!$member.path) { $action = 'verify'; break }
                $file = Get-Item -LiteralPath $member.path -ErrorAction SilentlyContinue
                if ($null -eq $member.bytes -or !$file -or $file.PSIsContainer -or $file.Length -ne $member.bytes) {
                    $action = 'verify'
                }
            }
        } elseif ($row.written -eq $false -and $row.code) { $action = 'failed' }
    }
    [pscustomobject]@{ id = $id; action = $action; code = $row.code }
}
$review | Group-Object action, code | Select-Object Name, Count
```

Use unique IDs and ordered, unfiltered receipts. Align sparse evidence by exact ID first. Check every member including the primary when `artifacts` is present. Compare verified counts and distinct path sizes with the summary. Exit 6 can reflect a partial mount even when every file succeeded. Report unavailable sources that might hide newer versions.

Keep verified successes across attempts. Investigate missing rows, mismatched sizes, published fragments, duplicate IDs and conflicting destinations before requeueing. A canceled job may have a successful prefix, a `canceled` row and an unattempted tail. After confirming the job stopped and checking outputs, select only corrected failures or confirmed unstarted IDs. Hold uncertain writes. For example, after resolving an occupied destination:

```powershell
$retry = @($review | Where-Object { $_.action -eq 'failed' -and $_.code -eq 'output_exists' } |
    Select-Object -ExpandProperty id)
if ($retry.Count) {
    $attempt = New-Chunk $retry
    $chunk = $attempt.options
}
```

Only if `$retry.Count` is positive, check the selection against prior successes, run `$sync = Invoke-Cue @chunk --summary` and reconcile the new attempt. Keep unresolved IDs and diagnostics with the attempt. See [Recovery](recovery.md) for other errors and expired jobs.

## Path checks

Read successful files by their returned absolute paths using a long-path-capable reader. If a reader cannot open a file, check that exact path and the reported byte count before treating it as missing. Avoid reconstructing paths or counting files by walking the output tree.

## Strict mode

Use `--strict` to require a complete mount and validate selections before writing. Runtime failures can leave published files. Positional duplicates and conflicting destinations reject the request. In a default ID manifest only the first occurrence attempts publication, even with overwrite. Later duplicates have individual failure receipts. Strict mode rejects duplicate manifests before publication.

## Terrain

For [terrain exports and previews](terrain.md), join each actor receipt to its placements and check adjacent edges.
