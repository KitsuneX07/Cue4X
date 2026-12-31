using System.CommandLine;

namespace Cue4X.Cli;

internal static class Jobs
{
    internal static readonly object Shape = new
    {
        id = "string", state = "queued|running|completed|failed|canceled",
        packagesRead = "integer (packages, text file attempts, inventory resources or export attempts)", succeeded = "integer (pages or written items)", failed = "integer (attempts)", error = "string|null (failure code when failed)"
    };

    internal const string Workflow = "With --async read top-level id from stdout. Poll cue4x jobs status <id>, then cue4x jobs result <id>. Jobs take no --profile. Keep the same ID while pending; do not resubmit. Wait and retry queue_full.";
    internal static readonly object Submission = new
    {
        when = "--async accepted",
        required = Shape,
        workflow = Workflow
    };

    public static Command Create()
    {
        var group = new Command("jobs", "Manage daemon jobs.");
        foreach (var action in new[] { "list", "status", "cancel", "result" })
        {
            var id = new Argument<string>("id") { Description = "Pass the top-level id from --async as a positional argument. No --profile." };
            var (limit, cursor) = Paging.Options();
            var failed = new Option<bool>("--failed") { Arity = ArgumentArity.Zero, Description = "Page only failed export receipts in input order. Keep the batch exit code and repeat --failed with --cursor." };
            var wait = new Option<bool>("--wait") { Arity = ArgumentArity.Zero, Description = "Retry job_pending until completion or timeout. Timeout leaves the job running (exit 4)." };
            var timeout = new Option<int?>("--timeout") { HelpName = "seconds", Description = "Seconds with --wait (1-3600, default 30)." };
            var command = new CliCommand(action, action switch
            {
                "list" => "List retained jobs newest first in items. Takes no arguments or options.",
                "status" => "Read state and counts. Lookup succeeds even for failed jobs. Read error for the failure code.",
                "cancel" => "Returns status. Poll until terminal. Completed, failed and canceled states are immutable.",
                _ => "On exit 6 keep stdout, inspect stderr and treat coverage as incomplete. Follow resultNext here with --cursor, then next on the original search or diff."
            }, $"cue4x jobs {action}" + (action == "list" ? "" : " <id>"), action switch
            {
                "list" => new { items = new[] { Shape } },
                "result" => new
                {
                    items = new[] { new { id = "string (resources only)", path = "string", kind = "package|file|directory|object", type = "export class", at = "property or document selector", source = "text origin", offset = "Unicode scalar position in plain text", index = "zero-based entry or row", context = "text excerpt", group = "bucket key", count = "integer", bytes = "indexed bytes" } },
                    failed = "--failed filters export receipts before paging. Overall partial and exit code cover the entire batch.",
                    exportFields = new { written = "boolean", streamingLevel = "selected direct streaming object ID only on successful sublevel export", path = "absolute output", bytes = "integer", artifacts = "member receipts", code = "failure only", message = "failure summary", hint = "recovery for this code", stage = "known failure stage only", mountChange = ConversionError.VersionFields },
                    failure = "Exit 6 can include published files even when all page items succeeded. Check stderr unavailable and stdout receipts on every page. Read stderr code and hint. Failed work can have no stdout. Export receipts can accompany all-failed or canceled results.",
                    modes = new
                    {
                        search = new { required = new[] { "items", "scope", "coverage", "partial", "next", "resultNext" }, scope = "string|null", scan = "scan modes only", items = "See schema search result.modes for submitted rows and inspect selectors" },
                        export = new { required = new[] { "items", "partial", "resultNext" }, item = new
                        {
                            id = "string", written = "boolean", path = "string|null", bytes = "integer|null",
                            artifacts = "array|null", streamingLevel = "string|null", code = "string|null",
                            failureOnly = new { message = "string", hint = "string", stage = "string|null" }
                        }, unavailable = "Optional count of inaccessible sources at execution", partial = "Incomplete mount or failed receipts across all pages. Canceled exports may retain attempted items." },
                        snapshot = Versions.SnapshotShape, diff = Versions.DiffShape
                    },
                    wait = "--wait retries job_pending for --timeout seconds (1-3600, default 30). On timeout stderr includes job.id and last observed job.state. Retry the same ID and cursor (job_pending, exit 4).",
                    paging = "Search and export use --limit and --cursor here. Snapshot and diff require offset zero and ignore page size. Finish resultNext on this ID before using next on the original search or diff. Null ends each sequence.",
                    snapshotFields = Versions.SnapshotShape, diffFields = Versions.DiffShape,
                    next = "string|null", resultNext = "string|null",
                    scan = ScanCoverage.Shape, partial = "boolean", coverage = new { scanned = "integer", skipped = "integer", conflicts = "integer" }
                },
                _ => Shape
            })
            {
                Cost = "Reads daemon memory without --profile. Terminal jobs expire after five minutes, eviction or daemon exit.",
                Recovery = "Wait on job_pending with the same ID and cursor. For failed jobs correct error before resubmission. Restart invalid_cursor or stale_cursor without --cursor. Reduce the submitted page on result_too_large. For not_found or job_canceled check existing receipts, --manifest and written files, then retry only failed or unexecuted IDs. Check profile settings for mount failures.",
                Errors = ["invalid_argument", "invalid_cursor", "daemon_unavailable", "not_found", "job_pending", "job_canceled",
                    "stale_id", "mapping_required", "missing_skeleton", "codec_unavailable", "vgmstream_missing",
                    "radadec_missing", "decoder_timeout", "unsupported", "decode_failed", "stale_cursor", "mount_failed", "result_too_large", "partial", "ambiguous_source", "invalid_snapshot", "incompatible_snapshot", "missing_source", "output_exists", "io_error", "internal"]
            };
            if (action != "list") command.Add(id);
            if (action == "result")
            {
                cursor.Description = "Continue within this job using resultNext.";
                command.Add(failed);
                command.Add(wait);
                command.Add(timeout);
                command.Add(limit);
                command.Add(cursor);
            }
            command.SetAction((p, token) =>
            {
                var key = action == "list" ? null : p.GetValue(id);
                var failedOnly = action == "result" && p.GetValue(failed);
                var snapshot = new Paging("jobs result", key ?? "", failedOnly ? "failed" : "");
                var size = action == "result" ? p.GetValue(limit) : 20;
                var offset = 0;
                if (action == "result" && snapshot.Validate(size, p.GetValue(cursor), out offset) is int error)
                    return Task.FromResult(error);
                var waiting = action == "result" && p.GetValue(wait);
                var seconds = action == "result" ? p.GetValue(timeout) : null;
                if (seconds is < 1 or > 3600 || !waiting && seconds.HasValue)
                    return Task.FromResult(Output.Error(Exit.InvalidRequest, "invalid_argument", "Invalid job timeout.",
                        "Use --wait with --timeout from 1 to 3600 seconds."));
                return Task.FromResult(Call(() => ReadResult(
                    cancellation => Daemon.Jobs(action == "status" ? "job-status" : action, cancellation, key, start: offset, count: size, failedOnly: failedOnly),
                    waiting ? TimeSpan.FromSeconds(seconds ?? 30) : TimeSpan.Zero, token),
                    snapshot, offset, size, waiting, failedOnly));
            });
            group.Add(command);
        }
        return group;
    }

