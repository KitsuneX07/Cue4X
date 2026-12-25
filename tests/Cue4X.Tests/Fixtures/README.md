# Cooked package fixtures

The original Python generator builds both Paks from hardcoded values
and reads no external files. The archives contain no game or engine
assets. Run `python tests/Cue4X.Tests/Fixtures/generate.py` with Python 3.9+
from the repository root to replace both archives deterministically.
Run `dotnet test tests/Cue4X.Tests --filter PackageFixtureTests` to read them
with the pinned CUE4Parse provider using GAME_UE4_27.

Mount Base.pak alone, then add Base_1_P.pak in a fresh provider. Under
Fixture/Content the effective files are Shield and Badge, each with a
.uasset header and .uexp sidecar. Only the two headers identify packages.
The patch replaces both Shield files. Use zero-based export positions.

| Package | Position | Texture name | Base red | Patched red |
| --- | --- | --- | --- | --- |
| Shield | 0 | Shield | 10 | 40 |
| Shield | 1 | Shield | 20 | 50 |
| Badge | 0 | Badge | 30 | 30 |

Each Texture2D has two Score IntProperty tags at array indices 0 and 1
with values red and red + 1. The single uncompressed PF_B8G8R8A8 mip
stores one pixel. An independent PNG reader should return RGBA
(red, 2, 3, 255) at (0, 0) in a 1 x 1 image. The generator writes only
the fields needed by the pinned reader. Unreal Editor round trips are
outside this fixture's scope.

PairWave.pak stores the same impulse as PCM_Main and OGG_Alt in one Duet SoundWave.
Audio.pak uses a mono 8 kHz, 800-frame impulse (16000 then 799 zeros).
Run generate.py with FFmpeg including libvorbis on PATH to rebuild it.
Pulse contains the same inline PCM16 WAV as Click.wav. Impulse.ogg encodes
that signal. Broken.wav lacks four bytes.
Unsupported.wav carries a synthetic WMA format tag for the missing codec case.

`tables/Tables.pak` contains a tagged DataTable with two rows, a DataTable
missing RowStruct, a StringTable with a negative entry count, and a StringTable with long text, metadata, ordered map
references and an integer array. Run generate.py to recreate the samples.

`images/Gradient.pak` contains an original 32×16 BGRA8 Texture2D. Red increases to the right, green downwards and alpha from transparent to opaque across each row. Run `generate.py` to regenerate it.

The generator also writes `mapped/Probe.pak` and an uncompressed version-zero `mapped/Probe.usmap`. The synthetic Probe class has one unversioned IntProperty named Score with value 73.

`blueprints/Multi.pak` holds one synthetic UE4.27 package, `MultiClass`, with three
`BlueprintGeneratedClass` exports (`BP_First_C`, `BP_Second_C`, `BP_Third_C`)
and five `Function` exports with serialized return bytecode (111, 122, 211, 222
and 333). Two `CookedClassMetaData` exports share that name and are owned by the
first and second classes; their class and function metadata differ, including
metadata for the shared function name `Run`. The third class has no metadata.
Functions are never executed. Regenerate with generate.py.

`meshes/Meshes.pak` contains original UE4.27 triangles. Triangle slots 0 and 1
share a name and have 100 and 200 cm edges at the highest LOD and half
those lengths at the lower LOD. Rig has 100 and 50 cm first edges across two inline LODs
and binds its second vertex to tip and the
others to root. Run `dotnet test tests/Cue4X.Tests --filter ExportMesh`
to verify GLB, ActorX, UEFormat and USDA files in both mounting modes.

The materials directory contains original UE4.27 instances and a separate
one-pixel Swatch package. Child overrides Base opacity and inherits roughness,
linear tint and two references to Swatch. Broken and Cycle exercise invalid
and self-referencing parents. Regenerate with generate.py.

`meshes/Motion.pak` contains an original UE4.27 Skeleton (root and tip) and
a one-second AnimSequence with three raw frames. The tip moves from 100 to
105 to 110 cm on X. Slots 2 and 3 omit the skeleton reference and animation
data respectively for dependency checks.

`meshes/Segments.pak` contains the original UE4.27 Rigs package. Move and Step
share a two-bone skeleton. Step adds 20 cm to both tracks. Duo (AnimMontage)
and Pair (AnimComposite) play Move then Step at seconds 0 and 1. Repeat uses
Move twice, Lost has a null second reference and Overlap starts both clips at zero.

`meshes/Packed.pak` reproduces the same motion with UE4.24 constant key
lerp tracks and no raw keys. The second sequence repeats the root index
in its compressed track map to exercise malformed input.

