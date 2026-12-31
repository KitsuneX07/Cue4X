using System.CommandLine;
using System.Security.Cryptography;
using System.Text.Json;
using Cue4X.Core;

namespace Cue4X.Cli;

internal static class Placements
{
    internal sealed record Page(Placement[] Items, int Completed, int Offset);

    internal sealed record Request(string[] Ids, string? StreamingLevel)
    {
        public Page Read(GameMount mount, ResourceIndex index, int offset, int limit, CancellationToken token)
        {
            if (Ids.Length is < 1 or > 100) throw new SelectionError("invalid_argument");
            var items = new List<Placement>();
            var completed = 0;
            foreach (var id in Ids)
            {
                token.ThrowIfCancellationRequested();
                if (items.Count == limit) break;
                try
                {
                    foreach (var placement in ScenePlacements.Read(mount, index, id, StreamingLevel, token, offset))
                    {
                        if (items.Count == limit) return new(items.ToArray(), completed, placement.ActorIndex!.Value);
                        items.Add(placement);
                    }
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
                catch (SelectionError error)
                {
                    items.Add(new(id, StreamingLevel: StreamingLevel, Code: error.Code, MountChange: error.MountChange));
                }
                catch (CUE4Parse.UE4.Exceptions.MappingException) { items.Add(new(id, Code: "mapping_required")); }
                catch (Exception) { items.Add(new(id, Code: "decode_failed")); }
                completed++;
                offset = 0;
            }
            return new(items.ToArray(), completed, offset);
        }
    }

    public static Command Create()
    {
        var target = new Argument<string>("id") { Arity = ArgumentArity.ZeroOrOne, Description = "World object ID from inspect." };
        var file = new Option<string>("--ids-file") { Description = "1–10000 World IDs, one per line, UTF-8, up to 4 MiB. Excludes id and --streaming-level." };
        var link = new Option<string>("--streaming-level") { Description = "One direct LevelStreamingAlwaysLoaded object ID in the selected World package." };
        var profile = new Option<string>("--profile") { Description = "Profile name or JSON file. Defaults to CUE4X_PROFILE." };
        var independent = new Option<bool>("--no-daemon") { Arity = ArgumentArity.Zero, Description = "Mount in this process." };
        var (limit, cursor) = Paging.Options();
        var command = new CliCommand("placements", "Read unattached actor root transforms in a World without exporting geometry.",
            "cue4x placements 'obj:<version>:Fixture/Content/Stage.uasset#0' --limit 100",
            new
            {
                required = new[] { "items", "next", "partial", "coverage" },
                items = new[] { new { id = "requested World ID", worldSlot = "integer", sourceWorld = "World owning the actors",
                    streamingLevel = "selected instance ID or null", streamingSlot = "integer|null",
                    levelTransform = "source to parent World, identity for persistent level",
                    actorIndex = "index in Level.Actors", actor = "object ID", actorSlot = "integer", name = "actor name", type = "actor class",
                    root = "component ID", rootSlot = "integer", transform = "actor root to source World",
                    code = "failure only, identity fields when known" } },
                coordinates = "UE centimeters, Z up. Each transform has translation [x,y,z], rotation quaternion [x,y,z,w], scale [x,y,z]. Defaults zero, identity, one. Apply scale then rotation then translation, root first then level.",
                next = "cursor|null, repeat the same input even on empty pages", partial = "boolean",
                coverage = new { scanned = "integer", skipped = "integer" },
                failure = "Mixed errors or incomplete mount exit 6. A failed World in a list retains its row and cursor. No actors gives an empty page."
            })
        {
            Cost = "Read persistent level and actor roots in input order. No mesh or heightmap conversion.",
            Recovery = "Use World object IDs from inspect. Check failed items and coverage. Follow next with the same input.",
            Errors = ["invalid_argument", "invalid_field", "io_error", "invalid_cursor", "stale_cursor", "stale_id", "not_found", "ambiguous_source",
                "profile_required", "mount_failed", "unsupported", "mapping_required", "decode_failed", "daemon_unavailable", "partial"]
        };
        command.Add(target);
        command.Add(file);
        command.Add(link);
        command.Add(profile);
        command.Add(independent);
        command.Add(limit);
        command.Add(cursor);
        command.SetAction((p, cancellation) => Task.FromResult(Profiles.Execute(() =>
        {
            var id = p.GetValue(target);
            var list = p.GetValue(file);
            var streaming = p.GetValue(link);
            if ((id == null) == (list == null) || list != null && streaming != null)
                return Output.Invalid("Supply one World ID with optional --streaming-level or use --ids-file.");
            var ids = list != null ? BatchInput.Read(list) : [id!];
            if (ids == null) return Output.Invalid("Supply 1–10000 UTF-8 World IDs, one per line, up to 4 MiB.");
            try
            {
                if (id != null && ResourceId.Parse(id).Slot == null || streaming != null && ResourceId.Parse(streaming).Slot == null)
                    return Output.Invalid("Use object IDs from inspect.");
                return Run(ids, list != null, streaming, p.GetValue(profile) ?? Environment.GetEnvironmentVariable("CUE4X_PROFILE"),
                    p.GetValue(limit), p.GetValue(cursor), p.GetValue(independent), cancellation);
            }
            catch (SelectionError) { return Output.Invalid("Use object IDs from inspect."); }
            catch (Daemon.Unavailable unavailable) { return Daemon.Error(unavailable); }
        })));
        return command;
    }

