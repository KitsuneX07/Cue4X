# Shared by the read-only rehearsal and the publishing job.
function Assert-ReleaseTag([string]$Tag, [string]$Latest) {
    $stable = '^v(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)$'
    if ($Tag -cnotmatch $stable -or $Latest -cnotmatch $stable) { throw 'Expected a stable vX.Y.Z tag' }
    if ([version]$Tag.Substring(1) -le [version]$Latest.Substring(1)) { throw "Choose a version newer than $Latest" }
}

function Get-PendingAsset($Release, [string]$Commit, $Digests) {
    if (!$Release.draft) { throw 'Version already published' }
    if ($Release.target_commitish -cne $Commit) { throw 'Draft targets a different commit' }
    foreach ($asset in $Release.assets) {
        if ($asset.state -ne 'uploaded' -or !$asset.digest -or $asset.digest -cne $Digests[$asset.name]) {
            throw "Unexpected or damaged asset $($asset.name). Inspect the draft before retrying."
        }
    }
    foreach ($name in $Digests.Keys) {
        if ($name -cnotin $Release.assets.name) { $name }
    }
}

function Get-VerifiedDigest([string]$Path, [string]$Expected) {
    $hash = (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash
    if ($hash -ne $Expected) { throw "Invalid checksum for $Path" }
    "sha256:$($hash.ToLowerInvariant())"
}

function Get-ReleaseDigests([string]$Directory) {
    $digests = @{}
    foreach ($name in 'cue4x-installer.zip','cue4x-win-x64.zip') {
        $file = Join-Path $Directory $name
        $digests[$name] = Get-VerifiedDigest $file (Get-Content -LiteralPath "$file.sha256" -Raw).Trim()
        $digests["$name.sha256"] = 'sha256:' + (Get-FileHash -LiteralPath "$file.sha256").Hash.ToLowerInvariant()
    }
    $digests
}

function Assert-ReleaseSource([string]$Tag) {
    $repo = "repos/$env:GITHUB_REPOSITORY"
    $latest = gh api "$repo/releases/latest" --jq .tag_name
    Assert-ReleaseTag $Tag $latest
    if ($env:GITHUB_REF -cne 'refs/heads/main' -or
        (gh api "$repo/commits/main" --jq .sha) -cne $env:GITHUB_SHA) {
        throw 'Release requires the current main commit'
    }
    $refs = gh api "$repo/git/matching-refs/tags/$Tag" --jq '.[].ref'
    if ("refs/tags/$Tag" -cin $refs) { throw 'Version tag already exists' }
}

function Test-IntegrationRegression {
    $repo = "repos/$env:GITHUB_REPOSITORY"
    $pulls = gh api "$repo/commits/$env:GITHUB_SHA/pulls" | ConvertFrom-Json
    $pr = $pulls | Where-Object { $_.base.ref -eq 'main' -and $_.merged_at -and $_.merge_commit_sha -eq $env:GITHUB_SHA } | Select-Object -First 1
    if (!$pr) { throw 'Missing integration PR for main' }
    $runs = gh api "$repo/actions/workflows/integration.yml/runs?event=pull_request&head_sha=$($pr.head.sha)&status=success" | ConvertFrom-Json
    # After merge GitHub can return an empty PR list for the original check.
    $run = $runs.workflow_runs | Where-Object {
        $_.head_sha -ceq $pr.head.sha -and $_.head_branch -ceq $pr.head.ref -and
        $_.head_repository.full_name -ceq $pr.head.repo.full_name -and
        (!$_.pull_requests -or $pr.number -in $_.pull_requests.number)
    } | Select-Object -First 1
    if (!$run) { throw 'No successful integration check for this PR' }

    # Reuse only the test result. Never execute anything downloaded from a PR.
    $tree = git rev-parse 'HEAD^{tree}'
    $results = gh api "$repo/actions/runs/$($run.id)/artifacts" | ConvertFrom-Json
    $proof = $results.artifacts | Where-Object { !$_.expired -and $_.name -ceq "regression-$tree" }
    Write-Host "Verified integration $($run.html_url), source tree $tree, reusable regression: $([bool]$proof)"
    return [bool]$proof
}

function Get-DependencyWarnings($Audit) {
    if (!$Audit.projects -or $Audit.problems) { throw 'NuGet audit incomplete' }
    $reviewed = @(
        'GHSA-gwg2-r3hj-4w44','GHSA-wmxv-xphr-5c9g','GHSA-j3p4-wp97-rph4',
        'GHSA-j9gm-c75j-xc9q','GHSA-jjfr-hcj7-qf5w','GHSA-v76p-62qx-wwq2'
    )
    foreach ($framework in $Audit.projects.frameworks) {
        foreach ($package in @($framework.topLevelPackages) + @($framework.transitivePackages)) {
            foreach ($warning in $package.vulnerabilities) {
                $id = $warning.advisoryurl.Split('/')[-1]
                if ($package.id -ne 'SixLabors.ImageSharp' -or $package.resolvedVersion -ne '3.1.12' -or $id -notin $reviewed) {
                    throw "Review new advisory $id for $($package.id) $($package.resolvedVersion) before publishing"
                }
                "- $($package.id) $($package.resolvedVersion) ($($warning.severity)) [$id]($($warning.advisoryurl))"
            }
        }
    }
}

function Get-ReleaseDraft([string]$Endpoint, [string]$Tag, $ExpectedAssets) {
    # Repeat reads only. A failed write may already have reached GitHub.
    foreach ($delay in 0, 1, 2, 4) {
        if ($delay) { Start-Sleep -Seconds $delay }
        try { $response = gh api $Endpoint }
        catch {
            if ($delay -eq 4) { throw }
            continue
        }
        $draft = $response | ConvertFrom-Json
        if ($draft.tag_name -cne $Tag) { throw 'Draft targets a different tag' }
        if ($ExpectedAssets -and (Get-PendingAsset $draft $env:GITHUB_SHA $ExpectedAssets)) { continue }
        return $draft
    }
    throw 'Incomplete upload'
}

function Publish-Cue4X([string]$Tag, [string]$Directory) {
    $repo = "repos/$env:GITHUB_REPOSITORY"
    Assert-ReleaseSource $Tag
    $digests = Get-ReleaseDigests $Directory
    $id = gh api "$repo/releases" --paginate --jq ".[] | select(.tag_name == `"$Tag`") | .id"
    if (!$id) {
        # The new draft may not appear in the release list yet.
        $id = gh api "$repo/releases" --method POST -F draft=true -f "tag_name=$Tag" -f "target_commitish=$env:GITHUB_SHA" `
            -f "name=Cue4X $Tag for Windows x64" -F generate_release_notes=true -F "body=@$Directory/notes.md" --jq .id
    }
    if ($id -isnot [string] -or $id -notmatch '^[1-9][0-9]*$') { throw 'Cannot verify draft' }
    $endpoint = "$repo/releases/$id"
    $draft = Get-ReleaseDraft $endpoint $Tag
    $uploadUrl = $draft.upload_url.Split('{')[0]
    if ($uploadUrl -cne "https://uploads.github.com/$endpoint/assets") { throw 'Unexpected draft upload URL' }
    foreach ($name in Get-PendingAsset $draft $env:GITHUB_SHA $digests) {
        $type = if ($name.EndsWith('.zip')) { 'application/zip' } else { 'application/octet-stream' }
        gh api "${uploadUrl}?name=$name" --method POST -H "Content-Type: $type" --input "$Directory/$name" --silent
    }
    $null = Get-ReleaseDraft $endpoint $Tag $digests
    Assert-ReleaseSource $Tag
    gh api --method PATCH $endpoint -F draft=false -f make_latest=true --jq .html_url
}

function Test-PublicRelease([string]$Tag, [string]$Directory) {
    $repo = $env:GITHUB_REPOSITORY
    $latest = Invoke-RestMethod "https://api.github.com/repos/$repo/releases/latest"
    if ($latest.tag_name -cne $Tag) { throw 'Latest release mismatch' }
    $ref = Invoke-RestMethod "https://api.github.com/repos/$repo/git/ref/tags/$Tag"
    if ($ref.object.sha -cne $env:GITHUB_SHA) { throw 'Tag commit mismatch' }
    $digests = Get-ReleaseDigests $Directory
    foreach ($name in $digests.Keys) {
        $output = Join-Path $env:RUNNER_TEMP $name
        Invoke-WebRequest "https://github.com/$repo/releases/download/$Tag/$name" -OutFile $output
        Get-VerifiedDigest $output $digests[$name].Substring(7)
    }
}
