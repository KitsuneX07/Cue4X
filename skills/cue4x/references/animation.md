# Skeletal animation

Read this before exporting Skeleton, AnimSequence, PoseAsset, AnimMontage or AnimComposite assets.

## Skeleton and sequence

From inspect, select a Skeleton object and an AnimSequence referencing it. Run `cue4x export "$skeleton" --format pskx --output ./out` and `cue4x export "$sequence" --format psa --output ./out`. For UEFormat use `uemodel` and `ueanim` respectively.

For animation with its skeleton in one file run `cue4x export "$sequence" --format usda --output ./out` without `--lod`. Check each receipt. Select sequences with one raw or decodable UE-compressed track per bone. Check bone transforms separately from curves.

For `missing_skeleton` check the mounted skeleton package. For `codec_unavailable` isolate the source sequence and inspect available compression settings and references. PSA, UEANIM and USDA share the same missing track data check. Audio tools cannot supply animation tracks.

## Pose assets

Select an additive PoseAsset object ID from inspect and run `cue4x export "$pose" --format uepose --output ./out`. Check the receipt and match bone names to the target rig. Non-additive poses return `unsupported`.

## Montages and composites

Select an AnimMontage or AnimComposite object ID from inspect. Run `cue4x export "$montage" --format psa --output ./out` or use `ueanim`. Read every artifact in segment order, including repeated references. For contiguous full clips at a shared frame rate and normal speed, run `cue4x export "$montage" --format usda --output ./out` for one timeline. On `decode_failed` check every sequence reference.
