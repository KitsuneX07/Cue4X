using System.CommandLine;
using System.CommandLine.Parsing;
using System.Text.Json;
using Cue4X.Core;

namespace Cue4X.Cli;

internal static partial class Inspect
{
    internal static readonly string[] PackageFields = ["id", "slot", "name", "type"];
    internal static readonly string[] ItemFields = ["at", "name", "type", "count", "value", "truncated"];
    internal static readonly string[] SelectableFields = [.. PackageFields, .. ItemFields.Where(field => !PackageFields.Contains(field))];

    private static string PageKey(string target, string? selector, string[] projection, int? entry, bool scan)
    {
        var key = JsonSerializer.Serialize(new { target, selector, projection });
        if (entry != null) key += $"--entry={entry}";
        if (scan) key += "--cross-bank";
        return key;
    }

    internal const string StructValues = "UE property value objects in original axes and units. vector [x,y], [x,y,z] or [x,y,z,w], rotator [pitch,yaw,roll] degrees, quat [x,y,z,w], Transform {translation: xyz, rotation: xyzw, scale3D: xyz}, Box {min: xy or xyz, max: same, isValid: boolean}, guid (32 hex digits). Non-finite components use strings NaN, Infinity or -Infinity. Tagged fallback fields keep child ordinals. Unknown values retain reason=unsupported with structType when available.";

