using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Exports.Animation;
using CUE4Parse.UE4.Objects.Engine.Animation;
using CUE4Parse_Conversion;
using CUE4Parse_Conversion.Animations;
using CUE4Parse_Conversion.Dto;
using CUE4Parse_Conversion.Formats.Animations;
using CUE4Parse_Conversion.Formats.Meshes;
using CUE4Parse_Conversion.Formats.PoseAsset;
using CUE4Parse_Conversion.Options;
using CUE4Parse_Conversion.PoseAsset;
using CUE4Parse_Conversion.Writers.ActorX.Structs.Animations;

namespace Cue4X.Core;

internal static class RigExport
{
    internal static byte[] Pose(UObject obj, ExportOptions options)
    {
        if (obj is not UPoseAsset asset) throw new SelectionError("unsupported");
        var container = asset.PoseContainer;
        if (container == null) throw new SelectionError("decode_failed");
        if (!asset.bAdditivePose) throw new SelectionError("unsupported");
        if (container.Poses is not { Length: > 0 } poses || container.GetPoseNames().Count() != poses.Length ||
            poses.Any(pose => pose.CurveData.Length != container.Curves.Length) ||
            !asset.TryConvert(out var converted) || converted.Poses.All(pose => pose.Keys.Count == 0) ||
            converted.Poses.Where((pose, i) => pose.Keys.Count != poses[i].LocalSpacePose.Length).Any())
            throw new SelectionError("decode_failed");
        return new UEFormatPoseFormat().Build(obj.Name, obj.GetPathName(), options, converted).Data;
    }

    internal static byte[] Encode(UObject obj, string format, ExportOptions options)
    {
        if (obj is USkeleton skeleton && format is "pskx" or "uemodel")
        {
            using var dto = new SkeletonDto(skeleton, options);
            if (options.SocketFormat == ESocketFormat.Socket) MeshExport.ValidateSockets(dto, format);
            if (dto.Bones.Length == 0) throw new SelectionError("decode_failed");
            IMeshExportFormat writer = format == "pskx" ? new ActorXMeshFormat() : new UEFormatMeshFormat();
            return writer.BuildSkeleton(obj.Name, obj.GetPathName(), options, dto).Single().Data;
        }
        if (obj is not UAnimSequence sequence || format is not ("psa" or "ueanim" or "usda"))
            throw new SelectionError("unsupported");
        if (sequence.Skeleton == null || !sequence.Skeleton.TryLoad<USkeleton>(out var rig))
            throw new SelectionError("missing_skeleton");
        Validate(sequence, rig, format);
        return Build(sequence, format, options, rig.ConvertAnims(sequence)).Single().Data;
    }

    internal static Artifact WriteSegments(UAnimCompositeBase asset, string format, ExportOptions options,
        string id, string path, string directory, string root, bool overwrite, HashSet<string> paths, CancellationToken token)
    {
        if (asset.Skeleton == null || !asset.Skeleton.TryLoad<USkeleton>(out var rig))
            throw new SelectionError("missing_skeleton");
        FAnimSegment[] segments = asset switch
        {
            UAnimMontage montage => montage.SlotAnimTracks.SelectMany(slot => slot.AnimTrack.AnimSegments).ToArray(),
            UAnimComposite composite => composite.AnimationTrack.AnimSegments,
            _ => throw new SelectionError("unsupported")
        };
        if (segments.Length == 0) throw new SelectionError("decode_failed");

        // ConvertAnims silently skips unresolved references. Check every occurrence before publishing.
        var end = 0f;
        foreach (var segment in segments)
        {
            token.ThrowIfCancellationRequested();
            if (segment.AnimReference == null || !segment.AnimReference.TryLoad<UAnimSequence>(out var clip))
                throw new SelectionError("decode_failed");
            if (clip.Skeleton == null || !clip.Skeleton.TryLoad<USkeleton>(out var skeleton) || skeleton != rig)
                throw new SelectionError("missing_skeleton");
            Validate(clip, rig, format);
            // The USD writer samples the first active sequence and ignores trims, rates and loops.
            if (format == "usda")
            {
                if (!float.IsFinite(segment.StartPos) || segment.StartPos != end ||
                    segment.AnimStartTime != 0 || segment.AnimEndTime != clip.SequenceLength ||
                    segment.LoopingCount != 1 || segment.GetValidPlayRate() != 1)
                    throw new SelectionError("unsupported");
                end = segment.StartPos + segment.AnimEndTime;
            }
        }

        var set = asset.ConvertAnims();
        if (set.Sequences.Count != segments.Length) throw new SelectionError("decode_failed");
        if (format == "usda")
        {
            var fps = set.Sequences[0].NumFrames / set.Sequences[0].AnimEndTime;
            if (set.TotalAnimTime != end || !float.IsFinite(end * fps) || end * fps >= int.MaxValue ||
                set.Sequences.Any(seq => seq.NumFrames / seq.AnimEndTime != fps))
                throw new SelectionError("unsupported");
        }
        var files = Build(asset, format, options, set);
        if (files.Count != (format == "usda" ? 1 : segments.Length)) throw new SelectionError("decode_failed");
        var outputs = files.Select((file, index) =>
        {
            var name = Path.GetFileNameWithoutExtension(path) + file.NameSuffix + "." + format;
            var destination = Path.Combine(directory, name);
            if (name.Length > 255 || index > 0 && (!paths.Add(destination) || AssetExport.Linked(destination)))
                throw new SelectionError("invalid_argument");
            return new RawExport.Output(destination, () => file.Data, "sequence", Index: files.Count > 1 ? index : null);
        }).ToArray();
        return RawExport.Publish(id, outputs, directory, root, overwrite, token);
    }

    private static void Validate(UAnimSequence sequence, USkeleton rig, string format)
    {
        var raw = sequence.RawAnimationData.Length > 0;
        if (!raw)
        {
            if (sequence.CompressedDataStructure == null) throw new SelectionError("codec_unavailable");
            if (sequence.CompressedDataStructure is not FUECompressedAnimData data)
                throw new SelectionError("unsupported");
            var stride = data.KeyEncodingFormat == AnimationKeyFormat.AKF_PerTrackCompression ? 2 : 4;
            if (data.CompressedTrackOffsets.Length != rig.BoneCount * stride)
                throw new SelectionError("decode_failed");
        }

        // The pinned converter asserts one raw track per bone before reading keys.
        var map = sequence.GetTrackMap();
        if (sequence.NumFrames <= 0 || !float.IsFinite(sequence.SequenceLength) || sequence.SequenceLength <= 0 ||
            (raw && sequence.RawAnimationData.Length != rig.BoneCount) || map.Length != rig.BoneCount ||
            map.Any(track => (uint)track.BoneTreeIndex >= rig.BoneCount) ||
            map.Select(track => track.BoneTreeIndex).Distinct().Count() != map.Length)
            throw new SelectionError("decode_failed");
        if (format == "usda" && (!float.IsFinite(sequence.NumFrames / sequence.SequenceLength) ||
            sequence.RawAnimationData.Any(track => track.PosKeys.Length + track.RotKeys.Length + track.ScaleKeys.Length == 0)))
            throw new SelectionError("decode_failed");
    }

    private static IReadOnlyList<ExportFile> Build(UObject obj, string format, ExportOptions options,
        CAnimSet set)
    {
        IAnimExportFormat animation = format switch
        {
            "psa" => new ActorXAnimFormat(),
            "usda" => new UsdAnimFormat(),
            _ => new UEFormatAnimFormat()
        };
        return animation.Build(obj.Name, obj.GetPathName(), options, set);
    }
}
