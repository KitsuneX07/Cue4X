# Match a successful test step on this PR or an integrated develop ancestor.
param([Parameter(Mandatory)][int]$PullRequest)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$repo = "repos/$env:GITHUB_REPOSITORY"
$recent = gh api "$repo/actions/runs?event=pull_request&status=completed&per_page=20" | ConvertFrom-Json
$history = git rev-list --max-count=100 HEAD
foreach ($run in $recent.workflow_runs) {
    if ($run.path -ne '.github/workflows/integration.yml' -or $run.head_sha -notin $history) { continue }
    if ($PullRequest -notin $run.pull_requests.number) {
        if ($run.head_repository.full_name -cne $env:GITHUB_REPOSITORY -or $run.head_branch -cne 'develop' -or
            $run.head_sha -notin (git rev-list --max-count=100 origin/main)) { continue }
    }

    $files = git diff --name-only --no-renames $run.head_sha HEAD
    $outside = $files | Where-Object {
        $_ -notmatch '^(\.github/(rulesets/|workflows/(integration|release)\.yml$)|docs/|skills/|[^/]+\.md$|(scripts|tests)/(release|find-regression|integration-scope)\.ps1$|tests/install\.ps1$)'
    }
    if ($outside) { continue }
    $commands = git diff -U0 $run.head_sha HEAD -- .github/workflows/integration.yml
    if ($commands -match '^[+-].*(dotnet test|setup-dotnet|actions/windows)') { continue }

    $steps = gh api "$repo/actions/runs/$($run.id)/jobs" --jq '.jobs[].steps[] | select(.conclusion == "success") | .name'
    if ('Full Release regression' -notin $steps) { continue }
    $tree = git rev-parse "$($run.head_sha)^{tree}"
    $reports = gh api "$repo/actions/runs/$($run.id)/artifacts" | ConvertFrom-Json
    if ($reports.artifacts | Where-Object { !$_.expired -and $_.name -eq "regression-$tree" }) {
        return $run.html_url
    }
}
