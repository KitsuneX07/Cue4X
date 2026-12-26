# Install Cue4X and its agent skill

Use this guide for an installation request on Windows x64. Run PowerShell as the current user. There is no need for a game directory, profile, or keys. See [files and privacy](skills/cue4x/references/filesystem.md) for the complete layout and [maintenance](skills/cue4x/references/maintenance.md) for updates and offline removal.

## Choose the location

- The installer puts the CLI in `%LOCALAPPDATA%\Cue4X\bin` and leaves PATH unchanged.
- The default skill is `%USERPROFILE%\.agents\skills\cue4x`. Reuse this single copy across compatible agents. If the host cannot discover it, ask the user for a different skills directory. Pass its absolute path as `-SkillsDirectory` to the installer. The script adds the `cue4x` subdirectory.
- Check for an existing installation before copying anything. Keep all installation and build directories outside game directories. Preserve local changes to an existing skill.

## Install from a GitHub Release

Use only the [published release assets](https://github.com/KitsuneX07/Cue4X/releases) for Cue4X and its skill. No Git checkout, .NET SDK or separate skill download is needed. If the release or an asset is unavailable, report the failure and stop. Never fall back to source files or a branch snapshot.

Resolve the latest stable tag once. For a requested version or an update with a selected tag, reuse that `$tag` instead of querying the latest release. Keep the leading `v`.

```powershell
$tag = (Invoke-RestMethod 'https://api.github.com/repos/KitsuneX07/Cue4X/releases/latest' -ErrorAction Stop).tag_name
```

Download the installer and its SHA-256 file for that tag to a fresh temporary directory. Check the download before extracting it.

```powershell
$ErrorActionPreference = 'Stop'
if ($tag -cnotmatch '^v\d+\.\d+\.\d+$') { throw 'Expected a stable release tag' }
$url = "https://github.com/KitsuneX07/Cue4X/releases/download/$tag/cue4x-installer.zip"
$work = Join-Path $env:TEMP "cue4x-$([guid]::NewGuid())"
New-Item -ItemType Directory -Path $work | Out-Null
$zip = Join-Path $work 'cue4x-installer.zip'
Invoke-WebRequest "$url.sha256" -UseBasicParsing -OutFile "$zip.sha256"
Invoke-WebRequest $url -UseBasicParsing -OutFile $zip
if ((Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash -ne (Get-Content -LiteralPath "$zip.sha256" -Raw).Trim()) {
    throw 'Installer checksum mismatch'
}
$bundle = Join-Path $work 'installer'
Expand-Archive -LiteralPath $zip -DestinationPath $bundle
if ((Get-Content -LiteralPath "$bundle\version.txt" -Raw).Trim() -cne $tag.Substring(1)) { throw 'Unexpected installer version' }
```

Review `install.ps1` and `uninstall.ps1` inside `$bundle`. Pause other clients and wait for active jobs to finish. Run the verified installer with the same tag.

```powershell
& "$bundle\install.ps1" -Version $tag.Substring(1) -WithSkill
$exe = "$env:LOCALAPPDATA\Cue4X\bin\cue4x.exe"
$skill = "$env:USERPROFILE\.agents\skills\cue4x"
```

For a custom location add `-SkillsDirectory` and use the skill path printed by the installer. For an explicitly requested CLI-only install, omit both skill options and skip the skill checks below.

The installer downloads `cue4x-win-x64.zip` and checks its SHA-256 file from the same release. It tests the executable before switching versions and rejects downgrades. Upgrades stop the current session's idle daemon and retain one prior binary version under `backups`. A failed switch restores the previous installation. After an interruption inspect the backup before retrying.

## Verify the installation

```powershell
& $exe --version
& $exe schema search
& $exe paths
Get-Item -LiteralPath "$skill\SKILL.md"
Get-Content -LiteralPath "$skill\.cue4x-version"
```

Check each exit code and the JSON responses. Compare both versions against the selected tag. Once verified, clean up only the temporary download directory created above. Report the executable and skill paths, and verify the agent lists `cue4x`. If discovery requires a new session, report that check as pending. For command-line use in this shell only, run `$env:Path = "$(Split-Path -Parent $exe);$env:Path"`.
