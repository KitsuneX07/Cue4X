using System.Security.Cryptography;
using System.Text.Json;
using Cue4X.Core;

namespace Cue4X.Cli;

internal static partial class Inspect
{
    internal sealed record FindProgress(int Row, long Bytes, bool Budget);

    private static int FindBatch(string file, string? selection, DatabaseOptions options, int size,
        string? token, bool independent, CancellationToken cancellation)
    {
        DatabaseInspection.Validate(options, 0, size);
        var ids = BatchInput.Read(file);
        if (ids == null) return Output.Invalid("Supply 1–10000 UTF-8 IDs, one per line, up to 4 MiB.");
        var key = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { ids, options.Find })));
        Paging Pages(string version, int row) => new("inspect-find", version, $"{key}:{row}");
        var position = 0;
        var row = 0;
        var version = "";
        if (token != null)
        {
            var parts = token.Split('/', 2);
            if (parts.Length != 2 || !int.TryParse(parts[0], out row) || row < 0) return Paging.InvalidCursor();
            version = parts[1].Split('.')[0];
            if (!ResourceId.ValidVersion(version) || Pages(version, row).Parse(size, parts[1], out position) != null ||
                position > ids.Length) return Paging.InvalidCursor();
            position--; // The outer cursor stores a one-based input number.
        }
        if (string.IsNullOrWhiteSpace(selection))
            return Output.Error(Exit.Unavailable, "profile_required", "A profile is required.", "Pass --profile or set CUE4X_PROFILE.");
        var targets = ids[position..Math.Min(ids.Length, position + size)];
        var query = new Query("", [], row, size, [], null, null, Targets: targets, CursorVersion: version, Database: options);
        var (info, _, page, _, _) = Daemon.Query(selection, Profiles.Read(selection), independent, null, cancellation, query);
        if (token != null && info.Version != version) return Paging.StaleCursor(new(version, info.Version));
        if (page?.Progress is not { } progress) return SelectionFailure(page?.Error ?? "decode_failed");
        var remaining = ids.Length - position - page.Items!.Length;
        var index = ids.Length - remaining - (progress.Row > 0 ? 1 : 0);
        var next = index < ids.Length ? $"{progress.Row}/{Pages(info.Version, progress.Row).Next(true, index + 1)}" : null;
        var partial = info.Partial || page.Failed > 0 || progress.Budget;
        var coverage = new { scanned = info.Mounted + info.LooseFiles, skipped = info.Unavailable };
        Output.Json(new { items = page.Items, remaining, progress.Bytes, progress.Budget, next, partial, coverage });
        return partial ? Output.Error(Exit.Partial, "partial", "Incomplete SQLite search.",
            "Check coverage and item errors. Follow next with the same ID list and --find text.") : 0;
    }

    private static Page FindDatabases(GameMount mount, ResourceIndex index, string[] targets,
        DatabaseOptions options, int row, int limit, CancellationToken cancellation)
    {
        var items = new List<Dictionary<string, object?>>();
        var failed = 0;
        var budget = false;
        long bytes = 0;
        foreach (var id in targets)
        {
            cancellation.ThrowIfCancellationRequested();
            if (limit == 0) break;
            var item = new Dictionary<string, object?> { ["id"] = id };
            string error;
            try
            {
                var file = index.Resolve(id).File;
                if (file.IsUePackage || !DatabaseInspection.Supports(file.Path)) throw new SelectionError("unsupported");
                if (file.Size <= DatabaseInspection.MaxBytes && bytes + file.Size > DatabaseInspection.MaxBytes)
                {
                    budget = true;
                    break;
                }
                if (file.Size <= DatabaseInspection.MaxBytes) bytes += file.Size;
                else item["error"] = new { code = "database_too_large", actualBytes = file.Size, maxBytes = DatabaseInspection.MaxBytes, hint = RawHint };
                var page = DatabaseInspection.Read(file, options, row, limit, cancellation, snippets: true);
                items.Add(item);
                item["hits"] = page.Items;
                item["scanned"] = page.Coverage.Scanned;
                item["status"] = page.Items.Length > 0 ? "matched" : page.Coverage.Next.HasValue ? "incomplete" : "no_match";
                limit -= Math.Max(1, page.Items.Length);
                row = page.Coverage.Next ?? 0;
                if (row == 0) continue;
                budget = page.Coverage.Reason == "budget";
                break;
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { throw; }
            catch (SelectionError failure) { error = failure.Code == "not_found" && mount.Info.Partial ? "partial" : failure.Code; }
            catch (Exception) { error = "decode_failed"; }
            item["status"] = "failed";
            item.TryAdd("error", new { code = error });
            items.Add(item);
            failed++;
            limit--;
            row = 0;
        }
        return new(items.ToArray(), Failed: failed, Progress: new(row, bytes, budget));
    }
}
