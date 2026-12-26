using CUE4Parse.UE4.Assets.Exports.Component.SplineMesh;
using CUE4Parse.UE4.Assets.Exports.Texture;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Exports.Actor;
using CUE4Parse.UE4.Assets.Exports.Component;
using CUE4Parse.UE4.Assets.Exports.Component.Landscape;
using CUE4Parse.UE4.Assets.Exports.Component.StaticMesh;
using CUE4Parse.UE4.Assets.Exports.StaticMesh;
using CUE4Parse.UE4.Objects.Core.Math;
using CUE4Parse.UE4.Objects.Engine;
using CUE4Parse.UE4.Objects.UObject;
using CUE4Parse_Conversion.Writers.USD;

namespace Cue4X.Core;

internal static class SceneExport
{
    internal static Artifact Write(UObject scene, string id, ObjectDependency dependencies, LocalProfile profile,
        string path, string directory, bool overwrite, HashSet<string> paths, CancellationToken token, string? streamingLevel = null, MaterialExport? materials = null)
    {
        var root = UsdPrim.Def("Scope", scene is UWorld ? "PersistentLevel" : "Blueprint");
        var sourceId = id;
        var outputs = new List<RawExport.Output> { new(path, () => new UsdStage(root).SerializeToBinary()) };
        var shared = new List<MemberReceipt>();
        var meshes = new Dictionary<string, string>();
        // Local fixed-depth edges only. Never chase streaming or attachment graphs.
        if (scene is UWorld world)
        {
            if (streamingLevel == null) AddLevel(world);
            else
            {
                var selected = ResourceId.Parse(streamingLevel);
                var owner = ResourceId.Parse(id);
                if (selected.Version != owner.Version) throw new SelectionError("stale_id") { MountChange = new(selected.Version, owner.Version) };
                if (selected.Path != owner.Path || selected.Slot is not int slot)
                    throw new SelectionError("invalid_argument");
                var matches = (world.StreamingLevels ?? []).Where(x => x is { IsExport: true } && x.Index - 1 == slot).Take(2).ToArray();
                if (matches.Length != 1) throw new SelectionError(matches.Length == 0 ? "not_found" : "ambiguous_source");
                var link = Local<ULevelStreaming>(matches[0]);
                if (link.ExportType != "LevelStreamingAlwaysLoaded" ||
                    link.WorldAsset is not { } asset || !string.IsNullOrEmpty(asset.SubPathString))
                    throw new SelectionError("unsupported");
                var (childId, child) = dependencies.ResolveWorld(asset.AssetPathName.Text);
                if (ResourceId.Parse(childId).Path == owner.Path || child.StreamingLevels is { Length: > 0 }) throw new SelectionError("unsupported");
                sourceId = childId;
                root = UsdPrim.Def("Xform", $"StreamingLevel_{slot}");
                root.Add(Attributes(link.LevelTransform ?? FTransform.Identity));
                AddLevel(child);
            }
        }
        else if (scene is UBlueprintGeneratedClass blueprint)
        {
            if (blueprint.SimpleConstructionScript is { IsNull: false } ||
                blueprint.InheritableComponentHandler is { IsNull: false } || blueprint.ComponentTemplates.Length != 0)
                throw new SelectionError("unsupported");
            var defaults = Local<UObject>(blueprint.ClassDefaultObject);
            if (!defaults.Flags.HasFlag(EObjectFlags.RF_ClassDefaultObject)) throw new SelectionError("unsupported");
            AddActor(defaults, blueprint.ClassDefaultObject);
        }
        if (meshes.Count == 0) throw new SelectionError("unsupported");
        var result = RawExport.Publish(id, outputs.ToArray(), directory, profile.Root, overwrite, token) with { StreamingLevel = streamingLevel };
        if (!result.Written || materials == null) return result;
        materials.Remember(result.Artifacts ?? []);
        return shared.Count == 0 ? result : result with { Artifacts = [.. result.Artifacts!, .. shared] };

        void AddLevel(UWorld map)
        {
            var actors = new HashSet<int>();
            var level = Local<ULevel>(map.PersistentLevel);
            foreach (var pointer in level.Actors)
            {
                token.ThrowIfCancellationRequested();
                if (pointer == null || pointer.IsNull) continue;
                if (!actors.Add(pointer.Index)) throw new SelectionError("decode_failed");
                var actor = Local<AActor>(pointer);
                if (streamingLevel != null && actor is AWorldSettings { WorldPartition.IsNull: false })
                    throw new SelectionError("unsupported");
                if (actor.ExportType is "WorldSettings" or "LevelScriptActor") continue;
                if (actor is ALandscapeProxy terrain) AddLandscape(terrain, pointer);
                else if (actor is AStaticMeshActor) AddActor(actor, pointer);
                else if (actor.GetType() == typeof(AActor) || actor is AInstancedFoliageActor)
                    AddComponents(actor, pointer);
                else throw new SelectionError("unsupported");
            }
        }

        void AddActor(UObject actor, FPackageIndex pointer)
        {
            var component = Local<UStaticMeshComponent>(actor.GetOrDefault<FPackageIndex>("RootComponent"));
            if (component.Outer?.ExportIndex != pointer.Index - 1 ||
                component.GetOrDefault<FPackageIndex[]>("AttachChildren", []).Length != 0 ||
                actor.GetOrDefault<FPackageIndex[]>("BlueprintCreatedComponents", []).Length != 0 ||
                actor.GetOrDefault<FPackageIndex[]>("InstanceComponents", []).Length != 0)
                throw new SelectionError("unsupported");
            if (component.ExportType is not ("StaticMeshComponent" or "SplineMeshComponent") ||
                component.GetOrDefault<FPackageIndex>("AttachParent") is { IsNull: false })
                throw new SelectionError("unsupported");
            AddInstance(pointer, component, MeshFile(component));
        }

        void AddComponents(AActor actor, FPackageIndex pointer)
        {
            var source = actor.GetOrDefault<FPackageIndex>("RootComponent");
            var parent = Local<USceneComponent>(source);
            if (parent.GetType() != typeof(USceneComponent) || parent.Outer?.ExportIndex != pointer.Index - 1 ||
                parent.AttachParent is { IsNull: false }) throw new SelectionError("unsupported");
            var components = new Dictionary<int, FPackageIndex>();
            foreach (var child in actor.GetOrDefault<FPackageIndex[]>("InstanceComponents", []))
                if (child.Index != source.Index && !components.TryAdd(child.Index, child))
                    throw new SelectionError("decode_failed");
            if (actor is AInstancedFoliageActor foliage)
            {
                if (foliage.FoliageInfos is not { Count: > 0 }) throw new SelectionError("not_found");
                foreach (var info in foliage.FoliageInfos.Values)
                {
                    if (info.Implementation is not FFoliageStaticMesh mesh) throw new SelectionError("unsupported");
                    components.TryAdd(mesh.Component.Index, mesh.Component);
                }
            }
            if (components.Count == 0) throw new SelectionError("unsupported");
            var scope = UsdPrim.Def("Xform", $"Actor_{pointer.Index - 1}");
            scope.Add(Attributes(Transform(parent)));
            root.Add(scope);
            foreach (var reference in components.Values)
            {
                var component = Local<UInstancedStaticMeshComponent>(reference);
                if (component.Outer?.ExportIndex != pointer.Index - 1 || component.AttachParent?.Index != source.Index)
                    throw new SelectionError("unsupported");

                var data = component.PerInstanceSMData ?? [];
                scope.Add(InstanceGroup(reference.Index - 1, Transform(component), data, MeshFile(component), token));
            }
        }

        string MeshFile(UStaticMeshComponent component)
        {
            var source = component.GetOrDefault<FPackageIndex>("StaticMesh");
            if (source == null || source.IsNull) throw new SelectionError("not_found");
            var (target, package, slot) = dependencies.ResolveAsset(source, sourceId);
            var overrides = materials == null ? [] : component.OverrideMaterials;
            var variant = component is USplineMeshComponent ? target + ":" + component.GetPathName() : target;
            if (overrides.Any(value => value is { IsNull: false }))
                variant += ":" + string.Join(",", overrides.Select(value => value?.Index ?? 0));
            if (!meshes.TryGetValue(variant, out var file))
            {
                if (Inspection.Decode(package, slot) is not UStaticMesh { ExportType: "StaticMesh" } mesh)
                    throw new SelectionError("unsupported");
                file = AddMesh(variant, mesh, target, overrides, component as USplineMeshComponent);
            }
            return file;
        }

        void AddLandscape(ALandscapeProxy terrain, FPackageIndex pointer)
        {
            var source = terrain.GetOrDefault<FPackageIndex>("RootComponent");
            var component = Local<USceneComponent>(source);
            if (component.Outer?.ExportIndex != pointer.Index - 1 || component.AttachParent is { IsNull: false })
                throw new SelectionError("unsupported");
            var seen = new HashSet<int>();
            foreach (var reference in terrain.LandscapeComponents)
            {
                var tile = Local<ULandscapeComponent>(reference);
                if (!seen.Add(reference.Index)) throw new SelectionError("decode_failed");
                if (tile.Outer?.ExportIndex != pointer.Index - 1 || tile.AttachParent?.Index != source.Index ||
                    tile.RelativeRotation != FRotator.ZeroRotator || tile.RelativeScale3D != FVector.OneVector)
                    throw new SelectionError("unsupported");
                Local<UTexture2D>(tile.GetOrDefault<FPackageIndex>("HeightmapTexture"));
            }
            if (seen.Count == 0) throw new SelectionError("not_found");
            // LandscapeMeshDto already includes each tile offset in actor space.
            AddInstance(pointer, component, AddMesh($"landscape:{sourceId}:{pointer.Index}", terrain));
        }

        string AddMesh(string target, UObject mesh, string? meshId = null, FPackageIndex?[]? overrides = null, USplineMeshComponent? spline = null)
        {
            var file = Path.GetFileNameWithoutExtension(path) + ".mesh" + meshes.Count + ".usda";
            var destination = Path.Combine(directory, file);
            if (file.Length > 255 || file.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('_' or '-' or '.')) ||
                !paths.Add(destination) || AssetExport.Linked(destination))
                throw new SelectionError("invalid_argument");
            meshes.Add(target, file);
            if (materials == null || mesh is ALandscapeProxy)
                outputs.Add(new(destination, Encode, "mesh"));
            else
            {
                // Resolve all dependencies before Publish snapshots the output list.
                var data = Encode();
                outputs.Add(new(destination, () => data, "mesh"));
            }
            byte[] Encode() => MeshExport.SceneMesh(mesh, profile.Versions.Platform, meshId ?? target, materials, outputs, shared, sourceId, overrides, spline);
            return file;
        }

