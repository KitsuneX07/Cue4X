param([Parameter(Mandatory)][AllowEmptyCollection()][string[]]$Files)

# Integration batches run the full suite once if any product code changed.
$regression = $package = $false
foreach ($path in $Files) {
    switch -Regex ($path) {
        '^(INSTALL\.md$|skills/|(package|tests/install)\.ps1$)' { $package = $true; break }
        '^(src/|tests/Cue4X\.Tests/)' { $regression = $true; break }
        '^(scripts|tests)/(release|find-regression|integration-scope)\.ps1$' { $regression = $true; break }
        '^(docs/|\.github/ISSUE_TEMPLATE/|[^/]+\.md$)' { break }
        default { $regression = $package = $true }
    }
}
[pscustomobject]@{ Regression = $regression; Package = $package }