Preview.pak imports Bound.pak from a two-actor Gallery, a Preview_C default root and an Overridden world whose second component has a non-null override sentinel. Painted.pak uses a null first slot and a Base override on two actors respectively, with the same Base override on Painted_C. Mount the materials Paks for preview dependencies.

Scene.pak contains a persistent level with two static actors. Block.pak contains a generated class with a native default root. Both import the same triangle from Tile.pak. Mount those three Paks with GAME_UE4_27 and export Stage and Block_C slot 0 together as USDA. Run `uv run --python 3.12 --with usd-core python verify_scene.py OUT` from this directory to check composition, dependency closure, transforms and topology with OpenUSD.

`embedded/Inside.pak` contains synthetic UE4.27 slots with byte patterns for HDA and SWF,
inline Wwise bank and RIFF records, prefetch and media chunks, empty and unreadable data
and a traversal name. Regenerate with `python tests/Cue4X.Tests/Fixtures/generate.py`.
Only compare exported bytes. These fixtures are not intended for playback or execution.
`embedded/Scripts.pak` contains synthetic UE4.27 `LuaScript` Code slots (Unicode
and ANSI text, compiled Lua bytecode, NUL, empty and missing), `VerseDigest`
DigestCode byte arrays (UTF-8 with BOM, invalid UTF-8, NUL, empty and missing)
and a generic object with a Code property. Scripts are never executed.

`raw/Raw.pak` carries synthetic `.ufont`, `.otf` and `.ttf` byte patterns and an
extensionless `Blob` binary entry (bytes 0-255). Raw export copies these bytes
verbatim; the font entries are not valid fonts and are not parsed or previewed.

documents/Pages.pak contains original UTF-8 and UTF-16 documents, malformed inputs,
TXT and YML text, plain Lua source with Unicode and mixed newlines, compiled Lua
bytecode and non-UTF-8 Lua counterexamples, a version 3 LOCRES with one Menu/Play
entry and a version 2 LOCMETA with two cultures. The generator writes placeholder
key hashes and a UTF-16 translation.

documents/Text.pak contains synthetic text entries for the pinned FModel lazy-text
extensions: UTF-8 Markdown with Unicode slicing boundaries, UTF-16 LE and BE BOM
text, JSON5, Verse, USDA, UPROJECT, UPLUGIN, Python, HTML, CSS, CS, SQL and TSV
sources, a NUL byte counterexample and invalid UTF-8. They are inert data only and
are never executed.

documents/Globals.pak contains a synthetic UE4.27 global cache with one empty shader map
and a shared resource hash, an empty cache, malformed headers and filename controls.

documents/Shaders.pak contains synthetic shader metadata documents only. ShaderTypes.stinfo
has three groups with two, one and zero 64-bit hashes. PakArchive.ushaderbytecode is a
version 2 archive with 20-byte hashes for UE4.27 and pre-5.8 presets, two shader map and
shader entries, two preload entries, three shader indices and nine sentinel code bytes.
PakArchive8.ushadercode is a version 2 archive with 8-byte hashes for UE5.8 and newer.
StoreArchive.ushaderbytecode is version 1 IoStore metadata with 20-byte hashes for UE5.0
through UE5.7. StoreArchive8.ushadercode is version 1 IoStore metadata with 8-byte hashes
for UE5.8 and newer, one chunk ID, two packed shader entries and one shader group entry.
The other entries are empty, truncated, trailing-byte, negative or oversized count,
unsupported-version and shader type data mislabeled as GlobalShaderCache .bin. Pipeline caches use
synthetic PIPECACH headers, TOC metadata and Compute, Graphics or RayTracing descriptors
without shader code: Compute24 (format 24), Graphics28 (format 28, shared GUID),
EmptyCache (format 28, no entries), RayTrace28, Old19 and Future29. Shader.upipelinecache
carries shader type-hash bytes under the target extension as a malformed counterexample.
No entry contains executable code.

`documents/Metadata.pak` contains synthetic standalone metadata documents.
`GameFeatureVersePaths.bin` uses UE5.8/UE6.0 complete type-name tagged properties with two Verse paths (including UTF-16 strings) and `LegacyGameFeatureVersePaths.bin` uses UE4.27 tagged properties. `Dictionary.udic` holds a 40-byte FDictionaryHeader and placeholder payload bytes that are never decompressed or emitted; `ZeroPayload.udic` and malformed variants cover bounds, magic and version checks. Other entries cover empty, bad-magic, wrong-version, truncated, trailing, duplicate, unsupported-property and non-target inputs. No entry executes content or loads an Oodle library.
