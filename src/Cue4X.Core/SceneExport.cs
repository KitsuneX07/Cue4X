using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Exports.Actor;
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
        string path, string directory, bool overwrite, HashSet<string> paths, CancellationToken token)
    {
        var root = UsdPrim.Def("Scope", scene is UWorld ? "PersistentLevel" : "Blueprint");
        var stage = new UsdStage(root);
        var outputs = new List<RawExport.Output> { new(path, stage.SerializeToBinary) };
        var meshes = new Dictionary<string, string>();
        // Local fixed-depth edges only. Never chase streaming or attachment graphs.
        var actors = new HashSet<int>();
        if (scene is UWorld world)
        {
            var level = Local<ULevel>(world.PersistentLevel);
            foreach (var pointer in level.Actors)
            {
                token.ThrowIfCancellationRequested();
                if (pointer == null || pointer.IsNull) continue;
                if (!actors.Add(pointer.Index)) throw new SelectionError("decode_failed");
                var actor = Local<AActor>(pointer);
                if (actor.ExportType is "WorldSettings" or "LevelScriptActor") continue;
                if (actor is not AStaticMeshActor) throw new SelectionError("unsupported");
                AddActor(actor, pointer);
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
        return RawExport.Publish(id, outputs.ToArray(), directory, profile.Root, overwrite, token);

        void AddActor(UObject actor, FPackageIndex pointer)
        {
            var component = Local<UStaticMeshComponent>(actor.GetOrDefault<FPackageIndex>("RootComponent"));
            if (component.Outer?.ExportIndex != pointer.Index - 1 ||
                component.GetOrDefault<FPackageIndex[]>("AttachChildren", []).Length != 0 ||
                actor.GetOrDefault<FPackageIndex[]>("BlueprintCreatedComponents", []).Length != 0 ||
                actor.GetOrDefault<FPackageIndex[]>("InstanceComponents", []).Length != 0)
                throw new SelectionError("unsupported");
            if (component.ExportType != "StaticMeshComponent" ||
                component.GetOrDefault<FPackageIndex>("AttachParent") is { IsNull: false })
                throw new SelectionError("unsupported");
            var source = component.GetOrDefault<FPackageIndex>("StaticMesh");
            if (source == null || source.IsNull) throw new SelectionError("not_found");
            var (target, package, slot) = dependencies.Resolve(source, id);
            if (!meshes.TryGetValue(target, out var file))
            {
                if (Inspection.Decode(package, slot) is not UStaticMesh { ExportType: "StaticMesh" } mesh)
                    throw new SelectionError("unsupported");
                file = Path.GetFileNameWithoutExtension(path) + ".mesh" + meshes.Count + ".usda";
                var destination = Path.Combine(directory, file);
                if (file.Length > 255 || file.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('_' or '-' or '.')) ||
                    !paths.Add(destination) || AssetExport.Linked(destination))
                    throw new SelectionError("invalid_argument");
                meshes.Add(target, file);
                outputs.Add(new(destination, () => MeshExport.SceneMesh(mesh, profile.Versions.Platform), "mesh"));
            }
            var instance = UsdPrim.Def("Mesh", "Root");
            instance.SetReference(new UsdReferenceList([new UsdReference("./" + file)]));
            var transform = new FTransform(component.RelativeRotation, component.RelativeLocation, component.RelativeScale3D);
            if (transform.Translation.ContainsNaN() || transform.Rotation.ContainsNaN() || transform.Scale3D.ContainsNaN())
                throw new SelectionError("decode_failed");
            instance.Add(transform.ToTransformAttributes());
            var scope = UsdPrim.Def("Scope", $"Actor_{pointer.Index - 1}");
            scope.Add(instance);
            root.Add(scope);
        }

        T Local<T>(FPackageIndex? reference) where T : UObject
        {
            if (reference is not { IsExport: true, Owner: { } owner } || reference.Index > owner.ExportMapLength)
                throw new SelectionError("not_found");
            return Inspection.Decode(owner, reference.Index - 1) as T ?? throw new SelectionError("unsupported");
        }
    }
}
