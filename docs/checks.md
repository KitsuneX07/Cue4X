# Local checks

Use Git for Windows, PowerShell 7.5+ and the .NET 10 SDK on PATH.
Run these commands from the repository root.

## Enable and disable

Inspect the effective hook directory and the default pre-commit hook first.

```powershell
git config --show-origin --get core.hooksPath
Test-Path (git rev-parse --git-path hooks/pre-commit)
```

If a hook directory or pre-commit hook already exists, keep it and run the
manual command below. Otherwise enable with `git config --local core.hooksPath .githooks`.
Disable that setting with `git config --local --unset core.hooksPath '^\.githooks$'`.
The setting applies to all linked worktrees in this clone.

## Manual and CI checks

```powershell
pwsh -NoProfile -File scripts/check.ps1
pwsh -NoProfile -File scripts/check.ps1 -Base origin/develop
```

The first command checks staged blobs. CI must fetch the base commit and pass
its SHA as `-Base` to compare its tree with HEAD. Both modes check entire
added or modified files, including rename destinations. The checker reads
regular Git blobs offline. It skips generated C# names, auto-generated C#
headers, bin, obj, generated, fixtures and samples directories, and NUL data.

- C# uses SDK Roslyn syntax diagnostics and checks spacing around initializer
  equals signs. Semantic diagnostics belong to the build.
- PowerShell uses the PowerShell parser. All three formats require space
  indentation and trimmed line endings. Use a backslash for Markdown hard breaks.
- Markdown requires spaced headings and closed code fences. Simple inline
  local links and images resolve against tracked files or directories with
  exact case. Encode spaces as %20 or use angle brackets. Reference links,
  nested parentheses, fragments and external URLs are outside the check.
  Deleting a target only surfaces broken links in changed Markdown files.

Use Format Document in VS Code with the C# or PowerShell extension, convert
indentation to spaces and run Trim Trailing Whitespace. Correct links and
syntax at the reported lines, then stage the intended hunks again.
Run `pwsh -NoProfile -File tests/check.ps1` for disposable repository tests.
