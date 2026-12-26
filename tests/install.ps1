# Run in a fresh powershell.exe process with the baseline and candidate bundles.
param([Alias('Candidate')][ValidatePattern('^\d+\.\d+\.\d+$')][string]$CandidateVersion = '0.2.0')
$ErrorActionPreference = 'Stop'
$checkout = Split-Path $PSScriptRoot
$sandbox = Join-Path ([IO.Path]::GetFullPath($env:TEMP)) "Cue4X test $([guid]::NewGuid())"
New-Item -ItemType Directory $sandbox | Out-Null
$env:LOCALAPPDATA = $sandbox
$env:USERPROFILE = $sandbox
$env:CUE4X_CONFIG_HOME = "$sandbox\config"
$env:PATH = "$env:SystemRoot\System32;$env:SystemRoot"
$env:DOTNET_ROOT = "$sandbox\absent"
$bin = "$sandbox\Cue4X\bin"
$exe = "$bin\cue4x.exe"
$corrupt = $false

function Invoke-WebRequest($Uri, [switch]$UseBasicParsing, $OutFile) {
    if ($Uri -notmatch '^https://github.com/KitsuneX07/Cue4X/releases/download/v(\d+\.\d+\.\d+)/(cue4x-win-x64\.zip(?:\.sha256)?)$' -or
        $Matches[1] -notin '0.1.0',$CandidateVersion) { throw $Uri }
    Copy-Item "$checkout\artifacts\$($Matches[1])\$($Matches[2])" $OutFile
    if ($corrupt -and $OutFile.EndsWith('.sha256')) { Set-Content $OutFile 'bad' }
}

function Check($condition, $label) {
    if (!$condition) { throw $label }
    Write-Host "PASS $label"
}

Write-Host $sandbox
foreach ($version in '0.1.0',$CandidateVersion) {
    $zip = "$checkout\artifacts\$version\cue4x-installer.zip"
    Check ((Get-FileHash -LiteralPath $zip).Hash -eq (Get-Content -LiteralPath "$zip.sha256" -Raw).Trim()) "installer checksum $version"
    Expand-Archive -LiteralPath $zip -DestinationPath "$sandbox\$version"
}
$first = "$sandbox\0.1.0\install.ps1"
$next = "$sandbox\$CandidateVersion\install.ps1"
try { & $first -Version $CandidateVersion -WithSkill; throw 'Accepted a different version' }
catch { if ($_ -notmatch 'Installer version mismatch') { throw } }
Check (!(Test-Path $bin)) 'mismatch rejected before installation'
& $first -WithSkill
$homeDir = "$sandbox\Cue4X"
$uninstall = "$homeDir\uninstall.ps1"
$skill = "$sandbox\.agents\skills\cue4x"
Check ((Test-Path -LiteralPath $uninstall) -and (Test-Path -LiteralPath "$skill\SKILL.md")) 'offline uninstall and user skill'
Check ((Get-Content -LiteralPath "$skill\.cue4x-version") -eq '0.1.0') 'skill revision'
Check ((Test-Path "$skill\references\maintenance.md") -and (Test-Path "$skill\references\filesystem.md")) 'installed references'
'user content' | Set-Content -LiteralPath "$skill\local.txt"
try { & $next -Version $CandidateVersion -WithSkill; throw 'Accepted modified skill' }
catch { if ($_ -notmatch 'locally modified skill') { throw } }
Check ((Get-Content -LiteralPath "$skill\local.txt") -eq 'user content') 'skill changes preserved'
Remove-Item -LiteralPath "$skill\local.txt"
$env:PATH = "$bin;$env:PATH"
Check ((cue4x --version) -eq 'cue4x 0.1.0') 'PATH'
$profileFile = "$sandbox\demo.json"
Copy-Item "$checkout\tests\Cue4X.Tests\Fixtures\raw" "$sandbox\data" -Recurse
'{"game":"GAME_UE4_27","root":"data"}' | Set-Content $profileFile -Encoding ascii
$info = cue4x info --profile $profileFile | ConvertFrom-Json
Check ($LASTEXITCODE -eq 0 -and $info.mounted -eq 2) 'Pak pair'
& $first -Version 0.1.0
$corrupt = $true
try { & $next } catch { if ($_ -notmatch 'SHA256 mismatch') { throw } }
Check ((cue4x daemon status | ConvertFrom-Json).running) 'daemon preserved after checksum failure'
$corrupt = $false
# Inject a busy queue and then a failure only after the directory switch.
function ConvertFrom-Json {
    process {
        if ($busy -and $_ -match '"items":') { return @{items=@(@{state='running'})} }
        if ($failSwitch -and (Get-Content "$bin\.cue4x-install" -Raw) -like "$CandidateVersion *") { throw 'Switch failed' }
        $_ | Microsoft.PowerShell.Utility\ConvertFrom-Json
    }
}
$busy = $true
try { & $next } catch { if ($_ -notmatch 'Wait for active jobs') { throw } }
Check ((cue4x daemon status | ConvertFrom-Json).running) 'active job guard'
$busy = $false
$failSwitch = $true
try { & $next -Version $CandidateVersion -WithSkill } catch { if ($_ -notmatch 'Switch failed') { throw } }
$failSwitch = $false
Check ((cue4x --version) -eq 'cue4x 0.1.0') 'rollback'
Check ((Get-Content -LiteralPath "$skill\.cue4x-version") -eq '0.1.0') 'rollback keeps matching skill'
cue4x info --profile $profileFile | Out-Null
Check ((cue4x daemon status | ConvertFrom-Json).running) 'old daemon restarted by info'
'keep' | Set-Content "$bin\user.txt"
'keep' | Set-Content "$sandbox\Cue4X\cache.txt"
$older = "$homeDir\backups\backup-0.0.1-$([guid]::NewGuid().ToString('N'))"
New-Item -ItemType Directory -Path $older | Out-Null
'old' | Set-Content -LiteralPath "$older\old.txt"
'old.txt' | Set-Content -LiteralPath "$older\.cue4x-files"
& $next -Version $CandidateVersion -WithSkill
Check (!(Test-Path -LiteralPath $older) -and @(Get-ChildItem "$homeDir\backups" -Directory).Count -eq 1) 'one prior version'
Check ((cue4x --version) -eq "cue4x $CandidateVersion") 'latest'
Check (!(cue4x daemon status | ConvertFrom-Json).running) 'daemon released'
Check ((Get-Content "$sandbox\Cue4X\backups\backup-*\user.txt") -eq 'keep' -and
    (Get-Content "$sandbox\Cue4X\cache.txt") -eq 'keep' -and
    (Test-Path $profileFile)) 'preserved files'