    internal static JobQueue.Response ReadResult(Func<CancellationToken, JobQueue.Response> read, TimeSpan timeout, CancellationToken token)
    {
        if (timeout == TimeSpan.Zero) return read(token);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(timeout);
        JobQueue.Response? pending = null;
        try
        {
            while (!deadline.IsCancellationRequested)
            {
                var response = read(deadline.Token);
                if (response.Error != "job_pending") return response;
                pending = response;
                deadline.Token.WaitHandle.WaitOne(250);
            }
        }
        catch (Daemon.Unavailable) when (deadline.IsCancellationRequested && pending != null) { }
        if (token.IsCancellationRequested) throw new Daemon.Unavailable();
        return pending ?? throw new Daemon.Unavailable();
    }

    internal static int Call(Func<JobQueue.Response> invoke, Paging? snapshot = null, int start = 0, int count = 100, bool waiting = false, bool failedOnly = false)
    {
        JobQueue.Response response;
        try { response = invoke(); }
        catch (Daemon.Unavailable unavailable) { return Daemon.Error(unavailable); }
        if (response.Error == "invalid_cursor") return Paging.InvalidCursor();
        if (response.Items != null) return Output.Json(new { response.Items });
        if (response.Error == "job_pending" && waiting && response.Job != null)
            return Output.Diagnostic(Exit.Conflict, new
            {
                code = response.Error, message = "Timed out waiting for the job.",
                hint = PendingHint(response), job = response.Job
            });
        if (response.Job != null && response.Error == null) return Output.Json(response.Job);
        if (response.Data?.Receipts is { } items)
        {
            var format = response.ExportFormat ?? "unknown";
            var page = items.Select(item => ConversionError.Receipt(item, format)).ToArray();
            var partial = response.Unavailable != null || response.Error != null || response.Succeeded < response.Total;
            var length = failedOnly ? response.Total - response.Succeeded : response.Total;
            Output.Json(new { partial, response.Unavailable, items = page, resultNext = snapshot?.Next(start + count < length, start + count) });
            if (!partial) return 0;
            var failure = response.Error ?? (response.Succeeded == 0 ? response.FirstError! : "partial");
            var change = failure == "stale_id" ? response.MountChange : null;
            var diagnostic = ConversionError.Describe(failure, format, response.Unavailable, change: change);
            return (diagnostic with { Hint = response.Hint ?? diagnostic.Hint }).Write(failure == "job_canceled" ? Exit.Conflict : Export.Class(failure));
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
        if (code == "stale_cursor") return Paging.StaleCursor(response.MountChange);
        if (response.ExportFormat != null && code is not ("job_pending" or "job_canceled" or "result_too_large"))
        {
            var diagnostic = ConversionError.Describe(code, response.ExportFormat, response.Unavailable, change: response.MountChange);
            return (diagnostic with { Hint = response.Hint ?? diagnostic.Hint }).Write(Export.Class(code));
        }
        if (code is "invalid_snapshot" or "incompatible_snapshot" or "partial" or "ambiguous_source" or "output_exists" or "io_error" or "missing_source")
            return Versions.Error(code);
        var exit = code switch
        {
            "not_found" => Exit.NotFound,
            "job_pending" or "job_canceled" => Exit.Conflict,
            "invalid_cursor" or "invalid_argument" => Exit.InvalidRequest,
            _ => Exit.Unavailable
        };
        var message = code switch
        {
            "job_pending" => "Job is still pending.",
            "job_canceled" => "Job was canceled.",
            "not_found" => "Job not found.",
            _ => "Job unavailable."
        };
        return Output.Error(exit, code, message, code switch
        {
            "job_pending" => PendingHint(response),
            "job_canceled" => ConversionError.ReceiptRecovery,
            "not_found" => "Jobs expire after five minutes, eviction or daemon restart. Check cue4x jobs list, existing receipts, --manifest and written files before retrying only failed or unexecuted IDs.",
            "queue_full" => "Wait for a free slot and retry.",
            "result_too_large" => "Reduce --limit and resubmit.",
            "mount_failed" => "Run profile check and resubmit.",
            "invalid_cursor" => "Restart the query without --cursor.",
            "invalid_argument" when failedOnly => "Use --failed only for export jobs.",
            "invalid_argument" => "Simplify the expression and resubmit.",
            _ => "Resubmit the original command with --async."
        });
    }

    private static string PendingHint(JobQueue.Response response) => response.Job is { } job
        ? $"Poll cue4x jobs status {job.Id} or cue4x jobs result {job.Id} --wait with the same cursor; do not resubmit."
        : "Poll cue4x jobs status <id> or cue4x jobs result <id> --wait with the same cursor; do not resubmit.";
}
