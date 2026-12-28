# Worlds, scenes and sublevels

Read this before exporting a World, a BlueprintGeneratedClass scene or a streaming sublevel as USDA.

## World and class scenes

Inspect the package and select the exact World or BlueprintGeneratedClass ID. Run `cue4x export "$world" --format usda --output ./scene` or `cue4x export "$class" --format usda --output ./scene` without `--lod`. Add `--materials` for static mesh preview bindings including component overrides. Null slots use mesh defaults. Keep the primary, meshes, material layers and PNGs together.

Expect persistent-level StaticMeshActor roots and Landscape proxies or a static class default root only.

## Streaming sublevels

To export only a traditional direct sublevel, inspect the parent map package and use the LevelStreamingAlwaysLoaded ID for the intended instance. Check its `WorldAsset` and `LevelTransform` with inspect, then run `cue4x export "$world" --format usda --streaming-level "$link" --output ./sublevel`. Use separate directories for different instances.

Nested levels, partition cells and construction scripts are outside this scope. If a mesh is missing, mount its package and select fresh IDs.
