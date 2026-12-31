using CUE4Parse.FileProvider;
using CUE4Parse.UE4.Assets.Exports.Actor;
using CUE4Parse.UE4.Exceptions;
using CUE4Parse.UE4.Objects.Core.Math;
using CUE4Parse.UE4.Objects.Engine;

namespace Cue4X.Core;

public sealed record PlacementTransform(float[] Translation, float[] Rotation, float[] Scale)
{
    internal static PlacementTransform From(FTransform value)
    {
        if (value.ContainsNaN()) throw new SelectionError("decode_failed");
        var t = value.Translation;
        var q = value.Rotation;
        var s = value.Scale3D;
        return new([t.X, t.Y, t.Z], [q.X, q.Y, q.Z, q.W], [s.X, s.Y, s.Z]);
    }
}

public sealed record Placement(string Id, int? ActorIndex = null, int? WorldSlot = null, string? SourceWorld = null,
    string? StreamingLevel = null, int? StreamingSlot = null, PlacementTransform? LevelTransform = null,
    string? Actor = null, int? ActorSlot = null, string? Name = null, string? Type = null,
    string? Root = null, int? RootSlot = null, PlacementTransform? Transform = null,
    string? Code = null, MountChange? MountChange = null);

public static class ScenePlacements
{
    // Read only local actor roots. Mesh, tile and texture dependencies need not be mounted.
    public static IEnumerable<Placement> Read(GameMount mount, ResourceIndex index, string id, string? streamingLevel,
        CancellationToken token, int start = 0)
    {
        var target = index.Resolve(id);
        if (target.Slot is not int slot) throw new SelectionError("invalid_argument");
        var package = mount.Provider.LoadPackage(target.File);
        if (slot >= package.ExportMapLength) throw new SelectionError("not_found");
        if (Inspection.Decode(package, slot) is not UWorld world) throw new SelectionError("unsupported");
        var level = SceneLevel.Select(world, id, streamingLevel, new ObjectDependency(mount, index));
        return Enumerate(level, id, streamingLevel, token, start);
    }

    internal static IEnumerable<Placement> Enumerate(SceneLevel level, string id, string? streamingLevel,
        CancellationToken token, int start = 0)
    {
        var source = ResourceId.Parse(level.WorldId);
        var parent = new Placement(id, null, ResourceId.Parse(id).Slot, level.WorldId, streamingLevel, level.LinkSlot,
            PlacementTransform.From(level.TransformToParent));
        var seen = new HashSet<int>();
        var actors = level.Level.Actors;
        for (var i = 0; i < actors.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var reference = actors[i];
            if (reference == null || reference.IsNull) continue;
            var duplicate = !seen.Add(reference.Index);
            if (i < start) continue;
            var row = parent with { ActorIndex = i };
            try
            {
                if (duplicate) throw new SelectionError("decode_failed");
                var actor = SceneLevel.Local<AActor>(reference);
                if (streamingLevel != null && actor is AWorldSettings { WorldPartition.IsNull: false })
                    throw new SelectionError("unsupported");
                if (actor.ExportType is "WorldSettings" or "LevelScriptActor") continue;
                var actorSlot = reference.Index - 1;
                row = row with { Actor = source.Object(actorSlot).ToString(), ActorSlot = actorSlot,
                    Name = actor.Name, Type = actor.ExportType };
                var (root, component) = SceneLevel.Root(actor, reference);
                row = row with { Root = source.Object(root.Index - 1).ToString(), RootSlot = root.Index - 1,
                    Transform = PlacementTransform.From(SceneLevel.Transform(component)) };
            }
            catch (SelectionError error) { row = row with { Code = error.Code }; }
            catch (MappingException) { row = row with { Code = "mapping_required" }; }
            catch (Exception error) when (error is not OperationCanceledException) { row = row with { Code = "decode_failed" }; }
            yield return row;
        }
    }
}