    public static Command Create()
    {
        var target = new Argument<string>("id") { Arity = ArgumentArity.ZeroOrOne, Description = "Standalone file ID or package ID from search or object ID from a package page." };
        var manifest = new Option<string>("--ids-file") { Description = "Read 1–10000 UTF-8 IDs in order. Add --find for SQLite. --limit and --cursor page inputs. Mixed failures or incomplete coverage exit 6. For root pages all failed use the first error exit. Read stdout even on failure. Excludes ID, --entry, --at, --fields, --offset and --length." };
        var profile = new Option<string>("--profile") { Description = "Profile name or JSON file. Defaults to CUE4X_PROFILE." };
        var entry = new Option<int?>("--entry") { Description = "Copy index from a text hit on a table object. StringTable /0 key, /1 value. DataTable returns rowName and accepts row-relative --at." };
        var at = new Option<string>("--at") { Description = "Object or file child ordinals, e.g. /1/0. Copy at from a row." };
        var fields = new Option<string>("--fields") { Description = $"Comma-separated {string.Join(',', PackageFields)} for package rows or {string.Join(',', ItemFields)} for object/file rows. Retains id or at." };
        var offset = new Option<int?>("--offset") { Description = "Selected string start in Unicode scalars (default 0)." };
        var length = new Option<int?>("--length") { Description = "Selected string scalar count, 1 to 4096 (default 256)." };
        var crossBank = new Option<bool>("--cross-bank") { Arity = ArgumentArity.Zero, Description = "BNK/PCK only. Scan mounted banks for v140 and v172 direct Play candidates by nonzero bank ID, Sound and media. Even one candidate cannot prove ownership." };
        var table = new Option<string>("--table") { Description = "SQLite only. Exact case-sensitive name. Omit for schema. A missing table on a partial mount sets cause.field to --table." };
        var columns = new Option<string>("--columns") { Description = "SQLite only. Comma-separated exact column names (1–16) for --table or --find. Preview defaults to the first 16." };
        var where = new Option<string[]>("--where") { Arity = ArgumentArity.OneOrMore, Description = "SQLite --table only. COLUMN=VALUE matches exact text or invariant numeric spelling. Repeat for alternatives on one column. No SQL. Excludes --find." };
        var findBlob = new Option<string>("--find-blob") { Description = "SQLite only. Exact UTF-8 bytes in BLOBs. Narrow with --table and --columns." };
        var find = new Option<string>("--find") { Description = "Case-insensitive SQLite TEXT substring. With --ids-file search listed databases only. With one ID narrow by --table or --columns." };
        var blobStrings = new Option<bool>("--blob-strings") { Arity = ArgumentArity.Zero, Description = "SQLite --table only. Up to 8 heuristic readable UTF-8 runs (4+ bytes, 64 scalars each) with byte offsets in the first 1024 BLOB bytes." };
        var independent = new Option<bool>("--no-daemon") { Arity = ArgumentArity.Zero, Description = "Mount in this process." };
        var (limit, cursor) = Paging.Options();
        var command = new CliCommand("inspect", "Inspect Wwise v140 and v172 event associations or SoundWave audioFormats. Read common UE structs in original coordinates and units. List package exports or inspect one level of an object or standalone file (bnk, pck, bank, fsb, awb, acb, plain text such as txt, ini, csv, tsv, yaml, yml, xml, md, log, cfg, json5, verse, usda, uproject, uplugin, py, js, html, css, cs, sql and other pinned FModel text types, lua, luac (optional Lua 5.3 pseudocode via CUE4X_UNLUAC), json, locres, locmeta, AssetRegistry.bin (UE4.27 v6 or UE5.8/UE6.0 cooked v24), BinaryConfig.ini (ten branches), GlobalShaderCache.bin (header only, declared resource count), stinfo, ushaderbytecode, ushadercode, upipelinecache, GameFeatureVersePaths.bin (Verse path lookup), udic (Oodle dictionary header)).",
            "cue4x inspect 'obj:<version>:Fixture/Content/Shield.uasset#1' --at /1",
            new
            {
                structValues = StructValues,
                constraints = new { batch = "For root pages use --ids-file alone or with --cross-bank. Keep stdout and next on item failures. Mixed results or incomplete coverage exit 6 with partial. All failed on a complete mount use the first code. Each items row has id and result (root items and next or selected and nextOffset) or error.code. Continue inner next with the positional ID. Oversized results return result_too_large.", entry = "Optional zero-based object table index. DataTable children include rowName (256 scalar preview) at the response root. Keep --entry for paging and selection.", package = "Excludes --at, --offset and --length", selector = "--at uses 1-256 slash-prefixed zero-based ordinals", projection = "--fields retains id on package rows or at on other rows. Missing name is omitted. Projected type may be null." },
                required = new[] { "partial", "coverage" },
                modes = new
                {
                    batch = new { required = new[] { "items", "next" }, itemRequired = new[] { "id" },
                        find = "--ids-file FILE --find TEXT: id, status, hits (table, row, matches, snippets) or error. Follow next across rows and files. remaining counts unstarted IDs.",
                        result = "Root items, next and optional audioFormats, or selected with nextOffset for strings. Up to 20 children and 64 KiB of rows.",
                        error = "error.code per ID, including result_too_large. Check partial and coverage on the outer page." },
                    sqlite = new
                    {
                        required = new[] { "items", "database", "next" },
                        schema = "Mounted .db .db3 .sqlite .sqlite3 SQLite 3 files. Rows give table, withoutRowid and columns (name, type, primaryKey ordinal or 0).",
                        preview = "--table NAME [--columns C1,C2] [--where COLUMN=VALUE]... [--blob-strings]. Rows give table, row (zero-based scoped ordinal), values. BLOB bytes, hex, truncated and heuristicStrings (UTF-8, byte offset, text, truncated at 64 scalars or the 1024-byte scan boundary).",
                        size = "database_too_large above 67108864 bytes. Batch error includes actualBytes, maxBytes and hint. Export raw.",
                        findBlob = "--find-blob TEXT returns table, row, blobMatches (column, offset, contextOffset, hex).",
                        find = "--find TEXT [--table NAME] [--columns C1,C2]. Items include matches (TEXT column names). Use next even on empty pages.",
                        database = "tables, scanned, next (internal resume position), stoppedAt, reason (page or budget), truncated. A budget stop gives partial and exit 6."
                    },
                    package = new { required = new[] { "items", "next" }, itemRequired = new[] { "id" }, fields = PackageFields, follow = "Use object id for inspect, preview or export by type. See schema export result.modes.object.formats." },
                    children = new { required = new[] { "items", "next" }, itemRequired = new[] { "at" }, fields = ItemFields,
                        when = "Object or standalone document or bank container, including --at. Copy at with the same ID.",
                        count = "Projected container size", value = "Projected leaf, including null", truncated = "Projected long string only",
                        audioFormats = "string[] on non-streaming SoundWave root with multiple keys. Copy one to preview or export --audio-format." },
                    selected = new { required = new[] { "selected" }, itemRequired = new[] { "at" },
                        when = "Leaf via --at or standalone scalar root. No items or next.",
                        fields = ItemFields,
                        value = "Projected leaf, including null. Name and type follow child projection.",
                        nextOffset = "integer|null on selected strings even without projected value. Null ends the slice.",
                        slice = "--offset or --length requires a selected string and excludes --cursor and explicit --limit" },
                    wwise = new
                    {
                        when = "BNK/PCK event value.association on rows or selected leaves. --cross-bank expands v140 and v172 candidates only.",
                        required = new[] { "version", "bankId", "eventId", "status", "complete", "links" },
                        linkRequired = new[] { "status" },
                        candidate = "A singleEventSingleSound (validated Sound, possibly missingMedia) or singleEventSingleMedia basis marks a heuristic candidate alongside the failed link. Cross-bank targetFileId, bankFolder and bankOffset are evidence only. Check complete before interpreting missing links."
                    }
                },
                failure = "Exit 6 can have only stderr when a missing target coincides with incomplete coverage.",
                items = new[] { new { id = "object ID (package rows)", slot = "integer", at = "selector (object or file rows)",
                    name = "string|null", type = "string|null", count = "integer", value = "scalar|null|reference|struct (see structValues)|bank row (index,offset,bytes,optional folder, Wwise event association or FMOD rate and channels)", truncated = "boolean" } },
                audioFormats = "exact platform keys on multi-format SoundWave objects", next = "string|null", selected = new { at = "selector", value = "scalar|null|reference|struct (see structValues)|bank row (index,offset,bytes,optional folder, Wwise event association or FMOD rate and channels)", nextOffset = "integer|null (strings)" },
                association = "Wwise event value: version, bankId, eventId, status, complete, links (status, actionId, soundId, mediaId, targetBankId, actionOffset, soundOffset, scope, index, fileId or conflict path, targetFileId, bankFolder and bankOffset for cross-bank candidates, folder for package media. candidate indicates evidence only, complete=false indicates incomplete coverage)",
                partial = "boolean", coverage = new { scanned = "integer", skipped = "integer" }
            })
        {
            Cost = "Mount and read export metadata. Object IDs decode the selected export. Wwise, CRI AWB/ACB (plain ADX) and FMOD banks read up to 64 MiB. Standalone documents read up to 8 MiB. SQLite 3 mounted files (.db .db3 .sqlite .sqlite3) use a read-only in-memory image up to 64 MiB. List tables by default. Use --table for rows or --find to search text. No user SQL. Text decoding is strict UTF-8 or BOM-marked UTF-16, rejects NUL bytes and never executes code or resolves links. Plain Lua source is inert text; compiled Lua bytecode (standard Lua 5.3 x64) needs a trusted absolute CUE4X_UNLUAC path to unluac.dll on Windows x64 for a read-only pseudocode preview (30 seconds, 8 MiB output). Shader, pipeline-cache, Verse path lookup and Oodle dictionary header readers expose metadata only; they never decode shader code, decompress dictionaries, execute content or load native libraries.",
            Errors = ["invalid_argument", "invalid_field", "invalid_cursor", "stale_cursor", "stale_id", "not_found",
                "database_too_large", "result_too_large", "ambiguous_source", "profile_required", "mount_failed", "io_error", "decode_failed", "mapping_required", "unsupported", "daemon_unavailable", "partial"],
            Recovery = "Search again after data changes. Check mappings and payloads if decoding fails.",
            Fields = SelectableFields
        };
        command.Add(table);
        command.Add(columns);
        command.Add(where);
        command.Add(findBlob);
        command.Add(find);
        command.Add(blobStrings);
        command.Add(independent);
        command.Add(crossBank);
        command.Add(target);
        command.Add(manifest);
        command.Add(profile);
        command.Add(entry);
        command.Add(at);
        command.Add(fields);
        command.Add(offset);
        command.Add(length);
        command.Add(limit);
        command.Add(cursor);
        command.SetAction((p, cancellation) => Task.FromResult(Profiles.Execute(() =>
        {
            var selection = p.GetValue(profile) ?? Environment.GetEnvironmentVariable("CUE4X_PROFILE");
            var ordinal = p.GetValue(entry);
            var selector = p.GetValue(at);
            var start = p.GetValue(offset);
            var count = p.GetValue(length);
            var token = p.GetValue(cursor);
            var size = p.GetValue(limit);
            try
            {
                var scan = p.GetValue(crossBank);
                var options = new DatabaseOptions(p.GetValue(table), p.GetValue(columns)?.Split(','), p.GetValue(where) is { Length: > 0 } filters ? filters : null,
                    p.GetValue(find), p.GetValue(blobStrings), p.GetValue(findBlob));
                // Arity applies to the combined values across repeated occurrences.
                if (p.Tokens.Count(t => t.Type == TokenType.Option && t.Value == where.Name) != (options.Where?.Length ?? 0))
                    return Output.Invalid("Supply COLUMN=VALUE for each --where.");
                var databaseFlags = options != new DatabaseOptions();
                if (p.GetValue(manifest) is { } file)
                {
                    if (p.GetValue(target) != null || ordinal != null || selector != null || start != null ||
                        count != null || p.GetValue(fields) != null || databaseFlags && (scan || options != new DatabaseOptions(Find: options.Find)))
                        return Output.Invalid("Use --ids-file alone, with --find TEXT or with --cross-bank.");
                    if (options.Find != null)
                        return FindBatch(file, selection, options, size, token, p.GetValue(independent), cancellation);
                    return ReadBatch(file, selection, scan, size, token, p.GetValue(independent), cancellation);
                }
                if (p.GetValue(target) is not { } input)
                    return Output.Invalid("Supply an ID or --ids-file.",
                        "Example: cue4x inspect <id> or cue4x inspect --ids-file <file>.", "id");
                var id = ResourceId.Parse(input);
                if (scan && (id.IsPackage || System.IO.Path.GetExtension(id.Path).ToLowerInvariant() is not (".bnk" or ".pck")))
                    throw new SelectionError("invalid_argument");
                var database = !id.IsPackage && DatabaseInspection.Supports(id.Path);
                if ((databaseFlags && !database) || database && (selector != null || start != null || count != null ||
                    p.GetValue(fields) != null || scan || ordinal != null))
                    return Output.Invalid("Use SQLite options only with one database file ID. Omit --fields, --at, --offset, --length, --entry and --cross-bank.");
                if (database) DatabaseInspection.Validate(options, 0, size);
                var package = id.IsPackage && id.Slot == null;
                var slicing = start.HasValue || count.HasValue;
                if (ordinal < 0 || ordinal != null && id.Slot == null || package && (selector != null || slicing) || start < 0 || count is < 1 or > 4096 ||
                    slicing && (id.IsPackage && selector == null || token != null || p.GetResult(limit) is { Implicit: false }))
                    throw new SelectionError("invalid_argument");

                var path = new List<int>();
                if (selector != null)
                {
                    if (selector.Length > 2816 || !selector.StartsWith('/')) throw new SelectionError("invalid_argument");
                    foreach (var segment in selector[1..].Split('/'))
                    {
                        if (!int.TryParse(segment, out var child) || child < 0 || child.ToString() != segment)
                            throw new SelectionError("invalid_argument");
                        if (path.Count >= 256) throw new SelectionError("invalid_argument");
                        path.Add(child);
                    }
                }
                var allowed = package ? PackageFields : ItemFields;
                var projection = p.GetValue(fields)?.Split(',').Distinct().ToArray() ?? allowed;
                foreach (var field in projection)
                    if (!allowed.Contains(field))
                        return Output.Error(Exit.InvalidRequest, "invalid_field", "Unknown inspect field.", string.Join(",", allowed), field);

                var key = PageKey(id.ToString(), selector, projection, ordinal, scan);
                if (databaseFlags) key += JsonSerializer.Serialize(options);
                if (token != null && !ResourceId.ValidVersion(token.Split('.')[0])) return Paging.InvalidCursor();
                var paging = new Paging("inspect", id.Version, key);
                if (paging.Validate(size, token, out var position) is int failure) return failure;
                if (string.IsNullOrWhiteSpace(selection))
                    return Output.Error(Exit.Unavailable, "profile_required", "A profile is required.", "Pass --profile or set CUE4X_PROFILE.");
                var settings = Profiles.Read(selection);
                var query = new Query(id.ToString(), path.ToArray(), position, size, projection, start, count, CrossBank: scan, Entry: ordinal, Database: databaseFlags ? options : null);
                var (info, _, result, _, _) = Daemon.Query(selection, settings, p.GetValue(independent), null, cancellation, query);
                if (new Paging("inspect", info.Version, key).Validate(size, token, out _, mounted: true) is int invalid) return invalid;
                if (result!.Error == "stale_id")
                    return ConversionError.Describe("stale_id", change: new(id.Version, info.Version)).Write(Exit.Conflict);
                if (result.Error == "invalid_cursor") return Paging.InvalidCursor();
                var coverage = new { scanned = info.Mounted + info.LooseFiles, skipped = info.Unavailable };
                if (result.Error == "table_not_found")
                {
                    const string message = "SQLite table not found.";
                    const string hint = "Run inspect ID without --table and copy the exact table name, including case.";
                    if (!info.Partial) return Output.Error(Exit.NotFound, "not_found", message, hint, "--table");
                    return Output.Diagnostic(Exit.Partial, new
                    {
                        code = "partial", message = "Some sources are unavailable.", hint, coverage,
                        cause = new { code = "not_found", field = "--table", message }
                    });
                }
                if (result.Error == "not_found" && info.Partial) return Partial();
                if (database && result.Error is "invalid_argument" or "invalid_field")
                    return Output.Error(Exit.InvalidRequest, result.Error, "Invalid SQLite selection.",
                        "List tables with inspect ID. Copy exact names. Choose --where COLUMN=VALUE with --table or use --find TEXT.");
                if (result.Error == "database_too_large")
                    return Output.Diagnostic(Exit.Unavailable, new
                    {
                        code = result.Error, message = "SQLite image exceeds the inspection limit.", hint = RawHint,
                        actualBytes = result.ActualBytes, maxBytes = DatabaseInspection.MaxBytes
                    });
                if (database && result.Error is "unsupported" or "decode_failed")
                    return Output.Error(Exit.Unavailable, result.Error, "Cannot inspect this SQLite image.",
                        "Check the SQLite 3 header, rollback journal format. Narrow the scan or export raw bytes.");
                if (!id.IsPackage && result.Error is ("unsupported" or "decode_failed"))
                    return Output.Error(Exit.Unavailable, result.Error, "Cannot read this mounted file.",
                        "Check the file format, encoding and size. Use raw export to preserve original bytes. For standard Lua 5.3 bytecode check CUE4X_UNLUAC and restart the daemon.");
                if (result.Error is "mapping_required" or "decode_failed")
                    return Output.Error(Exit.Unavailable, result.Error, "Cannot decode this selection.",
                        "Verify mappings, parser preset and package payloads.");
                if (result.Error != null) throw new SelectionError(result.Error);
                if (result.Database != null)
                {
                    var databasePage = result.Database;
                    var stopped = databasePage.Reason == "budget";
                    Output.Json(new { items = result.Items, database = databasePage,
                        next = paging.Next(databasePage.Next.HasValue, databasePage.Next ?? 0),
                        partial = info.Partial || stopped, coverage });
                    if (stopped) return Output.Error(Exit.Partial, "partial", "SQLite scan budget reached.",
                        "Continue with next or narrow --table and --columns.");
                }
                else if (result.Selected != null)
                    Output.Json(new { selected = result.Selected, partial = info.Partial, coverage });
                else if (result.RowName != null)
                    Output.Json(new { items = result.Items, result.RowName, next = paging.Next(result.More, position + size), partial = info.Partial, coverage });
                else if (result.AudioFormats != null)
                    Output.Json(new { items = result.Items, result.AudioFormats, next = paging.Next(result.More, position + size), partial = info.Partial, coverage });
                else
                    Output.Json(new { items = result.Items, next = paging.Next(result.More, position + size), partial = info.Partial, coverage });
                return info.Partial ? Partial() : 0;
            }
            catch (Daemon.Unavailable) { return Daemon.Error(); }
            catch (SelectionError error)
            {
                return SelectionFailure(error.Code);
            }
            catch (Exception)
            {
                return Output.Error(Exit.Unavailable, "mount_failed", "Cannot mount game data.", "Run profile check.");
            }
        })));
        return command;
    }

