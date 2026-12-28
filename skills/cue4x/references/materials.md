# Materials and material instances

Read this before exporting a Material or MaterialInstanceConstant as USDA, PNG or parameter JSON, or diagnosing material export failures. For mesh bindings use static or skeletal USDA, compare the same LOD without `--materials` and inspect each referenced material separately.

## Material instance parameters

Select a MaterialInstanceConstant object ID from inspect as `$material`. Run `cue4x export "$material" --format material --output ./params` to trace global overrides (including Boolean static switches with an explicit override flag) to their source instances.

For PNGs run `cue4x export "$material" --format material-png --output ./out`. For a Material or MaterialInstanceConstant preview run `cue4x export "$material" --format usda --output ./preview`. Keep the PNGs beside the stage.

Inspect `inputs:ue` for unmapped parameters before assigning texture channels. Match texture values to object IDs and file names to artifacts. Count shared paths once. Use JSON for property tags and refs for dependencies. Report the instance overrides separately from shader behavior.

## Diagnosing unsupported or missing materials

For material `unsupported` check the object type first. Base Material accepts USDA. For instances check global overrides, parents and Texture2D references even for parameter JSON. Compare JSON success with PNG failure to narrow the extra image and write steps. For `not_found` check the slot and referenced targets.
