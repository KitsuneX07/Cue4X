using CUE4Parse.UE4.Assets.Exports.Component.SplineMesh;
using CUE4Parse.UE4.Assets.Exports.Actor;
using CUE4Parse.UE4.Assets.Exports.Component.Landscape;
using CUE4Parse.UE4.Assets.Exports.SkeletalMesh;
using CUE4Parse.UE4.Assets.Exports.StaticMesh;
using CUE4Parse.UE4.Objects.Core.Math;
using CUE4Parse.UE4.Assets.Exports.Texture;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Objects.UObject;
using CUE4Parse_Conversion;
using CUE4Parse_Conversion.Dto;
using CUE4Parse_Conversion.Formats.Meshes;
using CUE4Parse_Conversion.Options;

namespace Cue4X.Core;

internal static class MeshExport
{
    internal static void ApplyCollectionTransforms(MeshVertex[] vertices, int[] bones, FTransform[] local, int[] parents)
    {
        if (bones.Length != vertices.Length || parents.Length != local.Length)
            throw new SelectionError("decode_failed");
        for (var i = 0; i < vertices.Length; i++)
        {
            var vertex = vertices[i];
            var position = vertex.Position;
            var normal = new FVector(vertex.Normal.X, vertex.Normal.Y, vertex.Normal.Z);
            var tangent = new FVector(vertex.Tangent.X, vertex.Tangent.Y, vertex.Tangent.Z);
            var bone = bones[i];
            if (bone == -1) throw new SelectionError("decode_failed");
            // Cooked positions are piece-local. Apply the child first, then its ancestors.
            for (var depth = 0; bone != -1; bone = parents[bone], depth++)
            {
                if ((uint)bone >= local.Length || depth >= local.Length) throw new SelectionError("decode_failed");
                var transform = local[bone];
                var scale = transform.Scale3D;
                if (!transform.IsRotationNormalized || !(scale.X > 0 && scale.Y > 0 && scale.Z > 0))
                    throw new SelectionError("unsupported");
                position = transform.TransformPosition(position);
                normal = transform.Rotation.RotateVector(normal / scale).GetSafeNormal();
                tangent = transform.TransformVector(tangent).GetSafeNormal();
            }
            vertices[i] = new MeshVertex(position, new FVector4(normal, vertex.Normal.W),
                new FVector4(tangent, vertex.Tangent.W), vertex.Uv);
        }
    }

    private static void CorrectSplineDirections(UStaticMesh mesh, USplineMeshComponent spline, StaticMeshDto dto)
    {
        if (spline.GetLoadedStaticMesh()?.GetPathName() != mesh.GetPathName() ||
            !Enum.IsDefined(spline.ForwardAxis) || dto.LODs.Count == 0 || dto.LODs.Any(l => l.IsNanite))
            throw new SelectionError("unsupported");

        // The pinned converter bends positions only. Read the original axial coordinate
        // before rotating each split vertex's own tangent frame into the same slice.
        foreach (var level in dto.LODs)
        {
            var positions = mesh.RenderData!.LODs[level.SourceLodIndex].PositionVertexBuffer.Verts;
            if (positions.Length != level.Vertices.Length || positions.Length == 0)
                throw new SelectionError("decode_failed");
            for (var i = 0; i < positions.Length; i++)
            {
                var distance = USplineMeshComponent.GetAxisValueRef(ref positions[i], spline.ForwardAxis);
                var slice = spline.CalcSliceTransform(distance);
                var scale = slice.Scale3D;
                if (!slice.IsRotationNormalized || !(scale.X > 0 && scale.Y > 0 && scale.Z > 0) ||
                    !float.IsFinite(scale.X + scale.Y + scale.Z))
                    throw new SelectionError("unsupported");
                var vertex = level.Vertices[i];
                var normal = new FVector(vertex.Normal.X, vertex.Normal.Y, vertex.Normal.Z);
                var tangent = new FVector(vertex.Tangent.X, vertex.Tangent.Y, vertex.Tangent.Z);
                normal = slice.Rotation.RotateVector(normal / scale).GetSafeNormal();
                tangent = slice.TransformVector(tangent).GetSafeNormal();
                if (vertex.Position.ContainsNaN() || normal.ContainsNaN() || tangent.ContainsNaN() ||
                    normal.IsNearlyZero() || tangent.IsNearlyZero())
                    throw new SelectionError("decode_failed");
                level.Vertices[i] = new MeshVertex(vertex.Position, new FVector4(normal, vertex.Normal.W),
                    new FVector4(tangent, vertex.Tangent.W), vertex.Uv);
            }
        }
    }

