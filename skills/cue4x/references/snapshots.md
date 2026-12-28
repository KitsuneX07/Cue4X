# Compare installations

Read this before snapshotting an installation or diffing two inventories after an update or archive change.

With `CUE4X_PROFILE` set, run `cue4x snapshot before.json` outside the game directory before an update. Keep that private file. When the update finishes, run `cue4x diff before.json --limit 1`. Read totals once and follow `next` with `--cursor`. Each live page hashes all effective files and package companions.

For many pages run `cue4x snapshot after.json` and use `cue4x diff before.json --to after.json` offline. Use `jobs status` and `jobs result` for live `--async` scans.

Use only `currentId` from live rows for follow-up. Check installation completeness and recover missing archives before reporting removals.
