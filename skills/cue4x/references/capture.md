# Capture one job in PowerShell 7

Set `$exe` to the absolute executable path and `CUE4X_PROFILE` to the checked profile. Run each job in its own session. For small JSON pages drain both streams concurrently in memory. Keep the raw response private if parsing fails. Treat an empty body as missing evidence.

```powershell
function Invoke-Cue {
    $start = [Diagnostics.ProcessStartInfo]::new($exe)
    $start.WorkingDirectory = $PWD.Path
    $start.UseShellExecute = $false
    $start.RedirectStandardOutput = $start.RedirectStandardError = $true
    $start.StandardOutputEncoding = $start.StandardErrorEncoding = [Text.Encoding]::UTF8
    foreach ($arg in $args) { $start.ArgumentList.Add($arg) }
    $process = [Diagnostics.Process]::Start($start)
    try {
        $outTask = $process.StandardOutput.ReadToEndAsync()
        $errTask = $process.StandardError.ReadToEndAsync()
        $process.WaitForExit()
        $code = $process.ExitCode
        $raw = $outTask.Result
        $diagnostics = $errTask.Result
    } finally {
        $process.Dispose()
    }
    $errors = @(foreach ($line in ($diagnostics -split '\r?\n')) {
        if ($line.Trim()) { ConvertFrom-Json -InputObject $line -ErrorAction Stop }
    })
    $data = if ($raw.Trim()) { ConvertFrom-Json -InputObject $raw -Depth 1024 -ErrorAction Stop }
    [pscustomobject]@{ code = $code; data = $data; errors = $errors }
}
```

Check `.code`, `.errors` and any partial data on each call. For a synthetic Shield match:

```powershell
$hit = Invoke-Cue search Shield --scan properties --property Score --value 51
if ($hit.code -eq 0 -and $hit.data.items.Count) {
    $row = $hit.data.items[0]
    $detail = Invoke-Cue inspect $row.id --at $row.at
}
```

## Collect file IDs

Check that the system temp root is private and outside game data. Create one directory per job. Plain search supports `--fields id`. Check `cue4x schema search` for allowed projections. Use a separate query for `--group`.

```powershell
$work = (New-Item -ItemType Directory -Path (Join-Path ([IO.Path]::GetTempPath()) ([guid]::NewGuid())) -ErrorAction Stop).FullName
$list = Join-Path $work ids.txt
$ids = [Collections.Generic.List[string]]::new()
$cursor = $null
do {
    $query = @('search', '--kind', 'file', '--ext', 'db', '--fields', 'id', '--limit', '100')
    if ($cursor) { $query += @('--cursor', $cursor) }
    $page = Invoke-Cue @query
    if ($page.code -ne 0) { $page.errors }
    if ($page.code -notin 0, 6 -or !$page.data) { throw "Search stopped ($($page.code))" }
    foreach ($row in $page.data.items) { $ids.Add($row.id) }
    $cursor = $page.data.next
} while ($cursor)
if ($ids.Count) { Set-Content -LiteralPath $list -Value $ids.ToArray() -Encoding utf8 }
```

Follow `next` even on empty pages. Record partial coverage on exit 6. Split longer lists at both the ID and byte limits from `cue4x inspect --help`. For a nonempty selection, inspect the first bounded group below. Repeat for remaining groups and follow each group's `next` with the same file and filters before reusing it.

```powershell
if ($ids.Count) {
    $groupFile = Join-Path $work group.txt
    $ids | Select-Object -First 100 | Set-Content -LiteralPath $groupFile -Encoding utf8
    if ((Get-Item -LiteralPath $groupFile).Length -gt 4MB) { throw 'Reduce group size' }
    $matchesPage = Invoke-Cue inspect --ids-file $groupFile --find 'target text'
}
```

See [SQLite searches](sqlite.md).

For large output, filtering, audit or restart, redirect to `$work`:

```powershell
$outFile = Join-Path $work stdout.json
$errFile = Join-Path $work stderr.jsonl
& $exe schema export > $outFile 2> $errFile
$code = $LASTEXITCODE
```

Use the same exit-first rule on failure. Read each nonblank stderr line separately. Parse nonempty stdout independently. Reuse these paths serially after checking receipts and preserving any needed evidence. Keep final artifacts, manifests, checkpoints and unresolved diagnostics. Remove only intermediates this job created with `Remove-Item -LiteralPath`, then remove the directory when empty.
