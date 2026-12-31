using System.CommandLine;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Cue4X.Core;

namespace Cue4X.Cli;

internal static class Search
{
    internal static readonly string[] SelectableFields = ["id", "path", "kind"];

    internal sealed record Row(string? Id, string Path, string Kind, string? Type = null, string? At = null, long? Count = null, long? Bytes = null, TextHit? Hit = null, PathCheck? Check = null);
    internal sealed record Page(Row[] Rows, int Conflicts, string? FirstConflict, ScanCoverage? Scan = null, string? Scope = null, IReadOnlyList<string>? ConflictSources = null, ScanPosition? Start = null);

    internal sealed record Filter(string Query, string Directory, string Kind, bool Direct, string? Extension,
        string Match, int Offset, int Size, string Version, ScanOptions? Scan = null, string[]? Paths = null, ScanPosition? Resume = null)
    {
        public ResourceSearch Compile() => new(Scan?.Mode == "text" ? "" : Query, Directory, Kind, Direct, Extension, Match);

        public string Key(string[] projection) => Paths != null
            ? "paths:" + Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(Paths)))
            : JsonSerializer.Serialize(new
        {
            query = Query, directory = Directory, type = Kind, direct = Direct, extension = Extension, match = Match, projection, Scan
        });

        public Page? Find(GameMount mount, Func<ResourceIndex> getIndex, CancellationToken cancellation = default, Action<int>? progress = null)
        {
            if (Offset < 0 || Size is < 1 or > 100)
                throw new InvalidDataException();
            if (Version.Length > 0 && Version != mount.Info.Version)
                return null;
            var index = getIndex();
            if (Paths != null)
            {
                var checks = index.CheckPaths(Paths.Skip(Offset).Take(Size + 1), mount.Info.Partial, cancellation);
                return new Page(checks.Select(check => new Row(null, "", "", Check: check)).ToArray(),
                    index.Conflicts.Count, index.Conflicts.FirstOrDefault()?.Path, Scope: "present",
                    ConflictSources: index.Conflicts.FirstOrDefault()?.Sources.Take(4).ToArray());
            }
            var page = Scan?.Run(this, mount, index, cancellation, progress) ?? new Page(
                Compile().Find(index, cancellation).Skip(Offset).Take(Size + 1)
                    .Select(row => new Row(row.Id?.ToString(), row.Path, row.Kind)).ToArray(),
                index.Conflicts.Count, index.Conflicts.FirstOrDefault()?.Path);
            page = page with { ConflictSources = index.Conflicts.FirstOrDefault()?.Sources.Take(4).ToArray() };
            if (Directory.Length == 0 || page.Rows.Length > 0)
                return page with { Scope = "present" };

            var prefix = Directory + "/";
            foreach (var entry in index.Entries)
            {
                cancellation.ThrowIfCancellationRequested();
                if (entry.Id.Path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    return page with { Scope = "present" };
            }
            return page with { Scope = mount.Info.Partial || page.Conflicts > 0 ? "unknown" : "missing" };
        }
    }

    public static Command Create()
    {
        var text = new Argument<string>("text") { Arity = ArgumentArity.ZeroOrOne, Description = "Path substring by default. Required content substring for --scan text." };
        var pathsFile = new Option<string>("--paths-file") { Description = "Check 1–10000 exact virtual paths in input order (UTF-8, one per line, up to 4 MiB). Excludes text, filters, fields and scans." };
        var profile = new Option<string>("--profile") { Description = "Profile name or JSON file with root or roots. Defaults to CUE4X_PROFILE." };
        var under = new Option<string>("--under") { Description = "Directory path without trailing slash." };
        var kind = new Option<string>("--kind") { Description = "package (default), file, directory or all. Text defaults to all resources, skipping directories. --type restricts text to packages." };
        var children = new Option<bool>("--children") { Description = "Direct children only. Try --kind all --children to see folders at the root." };
        var ext = new Option<string>("--ext") { Description = "Final file extension, e.g. uasset." };
        var mode = new Option<string>("--match") { Description = "Case-insensitive literal substring (default), full-path glob (* and ? cross /) or non-backtracking regex (use ^ and $ to anchor)." };
        var fields = new Option<string>("--fields") { Description = $"Comma-separated {string.Join(',', SelectableFields)}. Retains resource IDs and directory paths." };
        var scan = new Option<string>("--scan") { Description = "exports reads class metadata, properties decodes top-level tags. text searches decoded strings, names, display text and table entries, plain text, Lua source, JSON strings and localization by ordinal case-insensitive substring. Use --under to narrow. Up to 100 packages plus 100 text files (8 MiB each, 32 MiB total). Follow next even on empty text pages. Larger --limit values reduce repeated decoding." };
        var objectType = new Option<string>("--type") { Description = "Exact export class with --scan." };
        var property = new Option<string>("--property") { Description = "Exact top-level name with --scan properties. Each occurrence retains at." };
        var value = new Option<string>("--value") { Description = "JSON scalar with --property (quoted string, number, boolean or null)." };
        var group = new Option<string>("--group") { Description = "directory or size from index, type with --scan exports. Excludes --fields. See cue4x schema search for row fields and inspect selectors." };
        var background = new Option<bool>("--async") { Arity = ArgumentArity.Zero, Description = "Queue this page on Windows x64. Use jobs status and jobs result. Excludes --no-daemon." };
        var independent = new Option<bool>("--no-daemon") { Arity = ArgumentArity.Zero, Description = "Mount in this process." };
        var (limit, cursor) = Paging.Options();
        var command = new CliCommand("search", "Browse effective paths, group indexed sizes or explicitly scan package objects and documents.",
            "cue4x search Shield --limit 5", new
            {
                submission = Jobs.Shape, scan = ScanCoverage.Shape,
                required = new[] { "items", "scope", "next", "partial", "coverage" },
                projection = "Resources retain id. path and kind default on, selectable with --fields. Groups exclude --fields.",
                modes = new
                {
                    checks = new { when = "--paths-file", itemRequired = new[] { "input", "status" },
                        status = "found (path, kind, id), candidate (unique case alternative path, reason=case), not_found, unknown (partial mount), ambiguous_source (path, sources), invalid_argument" },
                    paths = new { when = "Default package paths. Use --kind file or all for files.", itemRequired = new[] { "id" }, follow = "Pass id to inspect." },
                    directories = new { when = "--kind all or directory without --ext. --children limits depth for all kinds.", directoryRequired = new[] { "path", "kind" }, follow = "Directories lack id. Repeat with --under path." },
                    groups = new { when = "--group directory or size on indexed packages or files", itemRequired = new[] { "group", "count", "bytes" } },
                    exports = new { when = "--scan exports", itemRequired = new[] { "id", "type" }, follow = "Inspect object id. --group type replaces rows with group,count only." },
                    properties = new { when = "--scan properties requires exact --property, optional --value JSON scalar including null", itemRequired = new[] { "id", "type", "at" }, follow = "inspect <id> --at <at> for each occurrence" },
                    text = new
                    {
                        when = "--scan text requires literal content. Defaults to all. --type selects packages and conflicts with --kind file. No grouping or property filters.",
                        itemRequired = new[] { "id", "source", "context" },
                        objectOnly = "type",
                        inspect = new
                        {
                            property = "Object id + --at",
                            stringTable = "stringTable.key and stringTable.value require index. Object id + --entry index. Add --at /0 for key or /1 for value.",
                            dataTable = "dataTable.name and dataTable.field require index. Object id + --entry index. dataTable.field also requires --at relative to row.",
                            text = "File id + --offset offset (plain text and Lua source)",
                            documents = "json.string, locres.* and locmeta.*: file id + --at. Keep distinct ids across cultures."
                        }
                    },
                    submission = Jobs.Submission,
                    result = "jobs result <id> adds resultNext (string|null). Drain with --cursor on that job before using next."
                },
                constraints = new
                {
                    objects = "exports and properties require path text or --under, package kind and optional exact --type. --property and --value only for properties.",
                    scope = "Directory before filtering. Missing requires complete index evidence. coverage describes mount and conflicts.",
                    paging = "Use next with --cursor on identical search until null. Synchronous scans include resultNext=null.",
                    scan = "Only --scan adds scan. packages counts attempts and exports counts slots. failed counts errors. truncated means a bound excluded work. Failed operations, unsupported text values or truncation imply incomplete, partial and exit 6 even without hits.",
                    text = "Only text adds scan.text. visited counts nodes and table entries or rows. matches counts values before paging. Each search page recomputes the current window. Keep filters fixed when following next, including on empty pages. unsupported counts unsupported values or tables. mappingRequired is part of failed. files counts attempts including oversized failures, fileBytes sums admitted sizes. Over 8 MiB fails and continues. Beyond 100 files or 32 MiB stops before admission. limit identifies truncation or is null."
                },
                items = new[] { new { id = "string (resources only)", path = "string", kind = "package|file|directory|object", type = "export class", at = "property or document selector", source = "property|stringTable.key|stringTable.value|dataTable.name|dataTable.field|text|json.string|locres.namespace|locres.key|locres.translation|locmeta.nativeCulture|locmeta.nativeLocRes|locmeta.compiledCultures", offset = "Unicode scalar position in plain text", index = "zero-based table entry or row for inspect --entry with id and optional row-relative --at", context = "text excerpt", group = "bucket key", count = "integer", bytes = "indexed bytes" } },
                scope = "present|missing|unknown", next = "string|null", partial = "boolean", coverage = new { sourceScope = "profile-root", unavailableRoots = "string[]", globalConflict = "boolean", globalSources = "string[]", gameCoverage = "unknown", excludeDirectories = "string[]", excluded = "integer (directories pruned)", mounted = "integer", ignored = "integer", looseFiles = "integer", scanned = "integer", skipped = "integer", conflicts = "integer", conflictSources = "string[]|null" }
            })
        {
            Cost = "Index only by default. --scan reads up to 100 packages and 10000 exports per page. Text and properties decode objects. Text visits 100000 nodes to depth 32. Incomplete scans exit 6.",
            Errors = ["invalid_argument", "invalid_field", "invalid_cursor", "stale_cursor", "profile_required",
                "io_error", "mount_failed", "daemon_unavailable", "ambiguous_source", "partial", "queue_full", "internal"],
            Recovery = "Retry queue_full later. Check filters and profile, restart paging after inventory changes.",
            Fields = SelectableFields
        };
        command.Add(scan);
        command.Add(pathsFile);
        command.Add(objectType);
        command.Add(property);
        command.Add(value);
        command.Add(group);
        command.Add(background);
        command.Add(text);
        command.Add(profile);
        command.Add(independent);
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
            if (p.GetValue(background) && p.GetValue(independent))
                return Output.Invalid("--async requires the daemon. Omit --no-daemon.");
            var projection = p.GetValue(fields)?.Split(',') ?? SelectableFields;
            foreach (var field in projection)
                if (!SelectableFields.Contains(field))
                    return Output.Error(Exit.InvalidRequest, "invalid_field", "Unknown search field.",
                        $"Choose {string.Join(", ", SelectableFields[..^1])} or {SelectableFields[^1]}.", field);

            var query = p.GetValue(text) ?? "";
            var directory = p.GetValue(under) ?? "";
            var type = p.GetValue(kind) ?? (p.GetValue(scan) == "text" ? "all" : "package");
            var direct = p.GetValue(children);
            var extension = p.GetValue(ext);
            var match = p.GetValue(mode) ?? "literal";
            var options = new ScanOptions(p.GetValue(scan), p.GetValue(objectType), p.GetValue(property), p.GetValue(value), p.GetValue(group));
            if (options.Mode == "text" && type == "all" && options.Type != null) type = "package";
            var requested = options.Mode != null || options.Type != null || options.Property != null || options.Value != null || options.Group != null;
            string[]? paths = null;
            if (p.GetValue(pathsFile) is { } file)
            {
                if (requested || p.GetValue(text) != null || p.GetValue(under) != null || direct || extension != null ||
                    p.GetValue(mode) != null || p.GetValue(kind) != null || p.GetValue(fields) != null)
                    return Output.Invalid("Use --paths-file without text, filters, fields or scans.");
                paths = BatchInput.Read(file);
                if (paths == null) return Output.Invalid("Supply 1–10000 UTF-8 paths, one per line, up to 4 MiB.");
            }
            if (directory.EndsWith('/') || directory.EndsWith('\\'))
                return Output.Invalid("Use --under Fixture/Content without a trailing slash.");
            if (options.Mode == "text" && (query.Length == 0 || match != "literal"))
                return Output.Invalid("Use search Farewell --scan text with a literal substring.");
            if (options.Mode is "properties" or "exports" && directory.Length + query.Length == 0)
                return Output.Invalid("Provide path text or --under Fixture/Content to bound the scan.");
            if (options.Mode == "properties" && string.IsNullOrEmpty(options.Property))
                return Output.Invalid("--scan properties requires --property with a top-level name.");
            if (options.Mode == "properties" && !options.ValidValue())
                return Output.Invalid("""Use --value with a JSON scalar (string, number, boolean or null). In PowerShell 7.3+ Standard mode use --value '"Shield"'.""");
            if (requested &&
                (!options.Valid(type, directory, query) || options.Group != null && p.GetValue(fields) != null))
                return Output.Invalid("Check scan scope, filters and grouping in search help. Groups have fixed fields.");
            var filter = new Filter(query, directory, type, direct, extension, match, 0, p.GetValue(limit), "", requested ? options : null, paths);
            try
            {
                filter.Compile();
            }
            catch (Exception error) when (error is ArgumentException or NotSupportedException)
            {
                return Output.Error(Exit.InvalidRequest, "invalid_argument", "Invalid path, filter or pattern.",
                    "Check search help and use a non-backtracking expression.");
            }

            var key = filter.Key(projection);
            var size = p.GetValue(limit);
            var token = p.GetValue(cursor);
            if (token?.Contains('/') == true)
            {
                var parts = token.Split('/');
                if (options.Mode != "text" || parts.Length != 4 ||
                    !int.TryParse(parts[1], out var input) || input < 0 ||
                    !int.TryParse(parts[2], out var slot) || slot < 0 ||
                    !int.TryParse(parts[3], out var nodes) || nodes < 0)
                    return Paging.InvalidCursor();
                filter = filter with { Resume = new(input, slot, nodes) };
                token = parts[0];
            }
            var version = token?.Split('.')[0] ?? "";
            if (token != null && !ResourceId.ValidVersion(version)) return Paging.InvalidCursor();
            var cursorKey = key + filter.Resume?.Suffix();
            if (new Paging("search", version, cursorKey).Validate(size, token, out var offset) is int errorCode)
                return errorCode;
            if (filter.Resume != null) offset--;

            var selection = p.GetValue(profile) ?? Environment.GetEnvironmentVariable("CUE4X_PROFILE");
            if (string.IsNullOrWhiteSpace(selection))
                return Output.Error(Exit.Unavailable, "profile_required", "A profile is required.", "Pass --profile or set CUE4X_PROFILE.");
            if (p.GetValue(background))
                return Jobs.Call(() => Daemon.Jobs("submit", cancellation, selection: selection,
                    filter: filter with { Offset = offset, Version = version }, fields: projection));
            var settings = Profiles.Read(selection);
            try
            {
                var (info, result, _, _, _) = Daemon.Query(selection, settings, p.GetValue(independent),
                    filter with { Offset = offset, Version = version }, cancellation);
                var paging = new Paging("search", info.Version, key);
                if (token != null && version != info.Version) return Paging.StaleCursor(new(version, info.Version));
                return Write(info, result!, projection, paging, offset, size);
            }
            catch (Daemon.Unavailable unavailable)
            {
                return Daemon.Error(unavailable);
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

    internal static int Write(MountInfo info, Page result, string[] projection, Paging paging, int offset, int size,
        Paging? snapshot = null, int start = 0, int count = 100)
    {
        var page = result.Rows;
        if (offset > 0 && page.Length == 0) return Paging.InvalidCursor();
        var items = page.Take(size).Skip(start).Take(count).Select(row =>
        {
            var item = new Dictionary<string, object>();
            if (row.Check is { } check)
            {
                item["input"] = check.Input;
                item["status"] = check.Status;
                if (check.Path != null) item["path"] = check.Path;
                if (check.Id != null) item["id"] = check.Id;
                if (check.Kind != null) item["kind"] = check.Kind;
                if (check.Sources != null) item["sources"] = check.Sources;
                if (check.Status == "candidate") item["reason"] = "case";
                return item;
            }
            if (row.Count != null)
            {
                item["group"] = row.Path;
                item["count"] = row.Count;
                if (row.Bytes != null) item["bytes"] = row.Bytes;
                return item;
            }
            if (row.Hit is { } hit)
            {
                item["source"] = hit.Source;
                item["context"] = hit.Context;
                if (hit.Offset != null) item["offset"] = hit.Offset;
                if (hit.Index != null) item["index"] = hit.Index;
            }
            if (row.Type != null) item["type"] = row.Type;
            if (row.At != null) item["at"] = row.At;
            if (row.Id != null) item["id"] = row.Id;
            if (row.Id == null || projection.Contains("path")) item["path"] = row.Path;
            if (row.Id == null || projection.Contains("kind")) item["kind"] = row.Kind;
            return item;
        });
        var conflicts = result.Conflicts;
        var more = page.Length > size;
        var next = paging.Next(more, offset + size);
        if ((more ? result.Start : result.Scan?.Resume) is { } position)
        {
            var suffix = position.Suffix();
            next = paging.WithSuffix(suffix).Next(true, more ? offset + size + 1 : 1) + suffix;
        }
        var output = new
        {
            items, scope = result.Scope, next,
            partial = info.Partial || conflicts > 0 || result.Scan?.Incomplete == true,
            coverage = new { sourceScope = "profile-root", info.UnavailableRoots, info.GlobalConflict, info.GlobalSources, gameCoverage = "unknown", info.ExcludeDirectories, info.Excluded, info.Mounted, info.Ignored, info.LooseFiles, scanned = info.Mounted + info.LooseFiles, skipped = info.Unavailable, conflicts, result.ConflictSources }
        };
        if (result.Scan != null)
            Output.Json(new { items, output.scope, output.next, output.partial, output.coverage, scan = result.Scan,
                resultNext = snapshot?.Next(Math.Min(page.Length, size) > start + count, start + count) });
        else if (snapshot == null) Output.Json(output);
        else Output.Json(new { items, output.scope, output.next, output.partial, output.coverage, resultNext = snapshot.Next(Math.Min(page.Length, size) > start + count, start + count) });
        if (result.Scan?.Incomplete == true)
            return Output.Error(Exit.Partial, "partial", "Scan coverage is incomplete.",
                result.Scan.Resume != null ? "Follow next with the original search and --cursor. For jobs, drain resultNext first." :
                "Narrow the scope and check mappings.");
        if (info.Partial)
            return Output.Error(Exit.Partial, "partial", info.GlobalConflict ? "Conflicting global metadata prevents IoStore package decoding. Narrow the profile roots." : "Some sources are unavailable.", "Verify archive access and keys.");
        if (conflicts > 0)
            return Output.Error(Exit.Conflict, "ambiguous_source", "Equal priority sources conflict at " + result.FirstConflict,
                "Resolve duplicate sources and restart search.");
        return 0;
    }
}
