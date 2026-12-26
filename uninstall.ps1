[CmdletBinding()]
param([switch]$Purge)

# The installer dot-sources these helpers from the same release bundle.
function Assert-Cue4XPath([string]$Path) {
    if ($Path -notmatch '^[a-zA-Z]:[\\/]') { throw "Expected a local absolute path: $Path" }
    $current = [IO.Path]::GetFullPath($Path)
    while ($current) {
        $item = Get-Item -LiteralPath $current -Force -ErrorAction SilentlyContinue
        if ($item -and ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw "Unexpected link: $current" }
        $current = [IO.Path]::GetDirectoryName($current)
    }
}

function Remove-Cue4XEmptyDirectory([string]$Path) {
    if ([IO.Directory]::Exists($Path) -and !(Get-ChildItem -LiteralPath $Path -Force | Select-Object -First 1)) {
        [IO.Directory]::Delete($Path)
    }
}

function Invoke-Cue4XJson($exe, $command) {
    $output = & $exe @command
    if ($LASTEXITCODE) { throw "Failed: $exe $command" }
    $output | ConvertFrom-Json
}

function Stop-Cue4XIdleDaemon($exe) {
    $status = Invoke-Cue4XJson $exe @('daemon','status')
    if ($status.running -isnot [bool]) { throw 'Invalid daemon status' }
    if ($status.running) {
        $jobs = Invoke-Cue4XJson $exe @('jobs','list')
        if ($null -eq $jobs.items) { throw 'Invalid job list' }
        if ($jobs.items | Where-Object state -Match '^(queued|running)$') { throw 'Wait for active jobs' }
        Invoke-Cue4XJson $exe @('daemon','stop') | Out-Null
        if ((Invoke-Cue4XJson $exe @('daemon','status')).running) { throw 'Daemon still running' }
    }
}

function Remove-Cue4XPayload([string]$Directory) {
    # A manifest lets a user's own files survive upgrades and removal.
    $manifest = Join-Path $Directory '.cue4x-files'
    Assert-Cue4XPath $manifest
    if (![IO.File]::Exists($manifest)) { throw "Missing installation inventory: $manifest" }
    $prefix = [IO.Path]::GetFullPath($Directory).TrimEnd('\') + '\'
    $parents = @{}
    $files = foreach ($entry in [IO.File]::ReadAllLines($manifest)) {
        if ($entry -notmatch '^(?:[a-zA-Z0-9_-]+\\)*[^\\/:]+$') { throw 'Invalid installation inventory' }
        $file = [IO.Path]::GetFullPath((Join-Path $Directory $entry))
        if (!$file.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase)) { throw 'Invalid installation path' }
        $parent = [IO.Path]::GetDirectoryName($file)
        if (!$parents.ContainsKey($parent)) {
            Assert-Cue4XPath $parent
            $parents[$parent] = $true
        }
        if ([IO.File]::Exists($file)) {
            if ([IO.File]::GetAttributes($file) -band [IO.FileAttributes]::ReparsePoint) { throw "Unexpected link: $file" }
            $file
        }
    }
    foreach ($file in $files) { [IO.File]::Delete($file) }
    [IO.File]::Delete($manifest)
    foreach ($parent in $parents.Keys | Sort-Object -Descending) { Remove-Cue4XEmptyDirectory $parent }
    Remove-Cue4XEmptyDirectory $Directory
}

function Remove-Cue4XBackups([string]$root, [string]$keep) {
    $backups = Join-Path $root 'backups'
    Assert-Cue4XPath $backups
    if (![IO.Directory]::Exists($backups)) { return }
    foreach ($backup in Get-ChildItem -LiteralPath $backups -Directory -Force) {
        if ($backup.Name -match '^backup-\d+\.\d+\.\d+-[a-f0-9]{32}$' -and $backup.FullName -ne $keep -and
            (Test-Path -LiteralPath "$($backup.FullName)\.cue4x-files" -PathType Leaf)) {
            Remove-Cue4XPayload $backup.FullName
        }
    }
    Remove-Cue4XEmptyDirectory $backups
}

if ($MyInvocation.InvocationName -eq '.') { return }

