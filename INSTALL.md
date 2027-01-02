# Install Cue4X and its agent skill

Act on an installation or upgrade request as the current Windows x64 user. Use PowerShell and file operations directly. You need no game directory, keys, SDK or source checkout. Keep PATH unchanged. For offline removal use [maintenance](skills/cue4x/references/maintenance.md).

## Choose the location

1. Inspect `%LOCALAPPDATA%\Cue4X\installation.json`, the active skill, host skills directories, user-specified locations, defaults and `Get-Command cue4x -All` results. Treat paths as hints. Confirm actual files, versions and ownership before executing or moving anything. Prefer explicit user choices, then the verified active installation, then host conventions and finally the defaults. Reuse paths across upgrades. Ask only about unresolved conflicts.
2. Default to `%LOCALAPPDATA%\Cue4X\bin\cue4x.exe` and `%USERPROFILE%\.agents\skills\cue4x`. Accept independent destinations for a dedicated CLI directory and a discoverable skill. Append `cue4x` only to a skills **parent**. Both `~/My Skills/` and `~/My Skills/cue4x/` select the same final folder. Use literal paths throughout, including spaces, Unicode and brackets. Reuse one skill across compatible hosts. Honor component-only requests and preserve other entries. On upgrade keep the installed selection unless asked to add a component.
3. Expand a leading `~` against the user home, resolve relative paths against the original working directory and normalize trailing separators before comparing full paths case-insensitively. Require dedicated, disjoint targets outside drive roots, game and private data. Inspect ancestors and hidden contents. Resolve authorized links to their actual source, detect cycles and deduplicate aliases. For a Git-managed or centrally shared skill follow the owning repository's rules, protect dirty work and update the source once, preserving links. Keep release markers out of unrelated source trees. Never rename a repository root or follow a link during recursive operations. Stop on unexpected reparse points or ambiguous ownership.
4. To relocate across volumes, stage a verified copy on the destination volume. Keep the original until the new location and record pass verification. Switch host discovery so only one skill is active. On failure restore discovery and the old paths. Retire only verified old files after success.

## Install from a GitHub Release

Resolve one [stable release](https://github.com/KitsuneX07/Cue4X/releases) (v0.6.0 or later). Reuse a selected tag for updates. Never downgrade or substitute a branch, source build or older package layout. On download or verification failure stop before switching.

```powershell
$ErrorActionPreference = 'Stop'
# Omit this assignment when a tag was already selected.
$tag = (Invoke-RestMethod 'https://api.github.com/repos/KitsuneX07/Cue4X/releases/latest').tag_name
if ($tag -cnotmatch '^v\d+\.\d+\.\d+$' -or [version]$tag.Substring(1) -lt [version]'0.6.0') { throw 'Unsupported tag' }
$version = $tag.Substring(1)
$work = Join-Path $env:TEMP "cue4x-$([guid]::NewGuid())"
New-Item -ItemType Directory -Path $work | Out-Null
# Select only the requested components.
foreach ($name in 'cue4x-win-x64.zip','cue4x-skill.zip') {
    $url = "https://github.com/KitsuneX07/Cue4X/releases/download/$tag/$name"
    $zip = Join-Path $work $name
    Invoke-WebRequest "$url.sha256" -UseBasicParsing -OutFile "$zip.sha256"
    Invoke-WebRequest $url -UseBasicParsing -OutFile $zip
    $expected = (Get-Content -LiteralPath "$zip.sha256" -Raw).Trim()
    if ($expected -notmatch '^[0-9a-f]{64}$' -or (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash -ne $expected) {
        throw "Checksum mismatch: $name"
    }
}
```

Extract each verified ZIP to a fresh private staging directory on the **destination volume**, outside skill discovery. Reject absolute, escaping, duplicate, case-colliding or linked entries before extraction. The CLI ZIP contains `cue4x.exe` at its root. Use the skill ZIP's inner `cue4x\` directory containing `SKILL.md` as the final folder.

For each payload check `.cue4x-version` against `$version` and read `.cue4x-hashes` as UTF-8. Each line holds 64 uppercase SHA-256 hex digits, one space and a relative Windows path. Split once. Validate containment and uniqueness, then compare every file and digest including the version marker, excluding only the hash list itself. Test the staged CLI with `--version`, `--help` and `schema search`. Require exit zero, the expected version and valid schema JSON.

## Switch or migrate

- Create the validated per-user root `%LOCALAPPDATA%\Cue4X` if needed. Hold an exclusive `[IO.File]::Open("$root\install.lock", 'OpenOrCreate', 'ReadWrite', 'None')` stream through reinspection, switch, verification and rollback. Dispose in `finally`. On contention stop. Never break a lock. Recheck the record and targets under the lock. For interrupted work locate old and staged copies and reconcile them first.
- Compare existing payloads with their inventories as above. Preserve edits, unexpected files and missing-file discrepancies. Stop on conflicts and report paths. Keep runtime-generated DLLs in the backup if absent from the release inventory. Leave a verified same-version copy in place.
- For v0.2.6 through v0.5.0, match `bin\.cue4x-install` (version and ZIP SHA-256) and `bin\.cue4x-files` (relative names) against the old CLI ZIP verified by its matching release checksum. The legacy file list includes the marker itself, which is absent from the ZIP. Compare the remaining names and bytes with the archive before replacement. Check the old skill's `.cue4x-version` and `.cue4x-hashes` separately. Retire the root `uninstall.ps1` only after verifying it against the matching SHA-256 verified legacy `cue4x-installer.zip`. Never run it. Preserve unverifiable files and report them. Keep older backups and user data.
- Before replacing or moving a CLI, pause clients across sessions. On the trusted old CLI check `daemon status` and, when running, `jobs list`. Wait for queued/running jobs and collect needed results before `daemon stop`. Verify shutdown. Stop the switch on busy, inaccessible or uncertain state.
- Record each move. For repository-managed skills apply verified changes through the owning workflow and retain a reversible diff. For dedicated standalone payloads rename old directories to unique same-volume backups outside discovery, then rename staged directories into place. Keep the previous record and backups until verification succeeds. Retain the last working version for recovery and report its path. Retire only older verified, unmodified backups. On failure reverse moves in reverse order, restore the record and verify the old state. Preserve recovery paths if restoration fails.

## Verify the installation

Use absolute final paths for the components in scope. Skip absent components. Run `& $exe --version`, `& $exe schema search` and `& $exe paths`. For skill-only changes skip CLI checks. Check every exit code, `cue4x <version>` output, JSON from `schema search` and `paths`, and `paths.installationRecord` against the expected location. Recheck installed inventories, skill marker, `SKILL.md` and `references\maintenance.md`.

The CLI only reports the record location. The agent owns the record. Write `%LOCALAPPDATA%\Cue4X\installation.json` as UTF-8 JSON using a unique adjacent temporary file and atomic replacement (rename for first creation). Use actual absolute paths and plain versions. Use `null` for an absent CLI and `[]` for no skills. Preserve other validated entries. Example:

```json
{"schemaVersion":1,"cli":{"path":"C:\\Tools\\Cue4X\\bin\\cue4x.exe","version":"0.6.0"},"skills":[{"path":"D:\\Agent\\skills\\cue4x","version":"0.6.0"}]}
```

Read back the record and verify each changed entry. Clean up only this operation's temporary files. Report versions, paths, backups, retained files and whether the host lists the skill. If discovery requires a new session, report that check as pending.
