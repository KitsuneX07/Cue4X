using CUE4Parse.UE4.Assets.Exports.Actor;
using CUE4Parse.UE4.Assets.Exports.Component.Landscape;
using CUE4Parse.UE4.Assets.Exports.SkeletalMesh;
using CUE4Parse.UE4.Assets.Exports.StaticMesh;
using CUE4Parse.UE4.Assets.Exports.Texture;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse_Conversion;
using CUE4Parse_Conversion.Dto;
using CUE4Parse_Conversion.Formats.Meshes;
using CUE4Parse_Conversion.Options;

namespace Cue4X.Core;

internal static class MeshExport
{
    internal static byte[] SceneMesh(UObject mesh, ETexturePlatform platform)
    {
        var options = new ExportOptions(meshQuality: EMeshQuality.Highest, texturePlatform: platform,
            exportMaterials: false, exportMorphTargets: false, socketFormat: ESocketFormat.None);
        using var dto = mesh is ALandscapeProxy terrain
            ? new LandscapeMeshDto(terrain, options)
            : new StaticMeshDto((UStaticMesh)mesh, options);
        if (dto.LODs.Count != 1 || dto.LODs[0].IsNanite) throw new SelectionError("unsupported");
        if (dto.LODs[0].Vertices.Length == 0 || dto.LODs[0].Indices.Length == 0) throw new SelectionError("decode_failed");
        var data = new UsdMeshFormat().BuildStaticMesh("Geometry", "Geometry", options, dto).Single().Data;
        // A scene companion must be standalone, including when names come from package data.
        if (data.Length == 0 || data.Contains((byte)'@')) throw new SelectionError("decode_failed");
        return data;
    }

    internal static Artifact Write(string id, UObject obj, ETexturePlatform platform, string format, string? lod,
        string path, string directory, string root, bool overwrite, HashSet<string> paths, CancellationToken token)
    {
        var options = new ExportOptions(meshQuality: lod == null ? EMeshQuality.Highest : EMeshQuality.All,
            texturePlatform: platform, exportMaterials: false, exportMorphTargets: false, socketFormat: ESocketFormat.None);
        if (obj is ALandscapeProxy or ULandscapeComponent)
        {
            using var terrain = obj is ALandscapeProxy actor
                ? new LandscapeMeshDto(actor, options)
                : new LandscapeMeshDto((ULandscapeComponent)obj, options);
            if (terrain.LODs.Count != 1 || terrain.LODs[0].Vertices.Length == 0 || terrain.LODs[0].Indices.Length == 0)
                throw new SelectionError("decode_failed");
            return Export(terrain, writer => writer.BuildStaticMesh(obj.Name, obj.GetPathName(), options, terrain));
        }
        if (obj is UStaticMesh { ExportType: "StaticMesh" } mesh)
        {
            using var dto = new StaticMeshDto(mesh, options);
            return Export(dto, writer => writer.BuildStaticMesh(mesh.Name, mesh.GetPathName(), options, dto));
        }
        if (obj is USkeletalMesh { ExportType: "SkeletalMesh" } rig)
        {
            using var dto = new SkeletalMeshDto(rig, options);
            return Export(dto, writer => writer.BuildSkeletalMesh(rig.Name, rig.GetPathName(), options, dto));
        }
        throw new SelectionError("unsupported");

        Artifact Export<T>(MeshDto<T> dto, Func<IMeshExportFormat, IReadOnlyList<ExportFile>> build)
            where T : struct, IMeshVertex
        {
            if (dto.LODs.Count == 0) throw new SelectionError("decode_failed");
            if (dto.LODs.Any(level => level.IsNanite)) throw new SelectionError("unsupported");
            var selected = dto.LODs.ToArray();
            if (lod is not (null or "all"))
            {
                var index = uint.Parse(lod, System.Globalization.CultureInfo.InvariantCulture);
                selected = selected.Where(level => level.SourceLodIndex == index).ToArray();
                if (selected.Length == 0) throw new SelectionError("not_found");
            }
            // The pinned ActorX writer switches large skinned levels to PSKX.
            if (format == "psk" && (obj is not USkeletalMesh || selected.Any(level => level.Vertices.Length > 65536)))
                throw new SelectionError("unsupported");
            if (format == "pskx" && dto is not StaticMeshDto) throw new SelectionError("unsupported");
            var outputs = new List<RawExport.Output>();
            foreach (var level in selected)
            {
                var destination = lod == null ? path : Path.ChangeExtension(path, $"LOD{level.SourceLodIndex}.{format}");
                if (lod != null && (!paths.Add(destination) || AssetExport.Linked(destination) ||
                    Path.GetFileName(destination).Length > 255)) throw new SelectionError("invalid_argument");
                outputs.Add(new(destination, () => Encode(level), "lod"));
            }
            return RawExport.Publish(id, outputs.ToArray(), directory, root, overwrite, token);

            byte[] Encode(MeshLodDto<T> level)
            {
                try { return ConvertLevel(level); }
                catch (SelectionError) { throw; }
                catch (NotSupportedException) { throw new SelectionError("unsupported"); }
                catch (Exception) { throw new SelectionError("decode_failed"); }
            }

            byte[] ConvertLevel(MeshLodDto<T> level)
            {
                // UEFormat embeds every supplied LOD. Give each writer just the requested level.
                dto.LODs.Clear();
                dto.LODs.Add(level);
                IMeshExportFormat writer = format switch
                {
                    "glb" => new GltfMeshFormat(),
                    "psk" or "pskx" => new ActorXMeshFormat(),
                    "uemodel" => new UEFormatMeshFormat(),
                    "usda" => new UsdMeshFormat(),
                    _ => throw new SelectionError("invalid_argument")
                };
                var file = build(writer).Single();
                if (file.Extension != format) throw new SelectionError("unsupported");
                if (file.Data.Length == 0) throw new SelectionError("decode_failed");
                return file.Data;
            }
        }
    }
}
