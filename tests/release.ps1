# Exercise release decisions offline, including retries after a partial upload.
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot\..\scripts\release.ps1"

function Expect-Rejection($pattern, $action) {
    try { & $action } catch {
        if ($_.Exception.Message -match $pattern) { return }
        throw
    }
    throw "Expected rejection: $pattern"
}

foreach ($invalid in '1.0.0','v1.0','v01.0.0','v1.0.0-beta','v1.0.0/other') {
    Expect-Rejection 'stable' { Assert-ReleaseTag $invalid 'v0.2.6' }
}
Expect-Rejection 'newer' { Assert-ReleaseTag 'v0.2.6' 'v0.2.6' }
Expect-Rejection 'newer' { Assert-ReleaseTag 'v0.2.5' 'v0.2.6' }
Assert-ReleaseTag 'v0.2.10' 'v0.2.9'
Write-Host 'PASS version ordering and validation'

$assets = @{ 'a.zip' = 'sha256:abc'; 'b.zip' = 'sha256:def' }
$draft = @{ draft = $true; target_commitish = 'main-sha'; assets = @() }
if (@(Get-PendingAsset $draft 'main-sha' $assets).Count -ne 2) { throw 'Expected both assets' }
$draft.assets = @(@{ name = 'a.zip'; digest = 'sha256:abc'; state = 'uploaded' })
if ((Get-PendingAsset $draft 'main-sha' $assets) -cne 'b.zip') { throw 'Resume only missing assets' }
Expect-Rejection 'commit' { Get-PendingAsset $draft 'other-sha' $assets }
$draft.assets += @{ name = 'b.zip'; digest = 'sha256:def'; state = 'uploaded' }
if (@(Get-PendingAsset $draft 'main-sha' $assets).Count) { throw 'All assets already present' }
$draft.assets[0].digest = 'sha256:changed'
Expect-Rejection 'asset' { Get-PendingAsset $draft 'main-sha' $assets }
$draft.draft = $false
Expect-Rejection 'published' { Get-PendingAsset $draft 'main-sha' $assets }
Write-Host 'PASS interrupted upload, verified resume and immutable releases'

$sample = New-TemporaryFile
try {
    'sample' | Set-Content -LiteralPath $sample.FullName
    $hash = (Get-FileHash -LiteralPath $sample.FullName).Hash
    if ((Get-VerifiedDigest $sample.FullName $hash) -cne "sha256:$($hash.ToLowerInvariant())") { throw 'Digest format' }
    'damaged' | Set-Content -LiteralPath $sample.FullName
    Expect-Rejection 'checksum' { Get-VerifiedDigest $sample.FullName $hash }
} finally {
    Remove-Item -LiteralPath $sample.FullName
}
Write-Host 'PASS corruption detection'

$library = @{
    id = 'SixLabors.ImageSharp'
    resolvedVersion = '3.1.12'
    vulnerabilities = @(@{ advisoryurl = 'https://github.com/advisories/GHSA-j3p4-wp97-rph4'; severity = 'High' })
}
$audit = @{ projects = @(@{ frameworks = @(@{ transitivePackages = @($library) }) }) }
if ((Get-DependencyWarnings $audit) -notmatch 'GHSA-j3p4-wp97-rph4') { throw 'Advisory missing from notes' }
$library.vulnerabilities[0].advisoryurl = 'https://example.org/new'
Expect-Rejection 'new advisory' { Get-DependencyWarnings $audit }
Write-Host 'PASS reviewed and new dependency alerts'

# GitHub may clear a run's pull_requests array when the PR is merged.
& {
    $head = @{ sha = 'approved'; ref = 'develop'; repo = @{ full_name = 'org/project' } }
    $run = @{ id = 17; head_sha = $head.sha; head_branch = $head.ref; head_repository = $head.repo; pull_requests = @() }
    $tree = git rev-parse 'HEAD^{tree}'
    function gh {
        switch -Wildcard ($args[1]) {
            '*/pulls' {
                @{ number = 7; base = @{ ref = 'main' }; merged_at = 'now'; merge_commit_sha = $env:GITHUB_SHA; head = $head } | ConvertTo-Json -Depth 5
            }
            '*/integration.yml/runs?*' { @{ workflow_runs = @($run) } | ConvertTo-Json -Depth 5 }
            '*/17/artifacts' { @{ artifacts = @(@{ name = "regression-$tree"; expired = $false }) } | ConvertTo-Json -Depth 5 }
            default { throw "Unexpected request $args" }
        }
    }
    if (!(Test-IntegrationRegression)) { throw 'Expected verified regression evidence' }
    $run.head_repository = @{ full_name = 'other/project' }
    Expect-Rejection 'No successful' { Test-IntegrationRegression }
}
Write-Host 'PASS merged PR with an empty run association and mismatched repository'
