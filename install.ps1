[CmdletBinding()]
param([string]$Version, [switch]$WithSkill, [string]$SkillsDirectory)

$ErrorActionPreference = 'Stop'
. "$PSScriptRoot\uninstall.ps1"

function Get-Cue4XSkillInventory($path) {
    foreach ($item in Get-ChildItem -LiteralPath $path -Force -Recurse | Sort-Object FullName) {
        if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Unexpected link in skill' }
        if (!$item.PSIsContainer -and $item.FullName -ne "$path\.cue4x-hashes") {
            $relative = $item.FullName.Substring($path.Length + 1)
            "$((Get-FileHash -LiteralPath $item.FullName -Algorithm SHA256).Hash) $relative"
        }
    }
}

function Test-Package($directory) {
    $exe = Join-Path $directory 'cue4x.exe'
    $actual = & $exe --version
    if ($LASTEXITCODE -or $actual -cne "cue4x $Version") { throw 'Unexpected CLI version' }
    & $exe --help | Out-Null
    if ($LASTEXITCODE) { throw 'Help failed' }
    Invoke-Cue4XJson $exe @('schema','search') | Out-Null
}

$repo = 'KitsuneX07/Cue4X'
if ($SkillsDirectory) { $WithSkill = $true }
$versionFile = Join-Path $PSScriptRoot 'version.txt'
if (Test-Path -LiteralPath $versionFile -PathType Leaf) {
    $bundled = (Get-Content -LiteralPath $versionFile -Raw).Trim()
    if ($Version -and $Version -cne $bundled) { throw 'Installer version mismatch' }
    $Version = $bundled
} elseif ($WithSkill) {
    throw 'Download cue4x-installer.zip from a GitHub Release to install the skill'
} elseif (!$PSBoundParameters.ContainsKey('Version')) {
    $release = Invoke-RestMethod "https://api.github.com/repos/$repo/releases/latest"
    $Version = $release.tag_name -creplace '^v',''
}
if ($Version -cnotmatch '^\d+\.\d+\.\d+$') { throw 'Expected a release version like 1.2.3' }
$root = Join-Path $env:LOCALAPPDATA 'Cue4X'
$bin = Join-Path $root 'bin'
$exe = Join-Path $bin 'cue4x.exe'
$marker = Join-Path $bin '.cue4x-install'
$offline = "$root\uninstall.ps1"
foreach ($path in $exe,$marker,$offline,"$root\backups","$root\temp\install","$root\install.lock") {
    Assert-Cue4XPath $path
}
if ($WithSkill) {
    if (!$SkillsDirectory) { $SkillsDirectory = Join-Path $env:USERPROFILE '.agents\skills' }
    Assert-Cue4XPath $SkillsDirectory
    $SkillsDirectory = [IO.Path]::GetFullPath($SkillsDirectory)
    $skill = Join-Path $SkillsDirectory 'cue4x'
    Assert-Cue4XPath $skill
    if (Test-Path -LiteralPath $skill) {
        $inventory = "$skill\.cue4x-hashes"
        Assert-Cue4XPath $inventory
        if (!(Test-Path -LiteralPath $inventory -PathType Leaf) -or
            (Compare-Object ([IO.File]::ReadAllLines($inventory)) @(Get-Cue4XSkillInventory $skill))) {
            throw 'Unmanaged or locally modified skill. Preserve changes before updating.'
        }
    }
}
[IO.Directory]::CreateDirectory($root) | Out-Null
$lock = [IO.FileStream]::new("$root\install.lock", [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::None, 4096, [IO.FileOptions]::DeleteOnClose)
$stage = "$root\temp\install\$([guid]::NewGuid().ToString('N'))"
$lease = $null
$skillStage = $null
$backup = $null
$installed = $false
try {
    $existing = Test-Path -LiteralPath $bin
    $same = $false
    if ($existing) {
        $old = Get-Content -LiteralPath $marker -Raw
        if ($old -notmatch '^(\d+\.\d+\.\d+) ([a-fA-F0-9]{64})$') { throw 'Unmanaged installation' }
        $previous = $Matches[1]
        if ([version]$Version -lt [version]$previous) { throw 'Downgrade refused' }
        $same = $previous -eq $Version
        if ($same) { Test-Package $bin }
    }
    [IO.Directory]::CreateDirectory($stage) | Out-Null
    $lease = [IO.File]::Create("$stage\.cue4x-temp")
    $candidate = "$stage\bin"
    if (!$same) {
        $zip = "$stage\cue4x-win-x64.zip"
        $url = "https://github.com/$repo/releases/download/v$Version/cue4x-win-x64.zip"
        Invoke-WebRequest "$url.sha256" -UseBasicParsing -OutFile "$zip.sha256"
        Invoke-WebRequest $url -UseBasicParsing -OutFile $zip
        $hash = (Get-FileHash $zip -Algorithm SHA256).Hash
        if ($hash -ne (Get-Content "$zip.sha256" -Raw).Trim()) { throw 'SHA256 mismatch' }
        Add-Type -AssemblyName System.IO.Compression.FileSystem
        [IO.Compression.ZipFile]::ExtractToDirectory($zip, $candidate)
        Test-Package $candidate
        [IO.File]::WriteAllText("$candidate\.cue4x-install", "$Version $hash")
        $files = Get-ChildItem -LiteralPath $candidate -File -Recurse -Force | ForEach-Object {
            $_.FullName.Substring($candidate.Length + 1)
        }
        [IO.File]::WriteAllLines("$candidate\.cue4x-files", [string[]]$files)
    }
    if ($WithSkill) {
        [IO.Directory]::CreateDirectory($SkillsDirectory) | Out-Null
        $skillStage = Join-Path $SkillsDirectory ".cue4x-$([guid]::NewGuid().ToString('N'))"
        [IO.Directory]::CreateDirectory($skillStage) | Out-Null
        $newSkill = "$skillStage\new"
        Copy-Item -LiteralPath "$PSScriptRoot\skills\cue4x" -Destination $newSkill -Recurse
        if (!(Test-Path -LiteralPath "$newSkill\SKILL.md" -PathType Leaf)) { throw 'Missing skill' }
        [IO.File]::WriteAllText("$newSkill\.cue4x-version", $Version)
        [IO.File]::WriteAllLines("$newSkill\.cue4x-hashes", [string[]]@(Get-Cue4XSkillInventory $newSkill))
    }
    Copy-Item -LiteralPath "$PSScriptRoot\uninstall.ps1" -Destination "$stage\uninstall.ps1"
    if ($existing -and !$same) {
        Stop-Cue4XIdleDaemon $exe
        [IO.Directory]::CreateDirectory("$root\backups") | Out-Null
        $backup = "$root\backups\backup-$previous-$([guid]::NewGuid().ToString('N'))"
        [IO.Directory]::Move($bin, $backup)
    }
    $movedBin = $false
    $movedSkill = $false
    try {
        if (!$same) {
            [IO.Directory]::Move($candidate, $bin)
            $movedBin = $true
            Test-Package $bin
        }
        if ($WithSkill) {
            if (Test-Path -LiteralPath $skill) { [IO.Directory]::Move($skill, "$skillStage\old") }
            [IO.Directory]::Move($newSkill, $skill)
            $movedSkill = $true
        }
        if ([IO.File]::Exists($offline)) { [IO.File]::Replace("$stage\uninstall.ps1", $offline, "$stage\previous.ps1") }
        else { [IO.File]::Move("$stage\uninstall.ps1", $offline) }
    } catch {
        if ($movedBin) { [IO.Directory]::Move($bin, $candidate) }
        if ($backup) { [IO.Directory]::Move($backup, $bin) }
        if ($movedSkill) { [IO.Directory]::Move($skill, $newSkill) }
        if ($skillStage -and [IO.Directory]::Exists("$skillStage\old")) {
            [IO.Directory]::Move("$skillStage\old", $skill)
        }
        throw
    }
    $installed = $true
    if ($backup) {
        Remove-Cue4XBackups $root $backup
        Write-Host "Previous installation: $backup"
    }
    Write-Host "Installed $exe ($Version)"
    if ($WithSkill) { Write-Host "Installed skill: $skill" }
} finally {
    if ($lease) { $lease.Dispose() }
    $lock.Dispose()
    if ($skillStage -and (Test-Path -LiteralPath $skillStage)) {
        Assert-Cue4XPath $skillStage
        if ([IO.Directory]::GetParent($skillStage).FullName -ne $SkillsDirectory) { throw 'Unexpected staging path' }
        if (!$installed -and [IO.Directory]::Exists("$skillStage\old")) {
            Write-Warning "Previous skill preserved at $skillStage\old"
        } else {
            [IO.Directory]::Delete($skillStage, $true)
        }
    }
    if (Test-Path -LiteralPath $stage) {
        Assert-Cue4XPath $stage
        if ([IO.Directory]::GetParent($stage).FullName -ne [IO.Path]::GetFullPath("$root\temp\install")) { throw 'Unexpected staging path' }
        [IO.Directory]::Delete($stage, $true)
    }
}
