# Use CUE4Parse presets and keep FModel optional

Two games on the same engine version can serialize data differently. Use the pinned CUE4Parse preset catalog and honor the selected preset, including game-specific behavior. Accept compatible FModel settings and data through explicit [game profiles](../game-profiles.md) so agents can reuse community knowledge on machines without FModel.

## Maintenance

Review upstream changes and advance the submodule pin through tested pull requests. Compare preset names and rerun affected parsing fixtures before upgrading. Report renamed or missing presets instead of silently substituting a generic engine version.

When upstream lacks support, first try a profile override. If that cannot express the difference, isolate the smallest game-specific adaptation in Cue4X with a regression fixture. Recheck it on upstream upgrades and retire it when the upstream implementation passes the same test.