    private const string RawHint = "Use cue4x export ID --format raw --output ./original.";

    private static int SelectionFailure(string code)
    {
        var exit = code switch
        {
            "not_found" => Exit.NotFound,
            "ambiguous_source" => Exit.Conflict,
            "invalid_argument" or "invalid_field" => Exit.InvalidRequest,
            _ => Exit.Unavailable
        };
        return Output.Error(exit, code, "Cannot inspect this selection.",
            "Check the ID and selector, then repeat search for current IDs.");
    }

    internal sealed record Page(Dictionary<string, object?>[]? Items = null, bool More = false,
        Dictionary<string, object?>? Selected = null, string? Error = null, int Scanned = 0, int Skipped = 0, string[]? AudioFormats = null, string? RowName = null, string? Scope = null, int Outside = 0, int Failed = 0, string? Source = null, DatabaseCoverage? Database = null, long? ActualBytes = null, FindProgress? Progress = null, Placements.Page? Scene = null);

    internal sealed record Query(string Target, int[] Path, int Position, int Size, string[] Fields, int? Start, int? Length, bool Incoming = false, bool CrossBank = false, int? Entry = null, string[]? Targets = null, string? CursorVersion = null, DatabaseOptions? Database = null, Placements.Request? Scene = null)
    {
        public Page Read(GameMount mount, Func<ResourceIndex> index, CancellationToken cancellation = default, string? indexFile = null, Inspection.Batch? batch = null)
        {
            try
            {
                if (Position < 0 || Size is < 1 or > 100 || Start < 0 || Length is < 1 or > 4096)
                    return new(Error: "invalid_argument");
                if ((Targets != null || Scene != null) && CursorVersion is { Length: > 0 } && CursorVersion != mount.Info.Version)
                    return new(Error: "stale_cursor");
                if (Scene != null) return new(Scene: Scene.Read(mount, index(), Position, Size, cancellation));
                if (Targets != null) return Database?.Find != null
                    ? FindDatabases(mount, index(), Targets, Database, Position, Size, cancellation)
                    : Roots(mount, index(), Targets, CrossBank, cancellation);
                var id = ResourceId.Parse(Target);
                if (Entry < 0 || Entry != null && (id.Slot == null || Incoming || CrossBank) ||
                    Path.Length > 256 || Fields.Length > 16 || id.IsPackage && id.Slot == null && Path.Length != 0 ||
                    (Start != null || Length != null) && (id.IsPackage && Path.Length == 0 || Position != 0))
                    return new(Error: "invalid_argument");
                if (mount.Info.Version != id.Version) return new(Error: "stale_id");
                if (Incoming)
                {
                    if (!id.IsPackage || id.Slot != null || Path.Length != 0 || Start != null || Length != null ||
                        Fields.Any(field => !Refs.SelectableFields.Contains(field))) return new(Error: "invalid_argument");
                    var imports = PackageImports.Incoming(index(), Target, mount, cancellation, indexFile);
                    if (Position > 0 && Position >= imports.Matches.Count) return new(Error: "invalid_cursor");
                    var rows = imports.Matches.Skip(Position).Take(Size).Select(source =>
                    {
                        var row = new Dictionary<string, object?> { ["id"] = source.ToString() };
                        if (Fields.Contains("path")) row["path"] = source.Path;
                        return row;
                    }).ToArray();
                    return new(rows, Position + rows.Length < imports.Matches.Count,
                        Scanned: imports.Scanned, Skipped: imports.Skipped, Scope: imports.Scope, Outside: imports.Outside, Failed: imports.Failed, Source: imports.Source);
                }
                if (!id.IsPackage && DatabaseInspection.Supports(id.Path))
                {
                    if (Path.Length != 0 || Start != null || Length != null || CrossBank || Entry != null)
                        return new(Error: "invalid_argument");
                    var file = index().Resolve(Target).File;
                    if (file.Size > DatabaseInspection.MaxBytes)
                        return new(Error: "database_too_large", ActualBytes: file.Size);
                    try
                    {
                        var database = DatabaseInspection.Read(file, Database ?? new(), Position, Size, cancellation);
                        return new(database.Items, database.Coverage.Next.HasValue, Database: database.Coverage);
                    }
                    catch (SelectionError error) when (error.Code == "not_found" && Database?.Table != null)
                    {
                        return new(Error: "table_not_found");
                    }
                }
                if (Database != null) return new(Error: "invalid_argument");
                var node = Inspection.Open(mount, index(), id, data => LuaDecoder.Decode(data, cancellation), CrossBank, Entry, batch).Select(Path);
                if ((Start != null || Length != null) && node.Value is not string)
                    return new(Error: "invalid_argument");
                if (node.Children == null)
                {
                    if (Position > 0) return new(Error: "invalid_cursor");
                    return new(Selected: Row(node, Fields, Start ?? 0, Length ?? 256, true));
                }
                if (Position > 0 && Position >= node.Children.Count) return new(Error: "invalid_cursor");
                var end = Position + Math.Min(Size, node.Children.Count - Position);
                var items = Enumerable.Range(Position, end - Position).Select(i => Row(node.Children[i], Fields)).ToArray();
                var rowName = Entry != null && Path.Length == 0 && node.Name != null
                    ? Inspection.Slice(node.Name, 0, 256).Text : null;
                return new(items, end < node.Children.Count, AudioFormats: node.AudioFormats, RowName: rowName);
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { throw; }
            catch (SelectionError error) { return new(Error: error.Code); }
            catch (CUE4Parse.UE4.Exceptions.MappingException) { return new(Error: "mapping_required"); }
            catch (Exception) { return new(Error: "decode_failed"); }
        }
    }

    private static int Partial() => Output.Error(Exit.Partial, "partial", "Some sources are unavailable.", "Check archive access and keys.");

    private static Dictionary<string, object?> Row(Inspection node, string[] fields, int offset = 0, int length = 256, bool selected = false)
    {
        var row = new Dictionary<string, object?>();
        if (node.Value is ExportSlot export)
        {
            row["id"] = export.Id.ToString();
            if (fields.Contains("slot")) row["slot"] = export.Id.Slot;
        }
        else
        {
            row["at"] = node.At;
            if (node.Children != null)
            {
                if (fields.Contains("count")) row["count"] = node.Children.Count;
            }
            else if (node.Value is string text)
            {
                var slice = Inspection.Slice(text, offset, length);
                if (fields.Contains("value")) row["value"] = slice.Text;
                if (selected) row["nextOffset"] = slice.Next;
                else if (slice.Next != null && fields.Contains("truncated")) row["truncated"] = true;
            }
            else if (fields.Contains("value")) row["value"] = node.Value;
        }
        if (fields.Contains("name") && node.Name != null) row["name"] = node.Name;
        if (fields.Contains("type")) row["type"] = node.Type;
        return row;
    }
}
