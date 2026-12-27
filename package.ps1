param([Parameter(Mandatory)][version]$Version)
$ErrorActionPreference = 'Stop'
if ($Version.ToString() -notmatch '^\d+\.\d+\.\d+$') { throw 'Use major.minor.patch' }

git -C $PSScriptRoot diff --quiet HEAD -- install.ps1 uninstall.ps1 skills/cue4x
if ($LASTEXITCODE) { throw 'Commit the installer and skill before packaging' }
$work = Join-Path $PSScriptRoot "artifacts\$Version"
New-Item -ItemType Directory -Path $work | Out-Null
$publish = Join-Path $work 'publish'
dotnet publish "$PSScriptRoot\src\Cue4X.Cli" -c Release -r win-x64 --self-contained true "-p:Version=$Version" -p:DebugType=None -p:DebugSymbols=false -o $publish
if ($LASTEXITCODE) { throw 'Publish failed' }
foreach ($file in 'cue4x.exe','coreclr.dll','CUE4Parse-Natives.dll','e_sqlite3.dll') {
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

# Carry the notices shipped with the parser, runtime and NuGet packages.
$notices = New-Item -ItemType Directory -Path "$publish\licenses"
foreach ($name in 'LICENSE','NOTICE') {
    Copy-Item -LiteralPath "$PSScriptRoot\external\CUE4Parse\$name" -Destination "$notices\CUE4Parse-$name.txt"
}
$packages = (dotnet nuget locals global-packages --list) -replace '^.*?:\s+', ''
$deps = Get-Content -LiteralPath "$publish\cue4x.deps.json" -Raw | ConvertFrom-Json
foreach ($library in $deps.libraries.PSObject.Properties) {
    if ($library.Value.type -notin 'package','runtimepack') { continue }
    $identity = $library.Name -replace '^runtimepack\.', ''
    $directory = Join-Path $packages $identity.ToLowerInvariant()
    foreach ($file in Get-ChildItem -LiteralPath $directory -File) {
        if ($file.BaseName -in 'LICENSE','NOTICE','THIRD-PARTY-NOTICES') {
            Copy-Item -LiteralPath $file.FullName -Destination "$notices\$($identity.Replace('/','-'))-$($file.Name)"
        }
    }
}

Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip = "$work\cue4x-win-x64.zip"
[IO.Compression.ZipFile]::CreateFromDirectory($publish, $zip)
$installer = "$work\cue4x-installer.zip"
git -C $PSScriptRoot archive --format=zip "--output=$installer" "--add-virtual-file=version.txt:$Version" HEAD install.ps1 uninstall.ps1 skills/cue4x
if ($LASTEXITCODE) { throw 'Could not package the release installer' }
foreach ($asset in $zip,$installer) {
    (Get-FileHash -LiteralPath $asset -Algorithm SHA256).Hash | Set-Content -LiteralPath "$asset.sha256" -Encoding ascii
}
