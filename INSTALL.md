# Install Cue4X and its agent skill

Use this guide for an installation request on Windows x64. Run PowerShell as the current user. There is no need for a game directory, profile, or keys. See [files and privacy](skills/cue4x/references/filesystem.md) for the complete layout and [maintenance](skills/cue4x/references/maintenance.md) for updates and offline removal.

## Choose the location

- The installer puts the CLI in `%LOCALAPPDATA%\Cue4X\bin` and leaves PATH unchanged.
- The default skill is `%USERPROFILE%\.agents\skills\cue4x`. Reuse this single copy across compatible agents. If the host cannot discover it, ask the user for a different skills directory. Pass its absolute path as `-SkillsDirectory` to the installer. The script adds the `cue4x` subdirectory.
- Check for an existing installation before copying anything. Keep all installation and build directories outside game directories. Preserve local changes to an existing skill.

## Install a release

Before the first stable [GitHub release](https://github.com/KitsuneX07/Cue4X/releases), use the [source build](#build-before-the-first-release). If access fails, first distinguish an unavailable repository from an empty release list.

For a published release, resolve the version once. For a specific version, replace the first line with the requested stable tag assignment, including its leading `v`. Start in a directory without an existing `Cue4X` checkout.

```powershell
$tag = (Invoke-RestMethod 'https://api.github.com/repos/KitsuneX07/Cue4X/releases/latest').tag_name
if ($tag -cnotmatch '^v\d+\.\d+\.\d+$') { throw 'Expected a stable release tag' }
git clone --depth 1 --branch $tag https://github.com/KitsuneX07/Cue4X.git
if ($LASTEXITCODE) { throw 'Could not check out the selected release' }
Set-Location .\Cue4X
```

Review [install.ps1](install.ps1) and [uninstall.ps1](uninstall.ps1) from that tag. Pause other clients and wait for queued and running jobs to finish. From the checkout root install both components.

```powershell
.\install.ps1 -Version $tag.Substring(1) -WithSkill
$exe = "$env:LOCALAPPDATA\Cue4X\bin\cue4x.exe"
$skill = "$env:USERPROFILE\.agents\skills\cue4x"
```

For a custom location use the skill path printed by the installer. For an explicitly requested CLI-only install, omit `-WithSkill` and `-SkillsDirectory`. The installer checks the archive against the SHA-256 file from the same release and tests the executable before switching versions. It rejects downgrades. Upgrades stop the current session's idle daemon and retain one prior binary version under `backups`. A failed switch restores the previous installation. After an interruption inspect the backup before retrying.

## Build before the first release

[Build from source](docs/development.md#build-from-source) in a persistent checkout. Use the resulting `$exe` and copy the complete skill from that checkout. For a custom destination set `$skillsDir` to the user's choice instead of the first assignment.

```powershell
$skillsDir = "$env:USERPROFILE\.agents\skills"
$skill = Join-Path $skillsDir 'cue4x'
if (Test-Path -LiteralPath $skill) { throw 'Review the existing skill before updating' }
New-Item -ItemType Directory -Force -Path $skillsDir | Out-Null
Copy-Item -LiteralPath .\skills\cue4x -Destination $skill -Recurse
git rev-parse HEAD | Set-Content -LiteralPath "$skill\.cue4x-version" -Encoding ascii
```

Source copies are managed manually. Keep the commit ID with the executable path. To switch to a published release, preserve the source skill separately before running the release installer.

## Verify the installation

```powershell
& $exe --version
& $exe schema search
& $exe paths
Get-Item -LiteralPath "$skill\SKILL.md"
Get-Content -LiteralPath "$skill\.cue4x-version"
```

Check each exit code and the JSON responses. For a release, compare both versions against the selected tag. Report the executable and skill paths, and verify the agent lists `cue4x`. If discovery requires a new session, report that check as pending. For command-line use in this shell only, run `$env:Path = "$(Split-Path -Parent $exe);$env:Path"`.
