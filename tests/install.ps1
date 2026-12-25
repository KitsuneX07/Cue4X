# Run in a fresh powershell.exe process after packaging 0.1.0 and 0.2.0.
$ErrorActionPreference = 'Stop'
$checkout = Split-Path $PSScriptRoot
$sandbox = Join-Path $env:TEMP "Cue4X test $([guid]::NewGuid())"
New-Item -ItemType Directory $sandbox | Out-Null
$env:LOCALAPPDATA = $sandbox
$env:CUE4X_CONFIG_HOME = "$sandbox\config"
$env:PATH = "$env:SystemRoot\System32;$env:SystemRoot"
$env:DOTNET_ROOT = "$sandbox\absent"
$bin = "$sandbox\Cue4X\bin"
$exe = "$bin\cue4x.exe"
$corrupt = $false

function Invoke-RestMethod($Uri) {
    if ($Uri -ne 'https://api.github.com/repos/KitsuneX07/Cue4X/releases/latest') { throw $Uri }
    @{tag_name='v0.2.0'}
}
function Invoke-WebRequest($Uri, [switch]$UseBasicParsing, $OutFile) {
    if ($Uri -notmatch '^https://github.com/KitsuneX07/Cue4X/releases/download/v(0\.[12]\.0)/(cue4x-win-x64\.zip(?:\.sha256)?)$') { throw $Uri }
    Copy-Item "$checkout\artifacts\$($Matches[1])\$($Matches[2])" $OutFile
    if ($corrupt -and $OutFile.EndsWith('.sha256')) { Set-Content $OutFile 'bad' }
}

function Check($condition, $label) {
    if (!$condition) { throw $label }
    Write-Host "PASS $label"
}

Write-Host $sandbox
& "$checkout\install.ps1" -Version 0.1.0
$env:PATH = "$bin;$env:PATH"
Check ((cue4x --version) -eq 'cue4x 0.1.0') 'PATH'
$profileFile = "$sandbox\demo.json"
Copy-Item "$checkout\tests\Cue4X.Tests\Fixtures\raw" "$sandbox\data" -Recurse
'{"game":"GAME_UE4_27","root":"data"}' | Set-Content $profileFile -Encoding ascii
$info = cue4x info --profile $profileFile | ConvertFrom-Json
Check ($LASTEXITCODE -eq 0 -and $info.mounted -eq 2) 'Pak pair'
& "$checkout\install.ps1" -Version 0.1.0
$corrupt = $true
try { & "$checkout\install.ps1" } catch { if ($_ -notmatch 'SHA256 mismatch') { throw } }
Check ((cue4x daemon status | ConvertFrom-Json).running) 'daemon preserved after checksum failure'
$corrupt = $false
# Inject a busy queue and then a failure only after the directory switch.
function ConvertFrom-Json {
    process {
        if ($busy -and $_ -match '"items":') { return @{items=@(@{state='running'})} }
        if ($failSwitch -and (Get-Content "$bin\.cue4x-install" -Raw) -like '0.2.0 *') { throw 'Switch failed' }
        $_ | Microsoft.PowerShell.Utility\ConvertFrom-Json
    }
}
$busy = $true
try { & "$checkout\install.ps1" } catch { if ($_ -notmatch 'Wait for active jobs') { throw } }
Check ((cue4x daemon status | ConvertFrom-Json).running) 'active job guard'
$busy = $false
$failSwitch = $true
try { & "$checkout\install.ps1" } catch { if ($_ -notmatch 'Switch failed') { throw } }
$failSwitch = $false
Check ((cue4x --version) -eq 'cue4x 0.1.0') 'rollback'
cue4x info --profile $profileFile | Out-Null
Check ((cue4x daemon status | ConvertFrom-Json).running) 'old daemon restarted by info'
'keep' | Set-Content "$bin\user.txt"
'keep' | Set-Content "$sandbox\Cue4X\cache.txt"
& "$checkout\install.ps1"
Check ((cue4x --version) -eq 'cue4x 0.2.0') 'latest'
Check (!(cue4x daemon status | ConvertFrom-Json).running) 'daemon released'
Check ((Get-Content "$sandbox\Cue4X\backup-*\user.txt") -eq 'keep' -and
    (Get-Content "$sandbox\Cue4X\cache.txt") -eq 'keep' -and
    (Test-Path $profileFile)) 'preserved files'
Check ((cue4x info --profile $profileFile --no-daemon | ConvertFrom-Json).mounted -eq 2) 'independent mount'