$ErrorActionPreference = 'Stop'
$root = Join-Path $env:LOCALAPPDATA 'Cue4X'
$bin = Join-Path $root 'bin'
$exe = Join-Path $bin 'cue4x.exe'
$scriptPath = Join-Path $root 'uninstall.ps1'
$marker = Join-Path $bin '.cue4x-install'
foreach ($location in $exe,$marker,$scriptPath,"$bin\.cue4x-files","$root\install.lock") { Assert-Cue4XPath $location }
if ((Get-Content -LiteralPath $marker -Raw) -notmatch '^\d+\.\d+\.\d+ [a-fA-F0-9]{64}$' -or
    !(Test-Path -LiteralPath "$bin\.cue4x-files" -PathType Leaf)) { throw 'Unmanaged installation' }
$lock = [IO.FileStream]::new("$root\install.lock", [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::None, 4096, [IO.FileOptions]::DeleteOnClose)
try {
    $paths = Invoke-Cue4XJson $exe @('paths')
    $dataHome = if ($env:CUE4X_CONFIG_HOME) { $env:CUE4X_CONFIG_HOME } else { $env:LOCALAPPDATA }
    Assert-Cue4XPath $dataHome
    $data = Join-Path $dataHome 'Cue4X'
    foreach ($dir in 'profiles','secrets','cache') {
        $path = Join-Path $data $dir
        Assert-Cue4XPath $path
        if ([IO.Path]::GetFullPath($path) -ne $paths.$dir) { throw 'Unexpected data location' }
    }
    Stop-Cue4XIdleDaemon $exe
    Invoke-Cue4XJson $exe @('cache','clean') | Out-Null
    foreach ($kind in 'indexes','previews','mappings') { Remove-Cue4XEmptyDirectory "$data\cache\$kind" }
    Remove-Cue4XEmptyDirectory "$data\cache"
    Remove-Cue4XBackups $root
    $tools = Join-Path $root 'tools\vgmstream'
    Assert-Cue4XPath $tools
    if (Test-Path -LiteralPath $tools) {
        foreach ($version in Get-ChildItem -LiteralPath $tools -Directory) {
            if ($version.Name -match '^r\d+$' -and (Test-Path -LiteralPath "$($version.FullName)\.cue4x-files")) {
                Remove-Cue4XPayload $version.FullName
            }
        }
        Remove-Cue4XEmptyDirectory $tools
        Remove-Cue4XEmptyDirectory "$root\tools"
    }
    foreach ($kind in 'install','decode') {
        $work = Join-Path $root "temp\$kind"
        Assert-Cue4XPath $work
        if (!(Test-Path -LiteralPath $work)) { continue }
        foreach ($folder in Get-ChildItem -LiteralPath $work -Directory) {
            $lease = Join-Path $folder.FullName '.cue4x-temp'
            if ($folder.Name -notmatch '^[a-f0-9]{32}$' -or ![IO.File]::Exists($lease)) { continue }
            Assert-Cue4XPath $lease
            [IO.File]::Open($lease, 'Open', 'Read', 'None').Dispose()
            if ($folder.Parent.FullName -ne [IO.Path]::GetFullPath($work)) { throw 'Unexpected temporary directory' }
            [IO.Directory]::Delete($folder.FullName, $true)
        }
        Remove-Cue4XEmptyDirectory $work
    }
    Remove-Cue4XEmptyDirectory "$root\temp"
    if ($Purge) {
        foreach ($dir in 'profiles','secrets') {
            $path = Join-Path $data $dir
            if (!(Test-Path -LiteralPath $path)) { continue }
            foreach ($file in Get-ChildItem -LiteralPath $path -File -Force) {
                if ($file.Attributes -band [IO.FileAttributes]::ReparsePoint) { continue }
                if ($dir -eq 'profiles' -and $file.Extension -eq '.json') {
                    try { $profile = [IO.File]::ReadAllText($file.FullName) | ConvertFrom-Json } catch { continue }
                    if ($profile.game -and ($profile.root -or $profile.roots)) { $file.Delete() }
                } elseif ($dir -eq 'secrets' -and $file.Name -match '^[a-f0-9]{64}\.dpapi$') { $file.Delete() }
            }
            Remove-Cue4XEmptyDirectory $path
        }
    }
    Remove-Cue4XPayload $bin
    [IO.File]::Delete($scriptPath)
    Write-Host "Removed Cue4X. Purge: $Purge. The agent skill is managed separately."
} finally {
    $lock.Dispose()
}
Remove-Cue4XEmptyDirectory $data
Remove-Cue4XEmptyDirectory $root
