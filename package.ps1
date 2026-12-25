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
# Upstream can build the DLL without Alembic when recursive submodules are missing.
Add-Type @"
using System.Runtime.InteropServices;
public static class GroomSupport {
    [DllImport(@"$publish\CUE4Parse-Natives.dll", CallingConvention = CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.I1)]
    public static extern bool IsFeatureAvailable(string feature);
}
"@
if (![GroomSupport]::IsFeatureAvailable('Alembic')) {
    throw 'Alembic unavailable. Initialize recursive submodules before packaging.'
}
Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip = "$work\cue4x-win-x64.zip"
[IO.Compression.ZipFile]::CreateFromDirectory($publish, $zip)
(Get-FileHash $zip -Algorithm SHA256).Hash | Set-Content "$zip.sha256" -Encoding ascii
