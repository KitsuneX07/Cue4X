# Install Cue4X for an AI agent

Use this guide when the user asks to install or update Cue4X on Windows x64. The CLI and the [`cue4x` skill](skills/cue4x/SKILL.md) are separate. Install both from the same revision. Installation needs no game directory, profile, or keys.

## 1. Choose the CLI

Check for an existing `cue4x` command and the user's preferred installation location. Use a regular PowerShell session. Keep the checkout, executable, and skill outside game directories.

- **GitHub release** — Use the requested version or the [latest stable release](https://github.com/KitsuneX07/Cue4X/releases/latest). Follow [Install a release](#install-a-release).
- **No published release yet** — [Build from source](docs/development.md#build-from-source) in a persistent checkout. Use the resulting executable and the skill from that checkout. Continue at [Install the skill](#2-install-the-skill).
- **Existing binary** — Set `$exe` to its absolute path and run `& $exe --version`. Reuse a matching release with the skill from its tag. For a local build, use the original checkout. The default build version alone cannot identify the source revision.

If GitHub denies access or the repository is unreachable, report the access problem. If a required build tool is missing, tell the user which one before installing additional software.

### Install a release

Use the selected [release](https://github.com/KitsuneX07/Cue4X/releases) for both the installer and the skill. For the default version, resolve the tag once. For a specific version, set `$tag` to the requested tag (including the leading `v`) in place of the first line. Clone into a fresh directory.

```powershell
$tag = (Invoke-RestMethod 'https://api.github.com/repos/KitsuneX07/Cue4X/releases/latest').tag_name
if ($tag -cnotmatch '^v\d+\.\d+\.\d+$') { throw 'Expected a stable release tag' }
git clone --depth 1 --branch $tag https://github.com/KitsuneX07/Cue4X.git
if ($LASTEXITCODE) { throw 'Could not check out the selected release' }
Set-Location .\Cue4X
```

Choose one of the following methods. For a **per-user installation**, review [install.ps1](install.ps1) in that checkout. For an upgrade, let jobs finish and pause other clients first. Run the script from the checkout root.

```powershell
.\install.ps1 -Version $tag.Substring(1)
$exe = "$env:LOCALAPPDATA\Cue4X\bin\cue4x.exe"
```

The installer checks the ZIP against the SHA-256 file from the same release and tests the CLI before switching versions. It rejects downgrades. On upgrade it stops the current session's idle daemon, discards its job history, and keeps the previous installation in `%LOCALAPPDATA%\Cue4X\backup-*`. After an interrupted switch, inspect the backups and rename the desired one to `bin` only if that path is free.

For a **portable installation**, download `cue4x-win-x64.zip` and `cue4x-win-x64.zip.sha256` from that release instead of running the installer. In the download directory, verify the archive and extract it into a fresh folder. Keep all extracted files together.

```powershell
$zip = '.\cue4x-win-x64.zip'
if ((Get-FileHash $zip -Algorithm SHA256).Hash -ne (Get-Content "$zip.sha256" -Raw).Trim()) {
    throw 'Checksum mismatch'
}
Expand-Archive $zip -DestinationPath .\portable
$exe = (Resolve-Path .\portable\cue4x.exe).Path
```

## 2. Install the skill

Set `$skillsDir` to the absolute path of the skills directory your agent searches for the requested user or project scope. If you cannot determine that directory, ask the user for it. Run the following from the matching checkout root for a new installation.

```powershell
$target = Join-Path $skillsDir 'cue4x'
if (Test-Path -LiteralPath $target) { throw 'Review the existing cue4x skill before updating' }
New-Item -ItemType Directory -Force -Path $skillsDir | Out-Null
Copy-Item -LiteralPath .\skills\cue4x -Destination $target -Recurse
```

For an existing skill, compare the whole folder with the selected revision. Reuse an identical copy. Preserve local changes and confirm before replacing them. The installed file should be `<skills directory>\cue4x\SKILL.md`.

## 3. Verify both parts

Use the full path in `$exe` to avoid picking up a different installation. To make `cue4x` available in the current shell, run the following.

```powershell
$env:Path = "$(Split-Path -Parent $exe);$env:Path"
Get-Command cue4x
& $exe --version
& $exe --help
& $exe schema search
Get-Item -LiteralPath (Join-Path $target 'SKILL.md')
```

Check that the command resolves to the intended executable, the CLI commands exit successfully, and the schema is JSON. For a release, check the version against the tag. Verify that the agent lists the `cue4x` skill. If discovery requires a new session, report that check as pending.

Report the CLI version, executable path, skill location, and any remaining setup. For a source build, include the checkout revision from `git rev-parse --short HEAD`. The PATH change above lasts for this shell only. For persistent access, the user can add the executable's directory to their user Path and restart the agent.
