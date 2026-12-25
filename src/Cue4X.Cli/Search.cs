using System.CommandLine;
using System.Text.Json;
using System.Text.RegularExpressions;
using Cue4X.Core;

namespace Cue4X.Cli;

internal static class Search
{
    public static Command Create()
    {
        var text = new Argument<string>("text") { Arity = ArgumentArity.ZeroOrOne, Description = "Case-insensitive path substring. Omit to browse." };
        var profile = new Option<string>("--profile") { Description = "Profile name or JSON file. Defaults to CUE4X_PROFILE." };
        var under = new Option<string>("--under") { Description = "Directory path without trailing slash." };
        var kind = new Option<string>("--kind") { Description = "package (default), file, directory or all." };
        var children = new Option<bool>("--children") { Description = "Only direct children of --under or the root." };
        var ext = new Option<string>("--ext") { Description = "Final file extension, e.g. uasset." };
        var mode = new Option<string>("--match") { Description = "literal (default), glob (* and ? on full path) or regex (non-backtracking)." };
        var fields = new Option<string>("--fields") { Description = "Comma-separated id,path,kind. Retains resource IDs and directory paths." };
        var (limit, cursor) = Paging.Options();
        var command = new CliCommand("search", "Browse effective paths without decoding packages.",
            "cue4x search Shield --limit 5", new
            {
                items = new[] { new { id = "string (resources only)", path = "string", kind = "package|file|directory" } },
                next = "string|null", partial = "boolean", coverage = new { scanned = "integer", skipped = "integer", conflicts = "integer" }
            })
        {
            Cost = "Mount local indexes and scan effective paths.",
            Errors = ["invalid_argument", "invalid_field", "invalid_cursor", "stale_cursor", "profile_required",
                "io_error", "mount_failed", "ambiguous_source", "partial", "internal"],
            Recovery = "Check filters and profile, restart paging after inventory changes."
        };
        command.Add(text);
        command.Add(profile);
        command.Add(under);
        command.Add(kind);
        command.Add(children);
        command.Add(ext);
        command.Add(mode);
        command.Add(fields);
        command.Add(limit);
        command.Add(cursor);
        command.SetAction((p, cancellation) => Task.FromResult(Profiles.Execute(() =>
        {
            var projection = p.GetValue(fields)?.Split(',') ?? ["id", "path", "kind"];
            foreach (var field in projection)
                if (field is not ("id" or "path" or "kind"))
                    return Output.Error(Exit.InvalidRequest, "invalid_field", "Unknown search field.",
                        "Choose id, path or kind.", field);

            var query = p.GetValue(text) ?? "";
            var directory = p.GetValue(under) ?? "";
            var type = p.GetValue(kind) ?? "package";
            var direct = p.GetValue(children);
            var extension = p.GetValue(ext);
            var match = p.GetValue(mode) ?? "literal";
            ResourceSearch search;
            try
            {
                search = new(query, directory, type, direct, extension, match);
            }
            catch (Exception error) when (error is ArgumentException or NotSupportedException)
            {
                return Output.Error(Exit.InvalidRequest, "invalid_argument", "Invalid path, filter or pattern.",
                    "Check search help and use a non-backtracking expression.");
            }

            var key = JsonSerializer.Serialize(new { query, directory, type, direct, extension, match, projection });
            var size = p.GetValue(limit);
            var token = p.GetValue(cursor);
            var version = token?.Split('.')[0] ?? "";
            if (token != null && !ResourceId.ValidVersion(version)) return Paging.InvalidCursor();
            if (new Paging("search", version, key).Validate(size, token, out var offset) is int errorCode)
                return errorCode;

            var selection = p.GetValue(profile) ?? Environment.GetEnvironmentVariable("CUE4X_PROFILE");
            if (string.IsNullOrWhiteSpace(selection))
                return Output.Error(Exit.Unavailable, "profile_required", "A profile is required.", "Pass --profile or set CUE4X_PROFILE.");
            var settings = Profiles.Read(selection);
            try
            {
                using var mount = GameMount.Open(settings, cancellation);
                var info = mount.Info;
                var paging = new Paging("search", info.Version, key);
                if (paging.Validate(size, token, out _) is int failure) return failure;
                var index = new ResourceIndex(mount);
                var page = search.Find(index).Skip(offset).Take(size + 1).ToArray();
                if (offset > 0 && page.Length == 0) return Paging.InvalidCursor();
                var items = page.Take(size).Select(row =>
                {
                    var item = new Dictionary<string, string>();
                    if (row.Id != null) item["id"] = row.Id.ToString();
                    if (row.Id == null || projection.Contains("path")) item["path"] = row.Path;
                    if (row.Id == null || projection.Contains("kind")) item["kind"] = row.Kind;
                    return item;
                });
                var conflicts = index.Conflicts.Count;
                Output.Json(new
                {
                    items, next = paging.Next(page.Length > size, offset + size),
                    partial = info.Partial || conflicts > 0,
                    coverage = new { scanned = info.Mounted + info.LooseFiles, skipped = info.Unavailable, conflicts }
                });
                if (info.Partial)
                    return Output.Error(Exit.Partial, "partial", "Some archives are unavailable.", "Verify archive access and keys.");
                if (conflicts > 0)
                    return Output.Error(Exit.Conflict, "ambiguous_source", "Equal priority sources conflict at " + index.Conflicts[0].Path,
                        "Resolve duplicate sources and restart search.");
                return 0;
            }
            catch (RegexMatchTimeoutException)
            {
                return Output.Error(Exit.InvalidRequest, "invalid_argument", "Pattern timed out.", "Simplify the expression.");
            }
            catch (Exception)
            {
                return Output.Error(Exit.Unavailable, "mount_failed", "Cannot search game data.", "Run profile check and verify archives.");
            }
        })));
        return command;
    }
}
