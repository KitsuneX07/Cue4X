$ErrorActionPreference = 'Stop'
function Test-Scope([string[]]$Files, [bool]$Regression, [bool]$Package) {
    $scope = & "$PSScriptRoot\..\scripts\integration-scope.ps1" -Files $Files
    if ($scope.Regression -ne $Regression -or $scope.Package -ne $Package) {
        throw "Unexpected scope for $Files"
    }
}

Test-Scope @('README.md', 'docs/cli.md') $false $false
Test-Scope @('skills/cue4x/SKILL.md') $false $true
Test-Scope @('install.ps1', 'tests/install.ps1') $false $true
Test-Scope @('src/Cue4X.Core/GameMount.cs') $true $false
Test-Scope @('scripts/release.ps1', 'scripts/find-regression.ps1', 'tests/release.ps1') $true $false
Test-Scope @('scripts/release.ps1', 'tests/install.ps1') $true $true
Test-Scope @('external/CUE4Parse') $true $true
Test-Scope @('src/Cue4X.Cli/Program.cs', 'package.ps1') $true $true
Test-Scope @('.github/workflows/integration.yml') $true $true
Test-Scope @('unclassified') $true $true
Write-Output 'Integration scope checks passed'
