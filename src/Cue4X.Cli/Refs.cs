using System.CommandLine;
using System.Text.Json;
using Cue4X.Core;

namespace Cue4X.Cli;

internal static class Refs
{
    internal static readonly string[] SelectableFields = ["id", "path"];

    public static Command Create()
    {
        var target = new Argument<string>("id") { Description = "Package ID from search." };
        var profile = new Option<string>("--profile") { Description = "Profile name or JSON file. Defaults to CUE4X_PROFILE." };
        var fields = new Option<string>("--fields") { Description = $"Comma-separated {string.Join(',', SelectableFields)}. Always retains id." };
        var independent = new Option<bool>("--no-daemon") { Arity = ArgumentArity.Zero, Description = "Mount in this process." };
        var (limit, cursor) = Paging.Options();
        var command = new CliCommand("refs", "List direct incoming package imports from IoStore headers or cooked Pak import tables. Excludes soft references and property scans.",
            "cue4x refs 'pkg:<version>:Fixture/Content/Target.uasset' --fields path",
            new
            {
                input = "One package ID without an object slot. --fields always retains id. Path is projected. Coverage outside counts other formats, failed counts unreadable entries within scope.",
                source = "live|index", required = new[] { "source", "scope", "items", "next", "partial", "coverage" },
                modes = new
                {
                    iostore = new { scope = "iostore-imports", itemRequired = new[] { "id" }, fields = SelectableFields, partial = "skipped > 0" },
                    pak = new { scope = "pak-imports", itemRequired = new[] { "id" }, fields = SelectableFields, partial = "skipped > 0" },
                    unsupported = new { when = "No usable IoStore entry, or unsupported target type", exit = 5, stdout = "empty", stderr = "unsupported" }
                },
                failure = "Exit 6 can have only stderr for an absent target on an incomplete mount.",
                scope = "iostore-imports", items = new[] { new { id = "package ID", path = "string" } },
                next = "string|null", partial = "boolean", coverage = new { scanned = "integer", skipped = "integer", outside = "integer", failed = "integer" }
            })
        {
            Cost = "Read IoStore headers or a matching Pak index under Cue4X/indexes in the caller’s configuration home. Without a usable index each Pak page scans packages. Run index build for repeated Pak queries.",
            Errors = ["invalid_argument", "invalid_field", "invalid_cursor", "stale_cursor", "stale_id", "not_found",
                "ambiguous_source", "profile_required", "mount_failed", "unsupported", "daemon_unavailable", "partial"],
            Recovery = "Search again for current IDs. Check coverage, archive access and package headers.",
            Fields = SelectableFields
        };
        command.Add(independent);
        command.Add(target);
        command.Add(profile);
        command.Add(fields);
        command.Add(limit);
        command.Add(cursor);
        command.SetAction((p, cancellation) => Task.FromResult(Profiles.Execute(() =>
        {
            var selection = p.GetValue(profile) ?? Environment.GetEnvironmentVariable("CUE4X_PROFILE");
            var token = p.GetValue(cursor);
            var size = p.GetValue(limit);
            try
            {
                var id = ResourceId.Parse(p.GetValue(target)!);
                if (!id.IsPackage || id.Slot != null) throw new SelectionError("invalid_argument");
                var projection = p.GetValue(fields)?.Split(',').Distinct().ToArray() ?? SelectableFields;
                foreach (var field in projection)
                    if (!SelectableFields.Contains(field))
                        return Output.Error(Exit.InvalidRequest, "invalid_field", "Unknown refs field.", string.Join(",", SelectableFields), field);

                var key = JsonSerializer.Serialize(new { target = id.ToString(), projection });
                if (token != null && !ResourceId.ValidVersion(token.Split('.')[0])) return Paging.InvalidCursor();
                var paging = new Paging("refs", id.Version, key);
                if (paging.Validate(size, token, out var position) is int failure) return failure;
                if (string.IsNullOrWhiteSpace(selection))
                    return Output.Error(Exit.Unavailable, "profile_required", "A profile is required.", "Pass --profile or set CUE4X_PROFILE.");
                var settings = Profiles.Read(selection);
                var query = new Inspect.Query(id.ToString(), [], position, size, projection, null, null, Incoming: true);
                var (info, _, result, _, _) = Daemon.Query(selection, settings, p.GetValue(independent), null, cancellation, query);
                if (new Paging("refs", info.Version, key).Validate(size, token, out _, mounted: true) is int invalid) return invalid;
                if (result!.Error == "stale_id")
                    return ConversionError.Describe("stale_id", change: new(id.Version, info.Version)).Write(Exit.Conflict);
                if (result.Error == "invalid_cursor") return Paging.InvalidCursor();
                if (result.Error == "not_found" && info.Partial) return Partial();
                if (result.Error == "unsupported")
                    return Output.Error(Exit.Unavailable, "unsupported", "Target lacks a usable IoStore entry or traditional Pak source.",
                        "Select a Pak package or a package indexed in an IoStore header.");
                if (result.Error == "decode_failed")
                    return Output.Error(Exit.Unavailable, "mount_failed", "Cannot read the package index.", "Check archive access.");
                if (result.Error != null) throw new SelectionError(result.Error);
                var coverage = new { scanned = result.Scanned, skipped = result.Skipped + info.Unavailable, outside = result.Outside, failed = result.Failed };
                var partial = coverage.skipped > 0;
                Output.Json(new { scope = result.Scope, source = result.Source, items = result.Items, next = paging.Next(result.More, position + size), partial, coverage });
                return partial ? Partial() : 0;
            }
            catch (Daemon.Unavailable unavailable) { return Daemon.Error(unavailable); }
            catch (SelectionError error)
            {
                var exit = error.Code switch
                {
                    "not_found" => Exit.NotFound,
                    "ambiguous_source" => Exit.Conflict,
                    "invalid_argument" => Exit.InvalidRequest,
                    _ => Exit.Unavailable
                };
                return Output.Error(exit, error.Code, "Cannot query incoming imports.",
                    "Check the package ID, then repeat search for current IDs.");
            }
            catch (Exception)
            {
                return Output.Error(Exit.Unavailable, "mount_failed", "Cannot mount game data.", "Run profile check.");
            }
        })));
        return command;
    }

    internal static int Partial() => Output.Error(Exit.Partial, "partial", "Some sources could not be scanned.", "Check scope, coverage, archive access and package headers.");
}
