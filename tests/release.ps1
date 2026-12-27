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

# The release list can stay empty after GitHub accepts the draft.
& {
    $ref, $sha = $env:GITHUB_REF, $env:GITHUB_SHA
    $dir = [IO.Directory]::CreateTempSubdirectory('cue4x-release-')
    $server = @{ creates = 0; assets = @(); delays = @(); failures = 2; stale = $true }
    $upload = "https://uploads.github.com/repos/$env:GITHUB_REPOSITORY/releases/42/assets"
    function Start-Sleep([int]$Seconds) { $server.delays += $Seconds }
    function gh {
        if ($args[0] -ne 'api') { throw "Unexpected command $args" }
        switch -Wildcard ($args[1]) {
            '*/releases/latest' { 'v0.2.6' }
            '*/commits/main' { 'main-sha' }
            '*/matching-refs/tags/v0.3.0' {}
            '*/releases' {
                if ($args -contains 'POST') {
                    if ($args -notcontains 'draft=true' -or $args -notcontains 'tag_name=v0.3.0' -or
                        $args -notcontains 'target_commitish=main-sha' -or $args -notcontains 'generate_release_notes=true' -or
                        $args -notcontains "body=@$($dir.FullName)/notes.md") { throw 'Wrong draft parameters' }
                    $server.creates++
                    '42'
                } elseif ($server.existing) { '42' }
            }
            '*/releases/42' {
                if ($server.failures-- -gt 0) { throw 'Draft temporarily unavailable' }
                $visible = $server.assets
                if ($server.stale -and $visible.Count -eq 4) {
                    $visible = $visible[0..1]
                    $server.stale = $false
                }
                @{ tag_name = 'v0.3.0'; draft = $true; target_commitish = 'main-sha'
                   upload_url = $upload + '{?name,label}'; assets = $visible } | ConvertTo-Json
            }
            'https://uploads.github.com/*' {
                $file = $args[1 + $args.IndexOf('--input')]
                $name = Split-Path -Leaf $file
                if ($args[1] -cne "${upload}?name=$name" -or $args -notcontains 'POST') { throw 'Wrong upload target' }
                if ($name -like '*.zip' -and $args -notcontains 'Content-Type: application/zip') { throw 'Wrong ZIP media type' }
                $server.assets += @{ name = $name; state = 'uploaded'; digest = "sha256:$((Get-FileHash $file).Hash.ToLowerInvariant())" }
            }
            '--method' {
                if ($args[2] -ne 'PATCH' -or $args[3] -notlike '*/releases/42' -or $server.assets.Count -ne 4) {
                    throw 'Wrong publication target or incomplete upload'
                }
                $server.published = $true
            }
            default { throw "Unexpected request $args" }
        }
    }
    try {
        $env:GITHUB_REF = 'refs/heads/main'
        $env:GITHUB_SHA = 'main-sha'
        foreach ($name in 'cue4x-installer.zip','cue4x-win-x64.zip') {
            $file = Join-Path $dir.FullName $name
            $name | Set-Content -LiteralPath $file
            (Get-FileHash $file).Hash | Set-Content -LiteralPath "$file.sha256"
        }
        Publish-Cue4X 'v0.3.0' $dir.FullName
        if ($server.creates -ne 1 -or !$server.published) { throw 'Expected one draft and successful publication' }
        if ($server.delays -join ',' -ne '1,2,1') { throw 'Expected backoff on temporary read failures and stale assets' }
        $server = @{ existing = $true; assets = $server.assets[0..1]; failures = 0 }
        Publish-Cue4X 'v0.3.0' $dir.FullName
        if ($server.creates -or !$server.published) { throw 'Expected resume on the existing draft' }
        $server = @{ existing = $true; creates = 0; delays = @(); failures = 5 }
        Expect-Rejection 'temporarily unavailable' { Publish-Cue4X 'v0.3.0' $dir.FullName }
        if ($server.creates -or $server.published -or $server.delays -join ',' -ne '1,2,4') {
            throw 'Expected bounded reads and no writes for an unavailable draft'
        }
    } finally {
        $env:GITHUB_REF, $env:GITHUB_SHA = $ref, $sha
        $dir.GetFiles() | Remove-Item
        $dir.Delete()
    }
}
Write-Host 'PASS draft ID, bounded read retries, delayed assets and resumed publication'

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
