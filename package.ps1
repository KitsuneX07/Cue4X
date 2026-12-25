param([Parameter(Mandatory)][version]$Version)
$ErrorActionPreference = 'Stop'
if ($Version.ToString() -notmatch '^\d+\.\d+\.\d+$') { throw 'Use major.minor.patch' }

$work = Join-Path $PSScriptRoot "artifacts\$Version"
New-Item -ItemType Directory -Path $work | Out-Null
$publish = Join-Path $work 'publish'
dotnet publish "$PSScriptRoot\src\Cue4X.Cli" -c Release -r win-x64 --self-contained true "-p:Version=$Version" -o $publish
if ($LASTEXITCODE) { throw 'Publish failed' }
foreach ($file in 'cue4x.exe','coreclr.dll','CUE4Parse-Natives.dll') {
    if (!(Test-Path "$publish\$file" -PathType Leaf)) { throw "Missing $file" }
}
Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip = "$work\cue4x-win-x64.zip"
[IO.Compression.ZipFile]::CreateFromDirectory($publish, $zip)
(Get-FileHash $zip -Algorithm SHA256).Hash | Set-Content "$zip.sha256" -Encoding ascii