    private static int Run(string[] ids, bool batch, string? streaming, string? selection, int size, string? token,
        bool independent, CancellationToken cancellation)
    {
        var key = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { ids, batch, streaming })));
        Paging Pages(string version, int offset) => new("placements", version, $"{key}:{offset}");
        var position = 0;
        var offset = 0;
        var version = "";
        if (token != null)
        {
            var parts = token.Split('/', 2);
            if (parts.Length != 2 || !int.TryParse(parts[0], out offset) || offset < 0) return Paging.InvalidCursor();
            version = parts[1].Split('.')[0];
            if (!ResourceId.ValidVersion(version)) return Paging.InvalidCursor();
            if (Pages(version, offset).Validate(size, parts[1], out position) is int invalid) return invalid;
            if (position > ids.Length) return Paging.InvalidCursor();
            position--;
        }
        else if (Pages("", 0).Validate(size, null, out _) is int failure) return failure;
        if (string.IsNullOrWhiteSpace(selection))
            return Output.Error(Exit.Unavailable, "profile_required", "A profile is required.", "Pass --profile or set CUE4X_PROFILE.");

        var targets = ids[position..Math.Min(ids.Length, position + size)];
        var query = new Inspect.Query("", [], offset, size, [], null, null, CursorVersion: version, Scene: new(targets, streaming));
        var settings = Profiles.Read(selection);
        MountInfo info;
        Inspect.Page? result;
        try { (info, _, result, _, _) = Daemon.Query(selection, settings, independent, null, cancellation, query); }
        catch (Daemon.Unavailable) { throw; }
        catch (Exception) { return Output.Error(Exit.Unavailable, "mount_failed", "Cannot mount game data.", "Run profile check."); }
        if (token != null && info.Version != version) return Paging.StaleCursor(new(version, info.Version));
        if (result?.Scene is not { } page)
            return Output.Error(Exit.Unavailable, result?.Error ?? "decode_failed", "Cannot read actor placements.", "Verify the World and mappings.");
        position += page.Completed;
        var next = position < ids.Length ? $"{page.Offset}/{Pages(info.Version, page.Offset).Next(true, position + 1)}" : null;
        var partial = info.Partial || page.Items.Any(row => row.Code != null);
        if (!batch && page.Items is [{ Actor: null, Code: { } code } error] && next == null && !(info.Partial && code == "not_found"))
        {
            if (code == "stale_id") return ConversionError.Describe(code, change: error.MountChange).Write(Exit.Conflict);
            var exit = code switch
            {
                "invalid_argument" => Exit.InvalidRequest, "not_found" => Exit.NotFound, "ambiguous_source" => Exit.Conflict,
                _ => Exit.Unavailable
            };
            return Output.Error(exit, code, "Cannot read the selected World.", "Inspect the World and any direct streaming link.");
        }
        var coverage = new { scanned = info.Mounted + info.LooseFiles, skipped = info.Unavailable };
        Output.Json(new { page.Items, next, partial, coverage });
        return partial ? Output.Error(Exit.Partial, "partial", "Incomplete actor placements.",
            "Check coverage and failed rows. Continue with next even on empty pages.") : 0;
    }
}
