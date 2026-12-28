using System.Security.Cryptography;
using System.Text.Json;
using Cue4X.Core;

namespace Cue4X.Cli;

internal static partial class Inspect
{
    private static int ReadBatch(string file, string? selection, bool scan, int size, string? token,
        bool independent, CancellationToken cancellation)
    {
        var ids = BatchInput.Read(file);
        if (ids == null)
            return Output.Invalid("Invalid --ids-file: supply 1–10000 UTF-8 IDs, one per line, up to 4 MiB.",
                "Write 1–10000 UTF-8 IDs to a file, then run cue4x inspect --ids-file <file>.", "--ids-file");
        var key = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { ids, scan })));
        var version = token?.Split('.')[0] ?? "";
        if (token != null && !ResourceId.ValidVersion(version)) return Paging.InvalidCursor();
        if (new Paging("inspect-batch", version, key).Validate(size, token, out var position) is int failure) return failure;
        if (position >= ids.Length) return Paging.InvalidCursor();
        if (string.IsNullOrWhiteSpace(selection))
            return Output.Error(Exit.Unavailable, "profile_required", "A profile is required.", "Pass --profile or set CUE4X_PROFILE.");

        var targets = ids[position..Math.Min(position + size, ids.Length)];
        var query = new Query("", [], 0, size, [], null, null, CrossBank: scan, Targets: targets, CursorVersion: version);
        var (info, _, page, _, _) = Daemon.Query(selection, Profiles.Read(selection), independent, null, cancellation, query);
        var paging = new Paging("inspect-batch", info.Version, key);
        if (paging.Validate(size, token, out _, mounted: true) is int invalid) return invalid;
        var coverage = new { scanned = info.Mounted + info.LooseFiles, skipped = info.Unavailable };
        var next = paging.Next(position + targets.Length < ids.Length, position + targets.Length);
        var result = page!;
        Output.Json(new { items = result.Items, next, partial = info.Partial || result.Failed > 0, coverage });
        if (info.Partial) return Partial();
        if (result.Failed == 0) return 0;
        if (result.Failed < targets.Length)
            return Output.Error(Exit.Partial, "partial", "Some IDs could not be inspected.",
                "Check each error.code in stdout and continue with next.");
        var code = result.Error!;
        if (code == "stale_id")
        {
            var previous = ResourceId.Parse(targets[0]).Version;
            return ConversionError.Describe(code, change: new(previous, info.Version)).Write(Exit.Conflict);
        }
        return SelectionFailure(code);
    }

    private static Page Roots(GameMount mount, ResourceIndex index, string[] targets, bool scan, CancellationToken cancellation)
    {
        if (targets.Length is < 1 or > 100) return new(Error: "invalid_argument");
        var batch = new Inspection.Batch();
        var items = new List<Dictionary<string, object?>>();
        var cache = new Dictionary<string, Dictionary<string, object?>>();
        var failed = 0;
        string? firstError = null;
        foreach (var target in targets)
        {
            cancellation.ThrowIfCancellationRequested();
            if (!cache.TryGetValue(target, out var row))
            {
                row = new() { ["id"] = target };
                long? actualBytes = null;
                string? code = null;
                try
                {
                    var id = ResourceId.Parse(target);
                    var fields = id.IsPackage && id.Slot == null ? PackageFields : ItemFields;
                    var cross = scan && !id.IsPackage && Path.GetExtension(id.Path).ToLowerInvariant() is ".bnk" or ".pck";
                    var query = new Query(id.ToString(), [], 0, 20, fields, null, null, CrossBank: cross);
                    var page = query.Read(mount, () => index, cancellation, batch: batch);
                    actualBytes = page.ActualBytes;
                    if (page.Error != null)
                        code = page.Error == "not_found" && mount.Info.Partial ? "partial" : page.Error;
                    else
                        row["result"] = RootResult(query, page, id.Version);
                }
                catch (SelectionError error) { code = error.Code; }
                catch (JsonException) { code = "decode_failed"; }
                if (code != null)
                {
                    firstError ??= code;
                    row["error"] = actualBytes.HasValue
                        ? new { code, actualBytes, maxBytes = DatabaseInspection.MaxBytes, hint = RawHint }
                        : new { code };
                }
                cache.Add(target, row);
            }
            if (row.ContainsKey("error")) failed++;
            items.Add(row);
        }
        return new(items.ToArray(), Failed: failed, Error: firstError);
    }

    private static JsonElement RootResult(Query query, Page page, string version)
    {
        var result = new Dictionary<string, object?>();
        if (page.Selected != null) result["selected"] = page.Selected;
        else
        {
            var key = PageKey(query.Target, null, query.Fields, null, query.CrossBank);
            var paging = new Paging("inspect", version, key);
            var rows = new List<JsonElement>();
            var remaining = 64 * 1024;
            var children = page.Items!;
            foreach (var item in children)
            {
                var bytes = JsonSerializer.SerializeToUtf8Bytes(item);
                if (bytes.Length > remaining) break;
                remaining -= bytes.Length;
                rows.Add(JsonSerializer.Deserialize<JsonElement>(bytes));
            }
            if (rows.Count == 0 && children.Length > 0) throw new SelectionError("result_too_large");
            result["items"] = rows;
            if (page.Database != null)
                result["database"] = JsonSerializer.SerializeToElement(page.Database with { Scanned = rows.Count,
                    Next = rows.Count < children.Length ? rows.Count : page.Database.Next }, JsonSerializerOptions.Web);
            if (page.AudioFormats != null) result["audioFormats"] = page.AudioFormats;
            result["next"] = paging.Next(page.More || rows.Count < children.Length, rows.Count);
        }
        var payload = JsonSerializer.SerializeToUtf8Bytes(result);
        // The 32 MiB reply also echoes up to 4 MiB of IDs (up to 6x escaped) and 100 envelopes.
        if (payload.Length > 72 * 1024) throw new SelectionError("result_too_large");
        return JsonSerializer.Deserialize<JsonElement>(payload);
    }
}
