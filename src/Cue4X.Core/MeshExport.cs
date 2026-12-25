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

    internal static void ValidateSockets<T>(MeshDto<T> dto, string format) where T : struct, IMeshVertex
    {
        // The writers skip unresolved entries and merge mesh and skeleton lists verbatim.
        if (dto.Sockets == null) return;
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var reference in dto.Sockets)
        {
            var (name, bone) = reference.Load() switch
            {
                UStaticMeshSocket socket when dto is StaticMeshDto => (socket.SocketName.Text, ""),
                USkeletalMeshSocket socket when dto is SkeletonDto => (socket.SocketName.Text, socket.BoneName.Text),
                _ => throw new SelectionError("decode_failed")
            };
            if (!names.Add(name)) throw new SelectionError("unsupported");
            if (format is "psk" or "pskx" && (System.Text.Encoding.UTF8.GetByteCount(name) > 64 ||
                System.Text.Encoding.UTF8.GetByteCount(bone) > 64))
                throw new SelectionError("unsupported");
        }
    }

    internal static Artifact Write(string id, UObject obj, ETexturePlatform platform, string format, string? lod, ESocketFormat socketFormat, string? nanite,
        string path, string directory, string root, bool overwrite, HashSet<string> paths, CancellationToken token)
    {
        var mode = nanite switch
        {
            "only" => ENaniteMeshFormat.NaniteOnly,
            "first" => ENaniteMeshFormat.NaniteFirst,
            "last" => ENaniteMeshFormat.NaniteLast,
            _ => ENaniteMeshFormat.NoNanite
        };
        var options = new ExportOptions(naniteMeshFormat: mode, meshQuality: lod == null ? EMeshQuality.Highest : EMeshQuality.All,
            texturePlatform: platform, exportMaterials: false, exportMorphTargets: false, socketFormat: socketFormat);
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
            if (options.ExportSockets && format == "uemodel") throw new SelectionError("unsupported");
            if (mode != ENaniteMeshFormat.NoNanite)
            {
                if (mesh.RenderData?.NaniteResources is not { PageStreamingStates.Length: > 0 } data)
                    throw new SelectionError("unsupported");
                // The converter skips failed pages and unloads successful ones before returning.
                data.LoadAllPages();
                if (data.LoadedPages.Length != data.PageStreamingStates.Length || data.LoadedPages.Any(page => page == null))
                    throw new SelectionError("decode_failed");
            }
            using var dto = new StaticMeshDto(mesh, options);
            return Export(dto, writer => writer.BuildStaticMesh(mesh.Name, mesh.GetPathName(), options, dto));
        }
        if (obj is USkeletalMesh { ExportType: "SkeletalMesh" } rig)
        {
            if (options.ExportSockets && !rig.Skeleton.IsNull && !rig.Skeleton.TryLoad<CUE4Parse.UE4.Assets.Exports.Animation.USkeleton>(out _))
                throw new SelectionError("missing_skeleton");
            using var dto = new SkeletalMeshDto(rig, options);
            return Export(dto, writer => writer.BuildSkeletalMesh(rig.Name, rig.GetPathName(), options, dto));
        }
        throw new SelectionError("unsupported");

        Artifact Export<T>(MeshDto<T> dto, Func<IMeshExportFormat, IReadOnlyList<ExportFile>> build)
            where T : struct, IMeshVertex
        {
            ValidateSockets(dto, format);
            if (dto.LODs.Count == 0) throw new SelectionError("decode_failed");
            if (dto.LODs.Any(level => level.IsNanite) != (mode != ENaniteMeshFormat.NoNanite))
                throw new SelectionError(mode == ENaniteMeshFormat.NoNanite ? "unsupported" : "decode_failed");
            var selected = dto.LODs.ToArray();
            if (mode is ENaniteMeshFormat.NaniteFirst or ENaniteMeshFormat.NaniteLast && selected.All(level => level.IsNanite))
                throw new SelectionError("not_found");
            if (lod is not (null or "all"))
            {
                var index = uint.Parse(lod, System.Globalization.CultureInfo.InvariantCulture);
                selected = selected.Where(level => level.IsNanite || level.SourceLodIndex == index).ToArray();
                if (!selected.Any(level => !level.IsNanite)) throw new SelectionError("not_found");
            }
            // The pinned ActorX writer switches large skinned levels to PSKX.
            if (format == "psk" && (obj is not USkeletalMesh || selected.Any(level => level.Vertices.Length > 65536)))
                throw new SelectionError("unsupported");
            if (format == "pskx" && dto is not StaticMeshDto) throw new SelectionError("unsupported");
            var outputs = new List<RawExport.Output>();
            foreach (var level in selected)
            {
                var destination = level.IsNanite ? Path.ChangeExtension(path, $"Nanite.{format}")
                    : lod == null ? path : Path.ChangeExtension(path, $"LOD{level.SourceLodIndex}.{format}");
                if (destination != path && (!paths.Add(destination) || AssetExport.Linked(destination) ||
                    Path.GetFileName(destination).Length > 255)) throw new SelectionError("invalid_argument");
                outputs.Add(new(destination, () => Encode(level), level.IsNanite ? "nanite" : "lod"));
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