    internal static byte[] SceneMesh(UObject mesh, ETexturePlatform platform, string source,
        MaterialExport? materials, List<RawExport.Output> outputs, List<MemberReceipt> shared,
        string scene, FPackageIndex?[]? overrides, USplineMeshComponent? spline = null)
    {
        var options = new ExportOptions(meshQuality: EMeshQuality.Highest, texturePlatform: platform,
            exportMaterials: false, exportMorphTargets: false, socketFormat: ESocketFormat.None);
        using var dto = mesh is ALandscapeProxy terrain
            ? new LandscapeMeshDto(terrain, options)
            : new StaticMeshDto((UStaticMesh)mesh, options, spline);
        if (spline != null) CorrectSplineDirections((UStaticMesh)mesh, spline, dto);
        if (dto.LODs.Count != 1 || dto.LODs[0].IsNanite) throw new SelectionError("unsupported");
        if (dto.LODs[0].Vertices.Length == 0 || dto.LODs[0].Indices.Length == 0) throw new SelectionError("decode_failed");
        var bindings = mesh is UStaticMesh && materials != null
            ? materials.Bind(source, dto.Materials, dto.LODs[0].Sections.Select(section => section.MaterialIndex), outputs, shared, scene, overrides)
            : null;
        var data = new UsdMeshFormat().BuildStaticMesh("Geometry", "Geometry", options, dto, bindings).Single().Data;
        // A scene companion must be standalone, including when names come from package data.
        if (data.Length == 0 || bindings == null && data.Contains((byte)'@')) throw new SelectionError("decode_failed");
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

    private static void ValidateMorphs(SkeletalMeshDto mesh, uint lod, int vertexCount, string format)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var reference in mesh.MorphTargets ?? [])
        {
            var target = reference.Load<CUE4Parse.UE4.Assets.Exports.Animation.UMorphTarget>();
            if (target?.MorphLODModels is not { } models) throw new SelectionError("decode_failed");
            if (lod >= models.Length || models[lod]?.Vertices is not { Length: > 0 } deltas) continue;
            if (!names.Add(target.Name) || format == "psk" && System.Text.Encoding.UTF8.GetByteCount(target.Name) > 64)
                throw new SelectionError("unsupported");
            var indices = new HashSet<uint>();
            foreach (var delta in deltas)
                if (delta.SourceIdx >= vertexCount || !indices.Add(delta.SourceIdx) ||
                    delta.PositionDelta.ContainsNaN() || delta.TangentZDelta.ContainsNaN())
                    throw new SelectionError("decode_failed");
            if (deltas.All(d => d.PositionDelta.IsZero() && d.TangentZDelta.IsZero()))
                throw new SelectionError("unsupported");
        }
        if (names.Count == 0) throw new SelectionError("unsupported");
    }

    internal static Artifact Write(string id, UObject obj, ETexturePlatform platform, string format, string? lod, ESocketFormat socketFormat, string? nanite, bool morphs,
        string path, string directory, string root, bool overwrite, HashSet<string> paths, CancellationToken token, MaterialExport? materials = null)
    {
        var mode = nanite switch
        {
            "only" => ENaniteMeshFormat.NaniteOnly,
            "first" => ENaniteMeshFormat.NaniteFirst,
            "last" => ENaniteMeshFormat.NaniteLast,
            _ => ENaniteMeshFormat.NoNanite
        };
        var options = new ExportOptions(naniteMeshFormat: mode, meshQuality: lod == null ? EMeshQuality.Highest : EMeshQuality.All,
            texturePlatform: platform, exportMaterials: false, exportMorphTargets: morphs, socketFormat: socketFormat);
        Dictionary<string, string>? bindings = null;
        if (obj is ALandscapeProxy or ULandscapeComponent)
        {
            using var terrain = obj is ALandscapeProxy actor
                ? new LandscapeMeshDto(actor, options)
                : new LandscapeMeshDto((ULandscapeComponent)obj, options);
            if (terrain.LODs.Count != 1 || terrain.LODs[0].Vertices.Length == 0 || terrain.LODs[0].Indices.Length == 0)
                throw new SelectionError("decode_failed");
            return Export(terrain, writer => writer.BuildStaticMesh(obj.Name, obj.GetPathName(), options, terrain));
        }
        if (obj is CUE4Parse.UE4.Assets.Exports.GeometryCollection.UGeometryCollection { ExportType: "GeometryCollection" } collection)
        {
            if (format == "psk") throw new SelectionError("unsupported");
            var arrays = collection.GeometryCollection ?? throw new SelectionError("unsupported");
            using var geometry = new StaticMeshDto(collection, options);
            if (geometry.LODs.Count != 1 || geometry.LODs[0].IsNanite) throw new SelectionError("unsupported");
            var level = geometry.LODs[0];
            if (level.Vertices.Length == 0 || level.Sections.Length == 0 ||
                level.Indices.Any(i => i >= level.Vertices.Length) ||
                level.Sections.Any(s => !s.IsValid || s.NumFaces <= 0 || s.FirstIndex < 0 ||
                    s.FirstIndex + 3L * s.NumFaces > level.Indices.Length))
                throw new SelectionError("decode_failed");
            var bones = collection.RenderData?.MeshResources?.BoneMapVertexBuffer.BoneMap;
            ApplyCollectionTransforms(level.Vertices, bones == null
                ? arrays.GetAttributeValue<int>("BoneMap", "Vertices")
                : Array.ConvertAll(bones, i => (int)i),
                arrays.GetAttributeValue<FTransform>("Transform", "Transform"),
                arrays.GetAttributeValue<int>("Parent", "Transform"));
            return Export(geometry, writer => writer.BuildStaticMesh(obj.Name, obj.GetPathName(), options, geometry));
        }
        if (obj is USplineMeshComponent spline)
        {
            if (format == "psk" || mode != ENaniteMeshFormat.NoNanite || options.ExportSockets)
                throw new SelectionError("unsupported");
            var source = spline.GetLoadedStaticMesh() ?? throw new SelectionError("not_found");
            using var curved = new StaticMeshDto(source, options, spline);
            CorrectSplineDirections(source, spline, curved);
            return Export(curved, writer => writer.BuildStaticMesh(obj.Name, obj.GetPathName(), options, curved, bindings));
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
            return Export(dto, writer => writer.BuildStaticMesh(mesh.Name, mesh.GetPathName(), options, dto, bindings));
        }
        if (obj is USkeletalMesh { ExportType: "SkeletalMesh" } rig)
        {
            if (options.ExportSockets && !rig.Skeleton.IsNull && !rig.Skeleton.TryLoad<CUE4Parse.UE4.Assets.Exports.Animation.USkeleton>(out _))
                throw new SelectionError("missing_skeleton");
            using var dto = new SkeletalMeshDto(rig, options);
            return Export(dto, writer => writer.BuildSkeletalMesh(rig.Name, rig.GetPathName(), options, dto, bindings));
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
                if (morphs && dto is SkeletalMeshDto skinned) ValidateMorphs(skinned, level.SourceLodIndex, level.Vertices.Length, format);
                var destination = level.IsNanite ? Path.ChangeExtension(path, $"Nanite.{format}")
                    : lod == null ? path : Path.ChangeExtension(path, $"LOD{level.SourceLodIndex}.{format}");
                if (destination != path && (!paths.Add(destination) || AssetExport.Linked(destination) ||
                    Path.GetFileName(destination).Length > 255)) throw new SelectionError("invalid_argument");
                outputs.Add(new(destination, () => Encode(level), level.IsNanite ? "nanite" : "lod"));
            }
            var shared = new List<MemberReceipt>();
            if (materials != null)
            {
                var indices = selected.SelectMany(level => level.Sections).Select(section => section.MaterialIndex);
                bindings = materials.Bind(id, dto.Materials, indices, outputs, shared, overrides: (obj as USplineMeshComponent)?.OverrideMaterials);
            }
            var result = RawExport.Publish(id, outputs.ToArray(), directory, root, overwrite, token);
            if (!result.Written || materials == null) return result;
            materials.Remember(result.Artifacts ?? []);
            return shared.Count == 0 ? result : result with
            {
                Artifacts = [.. result.Artifacts ?? [new("primary", result.Path!, result.Bytes!.Value)], .. shared]
            };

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
