param([string]$Version)
$ErrorActionPreference = 'Stop'
$stage = $null

function Invoke-CliJson($exe, $command) {
    $output = & $exe @command
    if ($LASTEXITCODE) { throw "Failed: $exe $command" }
    $output | ConvertFrom-Json
}

function Test-Package($directory) {
    $exe = Join-Path $directory 'cue4x.exe'
    $actual = & $exe --version
    if ($LASTEXITCODE -or $actual -cne "cue4x $Version") { throw 'Unexpected CLI version' }
    & $exe --help | Out-Null
    if ($LASTEXITCODE) { throw 'Help failed' }
    Invoke-CliJson $exe @('schema','search') | Out-Null
}

$repo = 'KitsuneX07/Cue4X'
if (!$PSBoundParameters.ContainsKey('Version')) {
    $release = Invoke-RestMethod "https://api.github.com/repos/$repo/releases/latest"
    $Version = $release.tag_name -creplace '^v',''
}
if ($Version -cnotmatch '^\d+\.\d+\.\d+$') { throw 'Expected a release version like 1.2.3' }
$root = Join-Path $env:LOCALAPPDATA 'Cue4X'
$bin = Join-Path $root 'bin'
$exe = Join-Path $bin 'cue4x.exe'
$marker = Join-Path $bin '.cue4x-install'
foreach ($path in $root,$bin,$marker,$exe) {
    if ((Test-Path -LiteralPath $path) -and
        ((Get-Item -Force -LiteralPath $path).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw "Unexpected link: $path"
    }
}
[IO.Directory]::CreateDirectory($root) | Out-Null
$lock = [IO.FileStream]::new("$root\install.lock", [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::None, 4096, [IO.FileOptions]::DeleteOnClose)
try {
    $existing = Test-Path -LiteralPath $bin
    if ($existing) {
        $old = Get-Content -LiteralPath $marker -Raw
        if ($old -notmatch '^(\d+\.\d+\.\d+) ([a-fA-F0-9]{64})\s*$') { throw 'Unmanaged installation' }
        $previous = $Matches[1]
        if ([version]$Version -lt [version]$previous) { throw 'Downgrade refused' }
        if ($previous -eq $Version) {
            Test-Package $bin
            Write-Host "Already installed: $exe ($Version)"
            return
        }
    }

    $stage = Join-Path $root ([guid]::NewGuid().ToString())
    $zip = "$stage\cue4x-win-x64.zip"
    $url = "https://github.com/$repo/releases/download/v$Version/cue4x-win-x64.zip"
    New-Item -ItemType Directory -Path $stage | Out-Null
    Invoke-WebRequest "$url.sha256" -UseBasicParsing -OutFile "$zip.sha256"
    Invoke-WebRequest $url -UseBasicParsing -OutFile $zip
    $hash = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash
    if ($hash -ne (Get-Content -LiteralPath "$zip.sha256" -Raw).Trim()) { throw 'SHA256 mismatch' }
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $candidate = "$stage\bin"
    [IO.Compression.ZipFile]::ExtractToDirectory($zip, $candidate)
    Test-Package $candidate
    [IO.File]::WriteAllText("$candidate\.cue4x-install", "$Version $hash")

    if ($existing) {
        $status = Invoke-CliJson $exe @('daemon','status')
        if ($status.running -isnot [bool]) { throw 'Invalid daemon status' }
        if ($status.running) {
            $jobs = Invoke-CliJson $exe @('jobs','list')
            if ($null -eq $jobs.items) { throw 'Invalid job list' }
            if ($jobs.items | Where-Object state -Match '^(queued|running)$') { throw 'Wait for active jobs' }
            Invoke-CliJson $exe @('daemon','stop') | Out-Null
            if ((Invoke-CliJson $exe @('daemon','status')).running) { throw 'Daemon still running' }
        }
        $backup = Join-Path $root "backup-$previous-$([guid]::NewGuid())"
        [IO.Directory]::Move($bin, $backup)
        Write-Host "Previous installation: $backup"
    }
    try {
        [IO.Directory]::Move($candidate, $bin)
        Test-Package $bin
    } catch {
        if ($existing) {
            if ([IO.Directory]::Exists($bin) -and ![IO.Directory]::Exists($candidate)) {
                [IO.Directory]::Move($bin, $candidate)
            }
            [IO.Directory]::Move($backup, $bin)
        }
        throw
    }
    Write-Host "Installed $exe ($Version)"
} finally {
    $lock.Dispose()

    if ($stage) { Remove-Item -LiteralPath $stage -Recurse -Force }
}
