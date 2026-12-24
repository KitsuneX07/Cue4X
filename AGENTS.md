# Cue4X

Cue4X helps AI agents find, inspect, and export Unreal Engine assets through a C# CLI and an agent skill.

## Implementation

- Reuse the parser APIs in the pinned `external/CUE4Parse` submodule. Keep Cue4X-specific changes outside it.
- Keep asset operations independent of argument parsing and output formatting.
- Use the skill to teach workflows. Keep command syntax and option details in CLI help.

## CLI contract

- Write JSON or JSONL results to stdout and diagnostics to stderr. Use zero for success and nonzero for failure.
- Return compact summaries by default. Let agents page through large collections and request details by asset identifier.
- Treat field names, types, and exit codes as public interfaces.

## Verification

- For each changed command, check stdout, stderr, and the exit code on both success and failure.
- When a workflow changes, update the affected skill examples and run them against the CLI.