        void AddInstance(FPackageIndex pointer, USceneComponent component, string file)
        {
            var scope = UsdPrim.Def("Scope", $"Actor_{pointer.Index - 1}");
            scope.Add(Instance("Root", Transform(component), file));
            root.Add(scope);
        }

        static FTransform Transform(USceneComponent component) =>
            new(component.RelativeRotation, component.RelativeLocation, component.RelativeScale3D);

        T Local<T>(FPackageIndex? reference) where T : UObject
        {
            if (reference is not { IsExport: true, Owner: { } owner } || reference.Index > owner.ExportMapLength)
                throw new SelectionError("not_found");
            return Inspection.Decode(owner, reference.Index - 1) as T ?? throw new SelectionError("unsupported");
        }
    }

    internal static UsdPrim InstanceGroup(int slot, FTransform transform, FInstancedStaticMeshInstanceData[] data,
        string file, CancellationToken token)
    {
        if (data.Length == 0) throw new SelectionError("not_found");
        var group = UsdPrim.Def("Xform", $"Component_{slot}");
        group.Add(Attributes(transform));
        for (var i = 0; i < data.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            group.Add(Instance($"Instance_{i}", data[i].TransformData, file));
        }
        return group;
    }

    static UsdPrim Instance(string name, FTransform transform, string file)
    {
        var instance = UsdPrim.Def("Mesh", name);
        instance.SetReference(new UsdReferenceList([new UsdReference("./" + file)]));
        instance.Add(Attributes(transform));
        return instance;
    }

    static UsdAttribute[] Attributes(FTransform transform)
    {
        if (transform.Translation.ContainsNaN() || transform.Rotation.ContainsNaN() || transform.Scale3D.ContainsNaN())
            throw new SelectionError("decode_failed");
        return transform.ToTransformAttributes();
    }
}
