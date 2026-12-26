# Cue4X

Cue4X helps AI agents find, inspect, and export Unreal Engine assets through a C# CLI and an agent skill.

## Development workflow

- Start each independent change, including documentation, from the latest `origin/develop` on a short-lived branch such as `feat/search`, `fix/export`, or `docs/agent-workflow`. Target `develop` explicitly when opening a PR. GitHub's default branch `main` holds stable integrations.
- Work serially in the current worktree by default. Complete shared prerequisites before splitting work.
- The lead agent decides when independent tasks justify parallel work. Give each worker a separate Git worktree and branch. Initialize recursive submodules before building in a new worktree.
- When Orca is available, use its `orchestration` skill to dispatch and monitor workers automatically. Otherwise, use available local tools or continue serially.

## Delivery

Unless the user requests a review or a stopping point, the lead agent is authorized and expected to complete the entire delivery workflow without further prompts.

1. Review the diff and verify the change. Use one Conventional Commit per logical step.
2. Push the branch and open or update one pull request per independent change with `gh pr create --base develop`. These PRs rely on local verification. Reuse relevant results from development.
3. Merge into `develop`, verify the remote merge and sync local `develop`. Remove only merged task branches and worktrees once all work is preserved. Report PR links, verification results and any blockers.
4. At an integration milestone, the lead opens one PR from `develop` to `main`. Monitor required checks, resolve failures through `develop`, then merge with a merge commit and verify remote and local `main`. [Sync develop](docs/development.md#branch-and-tag-rules) afterwards. Preserve both long-lived branches. Publishing a version requires a separate maintainer request.

## Implementation

- For game support or parser upgrades, follow the [compatibility decision](docs/adr/0002-game-compatibility.md). Prefer the pinned CUE4Parse presets and keep Cue4X adaptations outside the submodule.
- For profile settings, mappings or key sources, follow the [game profile design](docs/game-profiles.md). Preserve FModel conventions without depending on its installation.
- Treat game data as read-only. Keep profiles, caches and artifacts outside the game data root.
- Keep asset operations independent of argument parsing and output formatting.
- Use the skill to teach workflows. Keep command syntax and option details in CLI help.

## CLI contract

- When designing or changing commands, resource IDs, or mounting behavior, follow the [CLI design](docs/cli.md) and its [domain terms](GLOSSARY.md).
- Write JSON or JSONL results to stdout and diagnostics to stderr. Use zero for success and nonzero for failure.
- Return compact summaries by default. Let agents page through large collections and request details by asset identifier.
- Treat field names, types, and exit codes as public interfaces.

## Verification

- Choose the cheapest check that proves the change. During development, prefer a `dotnet test --filter` for the affected method or behavior, such as `dotnet test tests/Cue4X.Tests --filter "FullyQualifiedName~VersionIsPlainText"`. For a shared component, extend to its affected consumers; for documentation or configuration changes, choose checks by risk.
- Rerun checks only when a later change can affect their result. Do not repeat the full suite only for a rebase or a merge of unrelated `main` changes. The lead coordinates one full suite run for justified cross-cutting changes, integration, or release, while keeping required repository checks.
- Never use `--no-build` on existing build output to verify changed source.
- For each changed command, check stdout, stderr, and the exit code on both success and failure.
- When a CLI workflow changes, update the affected skill examples and run them against the CLI; covered automated evidence may satisfy this without repetition.
