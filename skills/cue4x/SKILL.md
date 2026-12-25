---
name: cue4x
description: Use Cue4X to search authorized Unreal Engine archives, inspect packages and references, compare numbered textures, preview short audio clips, and export selected images or audio.
---

# Cue4X

Start with the user's authorized data directory, build information, target and allowed output location. Ask for missing inputs. Never scan for installations, import FModel settings or fetch data automatically. Keep game data read-only. Keep configuration, caches and output outside that tree. Use private local files for authorized keys. Omit secrets, private paths and sensitive content from transcripts and reports. Keep previews and exports local unless sharing is explicitly authorized.

Get this skill from the Cue4X GitHub checkout under `skills/cue4x`. Before the first release use the source build. Once Windows x64 releases are available, follow the [README](https://github.com/KitsuneX07/Cue4X#Windows-x64-installation) for a verified portable ZIP or run `.\install.ps1` from the reviewed checkout to install or upgrade on request. Use `-Version 1.2.3` for a specific release. Wait for jobs to finish first.

Use the user's CLI executable. In a source checkout follow the README build steps and substitute `dotnet run --no-build --project src/Cue4X.Cli --` for `cue4x` from the repository root. Use absolute paths when changing working directories. Check `cue4x --help` for available operations and query the live contract (for example, `cue4x schema search`) before choosing arguments, projections or conversions. Parse JSON stdout even on failure, read stderr diagnostics separately and check the exit code.

## Establish coverage

1. Search the offline preset catalog by title or known engine version. For example, `cue4x games search UE4_27` looks up a version. Prefer a matching specialized ID. Fall back to a generic preset only with evidence for that engine version. Resolve ambiguous builds with the user.
2. Use an authorized profile confined to the supplied root or write a private temporary JSON file with `root` and the exact returned `game` ID. Relative inputs resolve beside that file. Add local `mappings` and `keysFile` paths only as supplied. Run `cue4x profile check ./demo.json` offline, substituting your file. Set CUE4X_PROFILE to its absolute path for subsequent calls in this task.
3. Run `cue4x info` to test the actual mount. Check mounted archives, loose files, unavailable sources, mappings and version. If loading fails, verify the preset, companion files and authorized inputs before proceeding. Search sees effective paths after patch overrides. Ambiguous paths can be omitted. Report skipped sources and conflicts even on empty pages. An incomplete mount cannot establish absence.

## Narrow the selection

For counts and indexed bytes use `cue4x search Shield --group directory`. Narrow by path before reading export metadata with `cue4x search Shield --scan exports --group type`. Decode only when needed, for example `cue4x search Shield --scan properties --property Score --value 41`. Recheck the returned object ID and at with inspect. Check partial and scan coverage before inferring absence. Narrow incomplete scans and use --async for slow pages.

Translate the user's concept into likely path fragments and synonyms yourself. Start with a small package page such as `cue4x search Shield --limit 5`. Browse immediate children or narrow by directory before widening the query. Follow `next` with the same options and cursor until enough evidence is available. Pass each returned ID unchanged as one quoted argument. On stale IDs or cursors, recheck the mount, restart discovery and confirm the selection again.

Inspect a matching package ID to distinguish exports by type, name and slot, including duplicate names. Inspect an object ID for specific properties, paging or drilling into a value as needed. Follow outgoing links there. For incoming dependencies use `refs` on the package ID. Report scanned and skipped counts with the results. Only indexed IoStore package imports count here. Soft references and property-level usage require separate evidence. An unsupported index leaves incoming usage unknown.

## Choose and export

- For a legacy package ID from search, run `cue4x export "$package" --format metadata --output ./meta`. Read the receipt path for the summary and ordered imports and exports. Match negative indices to imports and positive indices to exports. Use the export ID for properties. IoStore returns `unsupported`.
- For full properties, run `cue4x search Shield` and `cue4x inspect "$package"` with a returned package ID. Run `cue4x export "$package" "$object" --format json --output ./out` with that ID and a chosen export ID, or pass just the selection you need. Parse the files at the receipt paths. Match objects by ID and slot, keep duplicate properties in order and read table rows or entries under `table`. Follow references separately.

- To preserve mounted bytes, search for a package or standalone file. For example, run `cue4x search Set` and `cue4x search LICENSE --kind file`, then `cue4x export "$package" "$file" --format raw --output ./out` with the returned IDs. Verify all available companions in `artifacts`, primary first. On failure check for published companions and retry the failed group in a fresh directory.

- Preview a short list of Texture2D object IDs together. Open the returned local image with your image viewer and judge the visual match yourself. Map the requested printed number to the same response's item by `number`, checking for failures. Keep gaps in numbering. If you cannot see the image or the choice is ambiguous, ask for a number from that sheet. Use the selected Texture2D object ID as `$object`. Run `cue4x export "$object" --format png --output ./out` for lossless RGBA. For smaller lossy images with alpha use `cue4x export "$object" --format webp --quality 80 --output ./out`. Choose default WebP for lossless visible colors, TGA for RLE with alpha, or JPEG when transparency can be discarded.
- Select a MaterialInstanceConstant object ID from inspect as `$material`. Run `cue4x export "$material" --format material --output ./params` to trace global overrides to their source instances. For PNGs run `cue4x export "$material" --format material-png --output ./out`. Match texture values to object IDs and file names to artifacts. Count shared paths once. Use JSON for property tags and refs for dependencies. Report the instance overrides separately from shader behavior.

- From inspect, select a Skeleton object and an AnimSequence referencing it. Run `cue4x export "$skeleton" --format pskx --output ./out` and `cue4x export "$sequence" --format psa --output ./out`. For UEFormat use `uemodel` and `ueanim` respectively. Check both receipts. Sequences require raw tracks for every bone. For `missing_skeleton` check the mounted skeleton package. For `codec_unavailable` check the sequence's decoding dependencies.
- For a StaticMesh or SkeletalMesh, use the exact object ID from inspect. Run `cue4x export "$mesh" --format glb --output ./out` for the highest available conventional LOD. Check the returned path and bytes. Material and texture dependencies are omitted.
- For a non-streaming SoundWave use its inspected object ID. For a standalone WAV or Ogg use the file ID from a file search. Check for mono or stereo PCM16 or Vorbis support. For a short sample, run `cue4x preview "$track" --duration-ms 1000` with one returned ID. Check the ID, sample rate, channels, frame count and actual duration. Short clips end early. Read the temporary WAV at the returned path promptly and avoid starting playback. For a permanent export, choose `audio` to preserve the payload in an .audio file or `wav` for PCM16 playback. Report unsupported codecs or damaged inputs.
- For a bounded recursive raw copy, take the version from a current package ID and run `cue4x export --folder "${version}:Fixture/Content" --format raw --output ./tree`. For exact selections put up to 100 IDs in ids.txt, one per line. Run `cue4x export --ids-file ids.txt --format json --output ./many --async`, poll `cue4x jobs status "$job"`, then read `cue4x jobs result "$job" --limit 20` through resultNext. Reconcile canceled work against member receipts and retry only failed or unattempted IDs.
- Give export a fresh output directory. Verify each successful ID, written flag, path and byte count against the file. On partial success (6), retain successes and isolate failed IDs by code. For an occupied path, retry only the failed selection in a fresh directory. Require explicit permission to overwrite. Stop if correction needs new inputs. Report what was written and what failed.

## Background search

For a slow search, submit one page with `cue4x search --async` and keep its job ID. The local daemon must be available. Poll `jobs status` with that ID at intervals, cancel unwanted work with `jobs cancel`, and read completed pages with `jobs result`. Follow `resultNext` within that snapshot. Use `next` on a new search with the original filters to advance through the mount. Wait on pending jobs. If the daemon loses the job or it expires, verify the profile and resubmit only if still needed.

## Compare installations

With CUE4X_PROFILE set, run `cue4x snapshot before.json` outside the game directory before an update. Keep that private file. When the update finishes, run `cue4x diff before.json --limit 1`. Read totals once and follow next with --cursor. Each live page hashes all effective files and package companions. For many pages run `cue4x snapshot after.json` and use `cue4x diff before.json --to after.json` offline. Use jobs status and jobs result for live --async scans. Use only currentId from live rows for follow-up. Check installation completeness and recover missing archives before reporting removals.
