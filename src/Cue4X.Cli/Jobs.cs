using System.CommandLine;

namespace Cue4X.Cli;

internal static class Jobs
{
    internal static readonly object Shape = new
    {
        id = "string", state = "queued|running|completed|failed|canceled",
        packagesRead = "integer (packages, inventory resources or export attempts)", succeeded = "integer (pages or written items)", failed = "integer (attempts)", error = "string|null"
    };

    public static Command Create()
    {
        var group = new Command("jobs", "Manage daemon jobs.");
        foreach (var action in new[] { "list", "status", "cancel", "result" })
        {
            var id = new Argument<string>("id") { Description = "Job ID from --async." };
            var (limit, cursor) = Paging.Options();
            var command = new CliCommand(action, action switch
            {
                "list" => "List retained jobs newest first.",
                "status" => "Read state and page counts.",
                "cancel" => "Request cancellation and check status until terminal.",
                _ => "Read the submitted result. Use next on the original command."
            }, $"cue4x jobs {action}" + (action == "list" ? "" : " <id>"), action switch
            {
                "list" => new { items = new[] { Shape } },
                "result" => new
                {
                    items = new[] { new { id = "string (resources only)", path = "string", kind = "package|file|directory|object", type = "export class", at = "property selector", source = "text origin", index = "zero-based entry or row", context = "text excerpt", group = "bucket key", count = "integer", bytes = "indexed bytes" } },
                    exportFields = new { written = "boolean", streamingLevel = "selected direct streaming object ID only on successful sublevel export", path = "absolute output", bytes = "integer", artifacts = "member receipts", code = "failure only", message = "failure summary", hint = "recovery for this code", stage = "known failure stage only" },
                    snapshotFields = Versions.SnapshotShape, diffFields = Versions.DiffShape,
                    next = "string|null", resultNext = "string|null",
                    scan = ScanCoverage.Shape, partial = "boolean", coverage = new { scanned = "integer", skipped = "integer", conflicts = "integer" }
                },
                _ => Shape
            })
            {
                Cost = "Reads daemon memory. Jobs expire after five minutes or daemon exit.",
                Recovery = "Poll pending work. Resubmit missing jobs. Check profile settings for mount failures.",
                Errors = ["invalid_argument", "daemon_unavailable", "not_found", "job_pending", "job_canceled",
                    "stale_id", "mapping_required", "missing_skeleton", "codec_unavailable", "vgmstream_missing",
                    "radadec_missing", "decoder_timeout", "unsupported", "decode_failed", "invalid_cursor", "stale_cursor", "mount_failed", "result_too_large", "partial", "ambiguous_source", "invalid_snapshot", "incompatible_snapshot", "missing_source", "output_exists", "io_error", "internal"]
            };
            if (action != "list") command.Add(id);
            if (action == "result")
            {
                cursor.Description = "Continue within this job using resultNext.";
                command.Add(limit);
                command.Add(cursor);
            }
            command.SetAction((p, token) =>
            {
                var key = action == "list" ? null : p.GetValue(id);
                var snapshot = new Paging("jobs result", key ?? "", "");
                var size = action == "result" ? p.GetValue(limit) : 20;
                var offset = 0;
                if (action == "result" && snapshot.Validate(size, p.GetValue(cursor), out offset) is int error)
                    return Task.FromResult(error);
                return Task.FromResult(Call(() => Daemon.Jobs(action == "status" ? "job-status" : action, token, key),
                    snapshot, offset, size));
            });
            group.Add(command);
        }
        return group;
    }

    internal static int Call(Func<JobQueue.Response> invoke, Paging? snapshot = null, int start = 0, int count = 100)
    {
        JobQueue.Response response;
        try { response = invoke(); }
        catch (Daemon.Unavailable) { return Daemon.Error(); }
        if (response.Items != null) return Output.Json(new { response.Items });
        if (response.Job != null) return Output.Json(response.Job);
        if (response.Data?.Receipts is { } items)
        {
            if (start > 0 && start >= items.Length) return Paging.InvalidCursor();
            var format = response.ExportFormat ?? "unknown";
            var page = items.Skip(start).Take(count).Select(item => ConversionError.Receipt(item, format)).ToArray();
            var partial = response.Error == "job_canceled" || items.Any(i => !i.Written);
            Output.Json(new { partial, items = page, resultNext = snapshot?.Next(start + count < items.Length, start + count) });
            if (!partial) return 0;
            var failure = response.Error ?? (items.All(i => !i.Written) ? items[0].Code! : "partial");
            return ConversionError.Describe(failure, format).Write(failure == "job_canceled" ? Exit.Conflict : Export.Class(failure));
        }
        if (response.Data is { Snapshot: not null } or { Diff: not null })
        {
            if (start != 0) return Paging.InvalidCursor();
            return Output.Json((object?)response.Data.Snapshot ?? response.Data.Diff!);
        }
        if (response.Data is { Page: not null, Info: not null, Fields: not null, Key: not null } data)
        {
            if (start > 0 && start >= Math.Min(data.Size, data.Page.Rows.Length)) return Paging.InvalidCursor();
            return Search.Write(data.Info, data.Page, data.Fields, new Paging("search", data.Info.Version, data.Key),
                data.Offset, data.Size, snapshot, start, count);
        }
        var code = response.Error!;
        if (response.ExportFormat != null && code is not ("job_pending" or "job_canceled" or "result_too_large"))
            return ConversionError.Describe(code, response.ExportFormat, response.Unavailable).Write(Export.Class(code));
        if (code is "invalid_snapshot" or "incompatible_snapshot" or "partial" or "ambiguous_source" or "output_exists" or "io_error" or "missing_source")
            return Versions.Error(code);
        var exit = code switch
        {
            "not_found" => Exit.NotFound,
            "job_pending" or "job_canceled" or "stale_cursor" => Exit.Conflict,
            "invalid_cursor" or "invalid_argument" => Exit.InvalidRequest,
            _ => Exit.Unavailable
        };
        return Output.Error(exit, code, "Job unavailable.", code switch
        {
            "job_pending" => "Poll jobs status and retry after completion.",
            "queue_full" => "Wait for a free slot and retry.",
            "result_too_large" => "Reduce --limit and resubmit.",
            "mount_failed" => "Run profile check and resubmit.",
            "invalid_cursor" or "stale_cursor" => "Restart the query without --cursor.",
            "invalid_argument" => "Simplify the expression and resubmit.",
            _ => "Resubmit the original command with --async."
        });
    }
}
