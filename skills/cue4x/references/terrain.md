# Place and preview landscape tiles

## Select by actor and instance

Use a private job directory outside the mount. Check `cue4x schema placements` and `cue4x schema export` for the installed version. Keep page diagnostics and receipts as in [Batch exports](batches.md).

1. Run `cue4x search '.umap' --limit 100` with `--under` for the desired scope. Follow every `next` via `--cursor`. Write package IDs to `packages.txt`. Run `cue4x inspect --ids-file packages.txt --limit 10`. Page the list and each truncated package individually. Collect **all** World IDs in `worlds.txt` and candidate Landscape and LandscapeStreamingProxy IDs per package.
2. For placement alone run `cue4x placements --ids-file worlds.txt --limit 100` and stop before export. Include [direct instances](scenes.md) as needed. Save the combined successful terrain rows from all pages as a JSON array in `pages.json`. Resolve any missing candidates, row errors and partial coverage. Retain each (id, streamingLevel, actor) instance once. Write distinct selected actor IDs to `actors.txt`.
3. Batch inspect those actors. For each, follow LandscapeComponents using its returned selector, e.g. `cue4x inspect "$actor" --at /2` when its `at` is /2. Batch inspect referenced IDs. Check each ComponentSizeQuads against NumSubsections × SubsectionSizeQuads. Record RelativeLocation, SectionBaseX/Y and placement scales per tile. Use verified defaults for omitted properties. One component spans **quads + 1** samples. Use component IDs for individual tiles or actor IDs for complete rectangular mosaics. Combining both duplicates faces.
4. For a preview run `cue4x export --ids-file actors.txt --format heightmap --output png --manifest png.jsonl`. For full meshes use `cue4x export --ids-file actors.txt --format glb --output full --manifest full.jsonl`. Reconcile every requested ID, written flag, path and byte count. Join each successful ID to every matching placement actor. Compare transformed corners and shared edges before welding.

## Merge in one frame

Standalone meshes include component relative location. Recover UE centimeters from GLB meters (x,y,z) as 100 × (x,z,y), or from USDA as (x,−y,z). Apply actor transform then levelTransform, each scale → quaternion rotation → translation. Convert the result back once to (X,Z,Y)/100 for GLB or (X,−Y,Z) for Z-up USDA. Preserve winding when returning to the same basis with positive scales. Reverse it for a reflection. World USDA already instances its sidecars.

For unsigned 16-bit PNG sample h, UE local Z is (h − 32768)/128 cm before adding component Z. With zero offset, GLB local Y is (h − 32768)/12800 m. Compare by grid coordinates since mesh vertex order can vary.

## Sample to a Z-up OBJ

Save as `preview.py` alongside the job files. Run `python preview.py 4 > preview.obj` in a UTF-8 shell with Python 3 and Pillow. This example assumes one rectangular component per actor with unit component scale, zero component rotation and offset. For other origins supply `offset` (component RelativeLocation in UE cm) on each saved row. For a dense actor mosaic use the location at minimum section X/Y after verifying contiguous unit spacing and common Z. Split irregular layouts into components and join each receipt through its owner.

```python
import json, sys
from pathlib import Path
from PIL import Image

def axis(size, step):
    if step < 1 or size < 2:
        raise ValueError("invalid stride or dimension")
    return [*range(0, size - 1, step), size - 1]

def cross(a, b):
    x, y, z = a
    i, j, k = b
    return y*k-z*j, z*i-x*k, x*j-y*i

def place(point, transform):
    scaled = [v*s for v, s in zip(point, transform["scale"])]
    x, y, z, w = transform["rotation"]
    t = [2*v for v in cross((x, y, z), scaled)]
    return [v + w*u + r + d for v, u, r, d in
            zip(scaled, t, cross((x, y, z), t), transform["translation"])]

paths = {}
for line in Path("png.jsonl").read_text("utf-8-sig").splitlines():
    row = json.loads(line)
    if not row["written"] or row["id"] in paths:
        raise ValueError(row["id"])
    paths[row["id"]] = row["path"]

vertices, faces, edges = {}, [], []
for row in json.loads(Path("pages.json").read_text("utf-8-sig")):
    with Image.open(paths[row["actor"]]) as image:
        if image.mode not in ("I;16", "I"):
            raise ValueError(image.mode)
        step = row.get("step", int(sys.argv[1]))
        xs, ys = (axis(n, step) for n in image.size)
        dx, dy, dz = row.get("offset", [0, 0, 0])
        grid = []
        for y in ys:
            line = []
            for x in xs:
                p = (x + dx, y + dy, dz + (image.getpixel((x, y)) - 32768)/128)
                world = place(place(p, row["transform"]), row["levelTransform"])
                key = tuple(round(v, 5) for v in world)
                line.append(vertices.setdefault(key, len(vertices) + 1))
            grid.append(line)
        edges.append(dict(top=grid[0], bottom=grid[-1],
                          left=[r[0] for r in grid], right=[r[-1] for r in grid]))
        for upper, lower in zip(grid, grid[1:]):
            for a, b, c, d in zip(upper, upper[1:], lower, lower[1:]):
                faces.append((a, b, d, c))

for i, side, j, other in json.loads(Path("seams.json").read_text()):
    a, b = edges[i][side], edges[j][other]
    if a != b and a != b[::-1]:
        raise ValueError(f"seam mismatch {i}:{side} {j}:{other}")

for x, y, z in vertices:
    print("v", x, -y, z)
for a, b, d, c in faces:
    print("f", a, d, b)
    print("f", a, c, d)
```

List expected full-edge neighbors in `seams.json` by zero-based placement row and PNG side, e.g. `[[0,"right",1,"left"]]` or `[]` for one tile. Use positive scales and a single surface. The script welds equal transformed samples rounded to five decimals in cm. Check stride 1 first for equal-density edges. For different spacing choose per-row `step` values yielding the same world spacing and endpoints, e.g. 4 and 2 for scales 50 and 100. Check all common source samples too. If edge sequences differ, resample both to a common world grid or triangulate the finer boundary into the coarse side before merging. Partial overlaps need explicit subdivision.

## Check the preview

On the UE5.8 Landscape fixture, placements returned one row without geometry. The PNG used 5,120 bytes and the GLB 492,432 bytes. Stride 4 retains indices 0,4,…,60,63 on both axes (289 of 4,096 vertices). Explicit actor GLBs at default, `--lod 0` and `--lod all` matched byte for byte. `--lod 1` returned `not_found` (3). LOD selects existing levels. Sampling here reduces preview geometry after PNG export.

For a synthetic seam test use two flat PNGs filled with 32768, two distinct actor receipts and the right-to-left seam above. Start with identity placements. Set actor scales to [50,50,2] and [100,100,2], dimensions to 6×7 and 3×4, and the second translation to [250,0,0]. Steps 2 and 1 give 24 welded vertices spanning X=0…450 cm. Steps 4 and 2 give 12 with the same bounds. Moving the second actor by 1 cm must fail the seam check.
