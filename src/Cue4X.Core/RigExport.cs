using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Exports.Animation;
using CUE4Parse_Conversion.Animations;
using CUE4Parse_Conversion.Dto;
using CUE4Parse_Conversion.Formats.Animations;
using CUE4Parse_Conversion.Formats.Meshes;
using CUE4Parse_Conversion.Options;

namespace Cue4X.Core;

internal static class RigExport
{
    internal static byte[] Encode(UObject obj, string format, ExportOptions options)
    {
        if (obj is USkeleton skeleton && format is "pskx" or "uemodel")
        {
            using var dto = new SkeletonDto(skeleton, options);
            if (dto.Bones.Length == 0) throw new SelectionError("decode_failed");
            IMeshExportFormat writer = format == "pskx" ? new ActorXMeshFormat() : new UEFormatMeshFormat();
            return writer.BuildSkeleton(obj.Name, obj.GetPathName(), options, dto).Single().Data;
        }
        if (obj is not UAnimSequence sequence || format is not ("psa" or "ueanim" or "usda"))
            throw new SelectionError("unsupported");
        if (sequence.Skeleton == null || !sequence.Skeleton.TryLoad<USkeleton>(out var rig))
            throw new SelectionError("missing_skeleton");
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

        IAnimExportFormat animation = format switch
        {
            "psa" => new ActorXAnimFormat(),
            "usda" => new UsdAnimFormat(),
            _ => new UEFormatAnimFormat()
        };
        var set = rig.ConvertAnims(sequence);
        return animation.Build(obj.Name, obj.GetPathName(), options, set).Single().Data;
    }
}
