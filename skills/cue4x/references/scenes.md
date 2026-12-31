# Worlds, scenes and sublevels

Read this to locate actors or export a World, a BlueprintGeneratedClass scene or a streaming sublevel as USDA.

## Actor placement without geometry

For [landscape batches](terrain.md), reuse each actor export across instances. Convert standalone GLB or USDA positions to UE centimeters before applying the actor and level transforms.

Inspect the package for the World object ID. Run `cue4x placements "$world"` or collect World IDs and run `cue4x placements --ids-file worlds.txt --limit 100`. Follow `next` even on empty pages. Check `partial` and each row's `code`. Join `actor` and `root` to inspect results by ID. Duplicate names are common.

For one direct instance run `cue4x placements "$world" --streaming-level "$link"`. Keep `streamingLevel` with `actor` to distinguish repeated instances. Apply the root `transform` then `levelTransform` in Unreal centimeters. Check `cue4x schema placements` for quaternion order and defaults. This reports unattached actor roots only. Mesh availability and child instance transforms require separate checks.

## World and class scenes

Inspect the package and select the exact World or BlueprintGeneratedClass ID. Run `cue4x export "$world" --format usda --output ./scene` or `cue4x export "$class" --format usda --output ./scene` without `--lod`. Add `--materials` for static mesh preview bindings including component overrides. Null slots use mesh defaults. Keep the primary, meshes, material layers and PNGs together.

Expect persistent-level StaticMeshActor roots and Landscape proxies or a static class default root only.

## Streaming sublevels

To export only a traditional direct sublevel, inspect the parent map package and use the LevelStreamingAlwaysLoaded ID for the intended instance. Check its `WorldAsset` and `LevelTransform` with inspect, then run `cue4x export "$world" --format usda --streaming-level "$link" --output ./sublevel`. Use separate directories for different instances.

Nested levels, partition cells and construction scripts are outside this scope. If a mesh is missing, mount its package and select fresh IDs.
