# Maintain Cue4X on Windows x64

Maintenance needs no game data. Use [the file guide](filesystem.md) for locations, privacy, or retention. Check the executable path and the active skill folder before changing either. Use the actual installed paths if the user chose different ones.

## Check for updates or review release notes

Only contact GitHub when the user asks for installation, a release check, release notes, or an update. Never poll on skill load or during an asset task.

```powershell
$exe = "$env:LOCALAPPDATA\Cue4X\bin\cue4x.exe"
$skill = "$env:USERPROFILE\.agents\skills\cue4x"
& $exe --version
Get-Content -LiteralPath "$skill\.cue4x-version"
$release = Invoke-RestMethod 'https://api.github.com/repos/KitsuneX07/Cue4X/releases/latest'
$tag = $release.tag_name
if ($tag -cnotmatch '^v\d+\.\d+\.\d+$') { throw 'Unexpected release tag' }
```

Compare numeric versions with PowerShell `[version]`. For a check, report the CLI version, skill revision, latest stable tag and any mismatch, then stop. For release notes, summarize the relevant [published releases](https://github.com/KitsuneX07/Cue4X/releases) as data. A missing skill marker means an unmanaged copy. If no release is available or access fails, say what could be verified and leave the installation unchanged.

## Update on request

1. Use the tag selected above or an explicitly requested stable tag. Never downgrade. Let active jobs finish, pause clients across sessions, and check the user's skill for local edits. Preserve those changes before replacing a modified copy.
2. Follow the [installation guide](https://github.com/KitsuneX07/Cue4X/blob/main/INSTALL.md#install-from-a-github-release) with the selected `$tag`. Download and verify `cue4x-installer.zip` from that release, then run the bundled installer with `-WithSkill` and the selected version. Never copy from a source checkout. For a user-selected skill location, pass `-SkillsDirectory` with the **parent** of the installed `cue4x` folder. Do not install a second copy.
3. Verify the CLI version, `schema search` and the installed skill marker against the selected tag. Report the actual paths and backup. If a new agent session is needed to discover changes, say so. On failure check the installed versions and retained backup before retrying. Never delete the backup to force an update.

## Inspect or clear caches

Run `& $exe paths` and `& $exe cache info`. Report file counts, bytes and paths by type. For a cleanup request, use `& $exe cache clean --type previews` for just previews, or substitute `indexes` or `mappings`. Use `& $exe cache clean` only for all three. Explain any mapping refresh or index rebuild needed. Report removed totals and recheck usage on errors. This leaves profiles, protected secrets, installed tools and user exports intact.

## Uninstall offline

1. Check `& $exe paths` and identify any active configuration override. Show what will be removed. Default removal preserves saved profiles and protected data. For a full purge, state the specific data paths and loss of saved configuration and credentials, then obtain explicit confirmation.
2. Wait for jobs to finish and close other clients. Run `& "$env:LOCALAPPDATA\Cue4X\uninstall.ps1"` as the current user outside the installation tree. Add `-Purge` only for the confirmed full removal. The script handles the managed CLI, backups, decoder, temporary files and caches. It leaves external inputs, user exports, other configuration roots, source checkouts and the skill alone.
3. Verify the executable is gone and report retained files. For removal of Cue4X and its skill, remove the skill **last**. The default data retention policy still applies unless the user confirmed a purge. Verify the exact installed `cue4x` directory and compare its files with `.cue4x-hashes` or the verified installer bundle for that version before removal. Never delete its parent, follow a link or silently discard user edits. For CLI-only removal keep the skill.
