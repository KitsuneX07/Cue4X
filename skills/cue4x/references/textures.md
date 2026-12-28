# Textures, sprites and images

Read this before previewing or exporting Texture2D objects, floating-point textures, PaperSprite or PaperFlipbook assets and standalone image files. Read the CLI help and `cue4x schema` for format names and options.

## Preview shared cache

Read temporary PNG and WAV paths promptly. Each new preview write cleans up matching preview files in the shared cache. Files older than 24 hours by modification time can linger until then, and even recent files can be evicted to fit the new preview within 256 MiB. Use `export` with a separate output directory for assets you want to keep.

Read image fields with `cue4x schema preview` and check import scope with `cue4x schema refs`.

## Sprites and flipbooks

Inspect the package and select the exact PaperSprite or PaperFlipbook object ID. Keep referenced sprites and atlas textures mounted.

- Run `cue4x export "$object" --format png --output ./out` for a static sprite crop or a single animated PNG for a flipbook. Check the animation in an APNG reader.
- Use `cue4x export "$object" --format webp --output ./out` for a static sprite crop or animated WebP.
- Use `cue4x export "$object" --format gif --output ./out` for a flipbook with palette colors and binary transparency.
- Omit mip selection.

## Floating-point textures

For floating-point texture objects, use `cue4x export "$object" --format hdr --output ./out --mip all` to preserve highlights in Radiance RGBE. Select individual levels if smaller mips fall below eight pixels wide. BC6H only decodes to eight bits.

## Standalone image files

Find standalone PNG, JPG, JPEG, BMP or SVG images with `cue4x search Alpha.png --kind file` (substitute the filename). Use the returned file ID as `$image` in `cue4x preview "$image"` or mix it with texture object IDs on one sheet.

- Run `cue4x export "$image" --format png --output ./out` for conversion.
- Use `cue4x export "$image" --format raw --output ./raw` for original bytes.
- Omit mip selection.

## Preview sheets

Preview image object IDs together. Each number shows one image at the first available mip. Expect a PaperSprite crop, the first PaperFlipbook key frame, Texture2DArray slice 0 or a TextureCube panorama. Use export to inspect additional frames or slices.

Open the returned local image with your image viewer and judge the visual match yourself. Map the requested printed number to the same response's item by `number`, checking for failures. Keep gaps in numbering. If you cannot see the image or the choice is ambiguous, ask for a number from that sheet. Use the selected Texture2D object ID as `$object`.

## Texture export formats

- Run `cue4x export "$object" --format png --output ./out` for lossless RGBA.
- For smaller lossy images with alpha use `cue4x export "$object" --format webp --quality 80 --output ./out`.
- Choose default WebP for lossless visible colors, TGA for RLE with alpha, or JPEG when transparency can be discarded.

## Mips, arrays, cubes and UDIM

Run `cue4x export "$object" --format png --mip all --output ./levels` for every available texture level. For virtual Texture2D and UDIM, preview the first available level with `cue4x preview "$object"`. Only complete, single-layer raw GPU tile grids matching the mip dimensions are available. Check the receipt before requesting `--mip 1` because small tail levels can be unsupported. Match files by artifact mip and slice. Texture2DArray writes each slice separately and TextureCube produces a panorama per level. Retry failed IDs in a fresh directory.