Check ((cue4x info --profile $profileFile --no-daemon | ConvertFrom-Json).mounted -eq 2) 'independent mount'
Check ((Get-Content -LiteralPath "$skill\.cue4x-version") -eq $CandidateVersion) 'skill updated with binary'
Check ((Test-Path -LiteralPath "$skill\references\reporting.md") -and
    (Select-String -LiteralPath "$skill\SKILL.md" -SimpleMatch 'references/reporting.md' -Quiet)) 'installed skill links to reporting guidance'
Check (!(Test-Path "$homeDir\install.lock") -and !(Get-ChildItem "$homeDir\temp\install" -Force)) 'installation temp cleaned'
$override = $env:CUE4X_CONFIG_HOME
$env:CUE4X_CONFIG_HOME = $null
$paths = cue4x paths | ConvertFrom-Json
Check ($paths.bin -eq $bin -and $paths.profiles -eq "$homeDir\profiles" -and
    $paths.secrets -eq "$homeDir\secrets" -and $paths.cache -eq "$homeDir\cache") 'default local paths'
Check (!(Test-Path "$homeDir\profiles") -and !(Test-Path "$homeDir\cache")) 'paths is read-only'
$env:CUE4X_CONFIG_HOME = $override
cue4x profile create demo --from $profileFile | Out-Null
# Raw fixtures have no import tables. PowerShell 5 treats redirected native stderr as an error.
try {
    $ErrorActionPreference = 'Continue'
    $result = cue4x index build --profile demo 2> "$sandbox\index.stderr"
    $indexExit = $LASTEXITCODE
} finally { $ErrorActionPreference = 'Stop' }
Check ($indexExit -eq 6 -and ($result | ConvertFrom-Json).partial -and
    (Select-String -LiteralPath "$sandbox\index.stderr" -Pattern 'partial' -Quiet)) 'index result usable'
$data = "$env:CUE4X_CONFIG_HOME\Cue4X"
Check ((Get-ChildItem "$data\cache\indexes\*.refs").Length -gt 0) 'generated index'
$secret = "$data\secrets\$('A' * 64).dpapi"
New-Item -ItemType Directory "$data\secrets" | Out-Null
'secret sentinel' | Set-Content -LiteralPath $secret
'keep' | Set-Content -LiteralPath "$bin\personal.txt"
& $uninstall
Check (!(Test-Path $exe) -and !(Test-Path $uninstall) -and !(Test-Path "$data\cache\indexes\*.refs")) 'uninstall managed files'
Check ((Test-Path "$data\profiles\demo.json") -and (Test-Path $secret) -and (Test-Path "$skill\SKILL.md")) 'default retains data and independent skill'
Check ((Test-Path "$bin\personal.txt") -and (Test-Path "$homeDir\cache.txt") -and (Test-Path $profileFile)) 'preserve user files'
Move-Item -LiteralPath "$bin\personal.txt" -Destination "$sandbox\personal.txt"
[IO.Directory]::Delete($bin)
& $next -Version $CandidateVersion -SkillsDirectory "$sandbox\another host\skills"
Check ((Test-Path "$sandbox\another host\skills\cue4x\SKILL.md") -and (Test-Path "$skill\SKILL.md")) 'explicit skill directory'
& $uninstall -Purge
Check (!(Test-Path "$data\profiles\demo.json") -and !(Test-Path $secret) -and (Test-Path $profileFile) -and
    (Test-Path "$sandbox\data\Raw.pak") -and (Test-Path "$skill\SKILL.md")) 'purge preserves external files'
