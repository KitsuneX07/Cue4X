# Size, export and reconcile a selection

Start with [PowerShell capture](capture.md) and a reviewed array of unique exact IDs in `$ids`. Check `cue4x export --help`, `cue4x schema export` and `cue4x schema jobs result`. This example uses raw files. Keep the same format and options when measuring conversions.

## Measure a sample

Set `$root` to an approved private output directory outside game data. Choose representative IDs across sizes and types, including the largest expected outputs. The first three below stand for that selection. Each attempt gets its own directory.

```powershell
$ErrorActionPreference = 'Stop'
function New-Chunk([string[]]$selection) {
    if (!$selection.Count -or $selection.Count -gt 10000) { throw 'Check chunk size' }
    $dir = (New-Item -ItemType Directory -Path (Join-Path $root ([guid]::NewGuid()))).FullName
    $inputFile = Join-Path $dir ids.txt
    Set-Content -LiteralPath $inputFile -Value $selection -Encoding utf8
    if ((Get-Item -LiteralPath $inputFile).Length -gt 4MB) { throw 'Split the list' }
    $manifest = Join-Path $dir rows.jsonl
    $options = @('export', '--ids-file', $inputFile, '--format', 'raw',
                 '--output', (Join-Path $dir files), '--manifest', $manifest)
    [pscustomobject]@{ inputFile = $inputFile; manifest = $manifest; options = $options }
}
$sample = @($ids | Select-Object -First 3)
$attempt = New-Chunk $sample
$chunk = $attempt.options
$sync = Invoke-Cue @chunk --summary
$sync.code
$sync.errors
$sync.data
```

[Reconcile this chunk](batches.md#reconcile-one-chunk) before continuing. Compare `succeeded + failed` with input length and `errors` with failed codes. If manifest publication fails, save `$sync.data.items` immediately. Resolve sample failures before estimating.

Count each distinct published path once. Sum `artifacts[].bytes` when populated (includes the primary), otherwise use row `bytes`. Compare with summary `bytes`. For example, 20 samples totaling 160 MiB including companions suggest 8 MiB per ID. For 500 remaining IDs budget about 4,000 MiB plus scratch, manifests, variation and retry space. With 800 MiB available per attempt after reserves, start at 100 IDs or fewer for expensive reruns. Check free space on each volume before every chunk. Retained outputs accumulate. Pause if the remaining files cannot fit.

## Submit one further chunk

After a fully verified sample, set `$remaining = @($ids | Select-Object -Skip $sample.Count)`. Otherwise use the reconciled outstanding selection. Save the remaining order and mount version privately. Choose the measured limit here. Run once per new chunk with work remaining.

```powershell
$selection = @($remaining | Select-Object -First 100)
$attempt = New-Chunk $selection
$chunk = $attempt.options
$submit = Invoke-Cue @chunk --async
if ($submit.code -ne 0 -or !$submit.data.id) { throw 'Inspect $submit and jobs list' }
$job = $submit.data.id
Set-Content -LiteralPath ($attempt.inputFile + ".job") -Value $job
```

## Read that job

Check `Invoke-Cue jobs status $job` for state and errors. Start with an empty cursor. Keep pages in memory while reading. For restart or audit persist each complete response and its input cursor before advancing. On timeout repeat the same ID and cursor. On missing results see [Recovery](recovery.md).

```powershell
$cursor = $null
$receipts = [Collections.Generic.List[object]]::new()
$diagnostics = [Collections.Generic.List[object]]::new()
do {
    $query = @('jobs', 'result', $job, '--wait', '--timeout', '30', '--limit', '20')
    if ($cursor) { $query += @('--cursor', $cursor) }
    $result = Invoke-Cue @query
    if ($result.code) { $diagnostics.Add(@{ cursor = $cursor; code = $result.code; errors = $result.errors }) }
    if (!$result.data -or $null -eq $result.data.items) { break }
    foreach ($item in $result.data.items) { $receipts.Add($item) }
    $cursor = $result.data.resultNext
} while ($cursor)
```

Inspect `$diagnostics` and `$result.data.partial`. Keep pages on partial or canceled exits. For diagnostics only, page `cue4x jobs result "$job" --failed --limit 20` from the beginning with its own `resultNext` and repeat `--failed`. A search job's `resultNext` stays on that job. After exhausting it, pass `next` to the original search with identical filters.

Compare `$receipts` with the manifest and [reconcile every ID](batches.md#reconcile-one-chunk). Save any unmatched evidence. Once accounted for, advance with `$remaining = @($remaining | Select-Object -Skip $selection.Count)` and handle confirmed retries separately.
