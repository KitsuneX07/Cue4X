# Meshes, terrain and groom

Read this before exporting StaticMesh, SkeletalMesh, SplineMesh, GeometryCollection, Skeleton attachment points, Landscape terrain or Groom assets as glTF, USDA, PSKX, PSK or UEModel.

## Static and skeletal meshes

For a StaticMesh or SkeletalMesh, use the exact object ID from inspect.

- Run `cue4x export "$mesh" --format glb --output ./out` for the highest conventional LOD.
- Use `cue4x export "$mesh" --format usda --lod 1 --output ./out` for a source index.
- Use `cue4x export "$mesh" --format uemodel --lod all --output ./out` for separate files.
- ActorX uses `pskx` for static meshes and `psk` for skinned meshes up to 65,536 vertices per level. Leave `--lod` off standalone skeletons.
- Check each path and byte count in `artifacts` when present, primary first then lod. Retry failed IDs in a fresh directory.
- For bound preview materials run `cue4x export "$mesh" --format usda --materials --lod 0 --output ./bound`. Keep material layers and PNGs beside the model. Dependencies are omitted by default.

## Sockets and attachment points

To retain attachment points, run `cue4x export "$mesh" --format usda --sockets --output ./attachments` or choose PSKX for static and PSK for skinned meshes. For a standalone Skeleton use `cue4x export "$skeleton" --format pskx --sockets --output ./attachments`. UEModel carries sockets on skinned meshes and skeletons. A mesh may have zero sockets.

## Morph targets

For skeletal blend shapes, run `cue4x export "$mesh" --format usda --morph-targets --lod 0 --output ./out`. Each requested LOD needs usable deltas.

## Nanite

For a StaticMesh with Nanite, run `cue4x export "$mesh" --format glb --nanite first --lod all --output ./out`. Check the primary `.Nanite.glb` before the conventional LOD files. Choose `last` to reverse group order or `only` without `--lod` for Nanite alone.

## Geometry collections and spline meshes

For a GeometryCollection object, export the conventional LOD with GLB, USDA, PSKX or UEMODEL. The mesh already includes piece transforms. Omit `--nanite` and `--sockets`.

For a bent mesh select the exact SplineMeshComponent ID from inspect and use the static mesh workflow without sockets or Nanite options. Standalone points are component-local. Export its World for scene placement.

## Terrain

For several tiles, [join placements and sample heightmaps](terrain.md) before choosing full geometry. Verify each actor's component dimensions and scale. Use `--lod` to select stored levels.

For terrain, inspect the map and select the Landscape proxy or LandscapeComponent object ID. Run `cue4x export "$terrain" --format glb --output ./out` for geometry with component relative location. Use `--format heightmap` for raw 16-bit heights or `--format weightmap` for allocated layers. Match each weight PNG to its artifact `source`. Apply actor placement separately.

## Groom

For a GroomAsset, take the object ID from inspect and run `cue4x export "$groom" --format abc --output ./out` for cooked strands and guides together. Omit `--lod`. Groom bindings have no writer.
