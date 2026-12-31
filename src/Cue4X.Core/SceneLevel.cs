using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Exports.Component;
using CUE4Parse.UE4.Objects.Core.Math;
using CUE4Parse.UE4.Objects.Engine;
using CUE4Parse.UE4.Objects.UObject;

namespace Cue4X.Core;

internal sealed record SceneLevel(string WorldId, ULevel Level, int? LinkSlot, FTransform TransformToParent)
{
    internal static SceneLevel Select(UWorld world, string id, string? streamingLevel, ObjectDependency dependencies)
    {
        if (streamingLevel == null) return new(id, Local<ULevel>(world.PersistentLevel), null, FTransform.Identity);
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
        return new(childId, Local<ULevel>(child.PersistentLevel), slot, link.LevelTransform ?? FTransform.Identity);
    }

    internal static (FPackageIndex Reference, USceneComponent Component) Root(UObject actor, FPackageIndex pointer)
    {
        var source = actor.GetOrDefault<FPackageIndex>("RootComponent");
        var component = Local<USceneComponent>(source);
        if (component.Outer?.ExportIndex != pointer.Index - 1 || component.AttachParent is { IsNull: false })
            throw new SelectionError("unsupported");
        return (source!, component);
    }

    internal static FTransform Transform(USceneComponent component) =>
        new(component.RelativeRotation, component.RelativeLocation, component.RelativeScale3D);

    internal static T Local<T>(FPackageIndex? reference) where T : UObject
    {
        if (reference is not { IsExport: true, Owner: { } owner } || reference.Index > owner.ExportMapLength)
            throw new SelectionError("not_found");
        return Inspection.Decode(owner, reference.Index - 1) as T ?? throw new SelectionError("unsupported");
    }
}
