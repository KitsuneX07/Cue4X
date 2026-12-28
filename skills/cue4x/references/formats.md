# Text, structured and embedded formats

Read this before exporting blueprint pseudocode, export metadata, plain text, Lua, localization, shader or pipeline caches, Verse lookups, Oodle dictionaries, cooked registries or embedded originals.

## Blueprint pseudocode

For Blueprint pseudocode run `cue4x export "$package" --format cpp --output ./code` and read the receipt path. Use a class object ID to isolate one declaration. Treat the result as a partial reconstruction for reading only.

## Package metadata

For a package ID from search, run `cue4x export "$package" --format metadata --output ./meta`. Read the receipt path for the summary and ordered imports and exports.

- For legacy packages match negative indices to imports and positive indices to exports. Use the export ID for properties.
- For `format: "ioStore"`, read the reference kind and raw ID. Follow local Export slots within the export map.
- ScriptImport names come from global metadata. Keep PackageImport hashes for cross-package matching.

## Plain text and Lua

Run `cue4x search Guide --kind file` and use the mounted INI ID in `cue4x inspect "$guide" --offset 300 --length 2`. Continue at `nextOffset`.

Plain text extensions from the pinned FModel text dispatch (for example TXT, INI, CSV, TSV, YAML, YML, XML, MD, LOG, CFG, JSON5, VERSE, USDA, UPROJECT, UPLUGIN, PY, JS, HTML, CSS, CS, SQL) and plain Lua source (`.lua` or `.luac`) are inert text; the reader rejects NUL bytes and invalid encoding, and compiled Lua bytecode defaults to `unsupported`.

For plain standard Lua 5.3 x64 bytecode on Windows x64, use the same inspect command for pseudocode only with a trusted local FModel-compatible `unluac.dll` configured by absolute path in `CUE4X_UNLUAC` before daemon startup. Restart the daemon after changes. Obtain explicit user approval before any installation and verify provenance first. If declined or unavailable, report `unsupported` and preserve bytes with raw. A failed conversion returns `decode_failed`. Save original bytes with raw.

## JSON, localization and shader archives

For structured data run `cue4x search Options --kind file`, then `cue4x inspect "$options" --limit 1` and follow returned selectors such as `cue4x inspect "$options" --at /1`. Use `cue4x export "$options" --format json --output ./out` for JSON, LOCRES, LOCMETA, shader metadata or pipeline caches. Read translations by namespace and key at the receipt path.

- For GlobalShaderCache BIN files, treat `declaredResourceCount` as a header claim only (`headerOnly` is true). Use raw for the body.
- For `.stinfo` read `data`.
- For `.ushaderbytecode` or `.ushadercode` read `serializedShaders` metadata without expecting shader code bytes.
- For `.upipelinecache` format versions 20–28 read `header`, `toc.entries` and `psos` (`compute.shader` or `graphics` descriptors); versions outside that range, UE5.8+ formats and caches containing RayTracing entries return `unsupported`, while malformed headers, counts, offsets or truncation return `decode_failed`. No mappings, keys or companion files are needed; hashed names stay hexadecimal.
- Use raw to preserve a shader archive, type-hash file or pipeline cache, and check `unsupported` or `decode_failed` diagnostics for other versions or malformed inputs.

## Verse path lookup

For a Verse path lookup, run `cue4x search GameFeatureVersePaths --kind file`, then `cue4x inspect "$lookup"` and `cue4x export "$lookup" --format json --output ./out`. Read `version`, `versePathToGfpMap` and each `gfpInfoMap` entry (`GfpUri`, `Dependencies`, `ImplicitDependencies`); property tags follow the profile preset, and duplicate keys, malformed tags, trailing bytes, bad magic and unsupported property types fail without executing content.

## Oodle dictionary

For an Oodle dictionary header, search for the mounted `.udic` name, then inspect and export it as JSON to read `magic`, `dictionaryVersion`, `oodleMajorHeaderVersion`, `hashTableSize`, `dictionaryData` and `compressorData` offset/length records; payload bytes are never decompressed or included and no Oodle library is loaded. Use raw to preserve either file.

## Cooked registries and binary config

With `GAME_UE4_27`, run `cue4x search SampleAssetRegistry --kind file` and use the returned file ID in `cue4x inspect "$registry" --at /1/0/4` and `cue4x export "$registry" --format json --output out`. Follow dependency indices inside the document. Cooked v24 registries with filtered editor data and ANSI tags use the same fields under `GAME_UE5_8` and `GAME_UE6_0`. Search separately for mounted IDs.

For `cue4x search SampleBinaryConfig --kind file`, run `cue4x inspect "$binary"` and `cue4x export "$binary" --format json --output out`. Read `KnownFiles.Branches` in the saved file. All three profiles accept the ten-branch layout. Use raw for unsupported layouts.

## Full properties

For full properties, run `cue4x search Shield` and `cue4x inspect "$package"` with a returned package ID. Run `cue4x export "$package" "$object" --format json --output ./out` with that ID and a chosen export ID, or pass just the selection you need. Parse the files at the receipt paths. Match objects by ID and slot, keep duplicate properties in order and read table rows or entries under `table`. Follow references separately.

## Embedded originals

For embedded originals, run `cue4x search Toolbox` then `cue4x inspect "$package"`. Pass the exact slot to `cue4x export "$object" --format embedded --output ./exact` or collect all applicable slots with `cue4x export "$package" --format embedded --output ./out`. Match each artifact by owner ID and index.

Treat HDA, SWF, SvgAsset SVG and Wwise payloads as opaque bytes. For typed LuaScript and VerseDigest objects, extract `NAME.lua` from the `Code` text field as UTF-8 or `NAME.verse` from valid UTF-8 `ReadableCode` bytes; non-text input fails without writing and generic `Code` properties are not guessed. Check partial receipts before retrying in a fresh directory.

## Preserve mounted bytes

To preserve mounted bytes, search for a package or standalone file. For example, run `cue4x search Set` and `cue4x search LICENSE --kind file`, then `cue4x export "$package" "$file" --format raw --output ./out` with the returned IDs. Verify all available companions in `artifacts`, primary first. On failure check for published companions and retry the failed group in a fresh directory.
