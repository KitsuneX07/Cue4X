using CUE4Parse.UE4.Assets.Exports.SkeletalMesh;
using CUE4Parse.UE4.Assets.Exports.StaticMesh;
using CUE4Parse.UE4.Assets.Exports.Texture;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse_Conversion.Dto;
using CUE4Parse_Conversion.Options;
using CUE4Parse_Conversion.Writers.Gltf;

namespace Cue4X.Core;

internal static class MeshExport
{
    internal static byte[] Encode(UObject obj, ETexturePlatform platform)
    {
        var options = new ExportOptions(meshQuality: EMeshQuality.Highest, texturePlatform: platform,
            exportMaterials: false, exportMorphTargets: false, socketFormat: ESocketFormat.None);
        var gltf = obj switch
        {
            UStaticMesh { ExportType: "StaticMesh" } mesh => ConvertStatic(mesh, options),
            USkeletalMesh { ExportType: "SkeletalMesh" } mesh => ConvertSkinned(mesh, options),
            _ => throw new SelectionError("unsupported")
        };
        if (gltf.Model.LogicalMeshes.Count == 0) throw new SelectionError("decode_failed");
        return gltf.Model.WriteGLB().ToArray();
    }

    private static Gltf ConvertStatic(UStaticMesh mesh, ExportOptions options)
    {
        using var dto = new StaticMeshDto(mesh, options);
        return new Gltf(mesh.Name, Highest(dto), options);
    }

    private static Gltf ConvertSkinned(USkeletalMesh mesh, ExportOptions options)
    {
        using var dto = new SkeletalMeshDto(mesh, options);
        return new Gltf(mesh.Name, Highest(dto), options);
    }

    private static MeshLodDto<T> Highest<T>(MeshDto<T> dto) where T : struct, IMeshVertex
    {
        if (dto.LODs.Count != 1) throw new SelectionError("decode_failed");
        // Conversion can fall back to Nanite even when NoNanite is requested.
        if (dto.LODs[0].IsNanite) throw new SelectionError("unsupported");
        return dto.LODs[0];
    }
}
