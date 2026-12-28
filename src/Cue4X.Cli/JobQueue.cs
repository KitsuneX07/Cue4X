using System.Text.Json;
using Cue4X.Core;

namespace Cue4X.Cli;

internal sealed class JobQueue : IDisposable
{
    internal sealed class SearchFailure(string code, int? unavailable = null, MountChange? change = null, string? hint = null) : Exception
    {
        public string? Hint => hint;
        public string Code => code;
        public int? Unavailable => unavailable;
        public MountChange? MountChange => change;
    }
    internal sealed record Status(string Id, string State, int Succeeded, int Failed, string? Error, int PackagesRead = 0);
    internal sealed record Result(MountInfo? Info = null, Search.Page? Page = null, string[]? Fields = null,
        string? Key = null, int Offset = 0, int Size = 0, Versions.Receipt? Snapshot = null, Versions.Page? Diff = null, Cue4X.Core.Artifact[]? Receipts = null, int? Skipped = null, string? ReceiptError = null, string? ReceiptHint = null);
    internal sealed record Response(Status? Job = null, Status[]? Items = null, Result? Data = null, string? Error = null, int? Unavailable = null, string? ExportFormat = null, MountChange? MountChange = null, string? Hint = null, int Total = 0, int Succeeded = 0, string? FirstError = null);

    private sealed class Job
    {
        public Status Status = new(Guid.NewGuid().ToString("N"), "queued", 0, 0, null);
        public readonly CancellationTokenSource Stop = new();
        public string? Hint;
        public string? ExportFormat;
        public int? Unavailable;
        public MountChange? MountChange;
        public Result? Data;
        public long Finished;
    }

    private readonly Queue<(Job Job, Func<CancellationToken, Action<int>, Result> Run)> pending = new();
    private readonly List<Job> history = [];
    private Job? running;
    private Task worker = Task.CompletedTask;
    private readonly Func<long> milliseconds;
    private long lastFinish;

    public JobQueue(Func<long>? clock = null)
    {
        milliseconds = clock ?? (() => Environment.TickCount64);
        lastFinish = milliseconds();
    }

    // CUE4Parse serializes with a process-wide fatal-error switch.
    internal object SerializationGate { get; } = new();

    public TimeSpan Idle(TimeSpan elapsed)
    {
        lock (pending)
            return running != null ? TimeSpan.Zero :
                TimeSpan.FromMilliseconds(Math.Min(elapsed.TotalMilliseconds, milliseconds() - lastFinish));
    }

    public Response Submit(Func<CancellationToken, Result> run) => Submit((token, _) => run(token));

    public Response Submit(Func<CancellationToken, Action<int>, Result> run, string? exportFormat = null)
    {
        lock (pending)
        {
            Trim();
            if (pending.Count >= 8)
                return new(Error: "queue_full");
            var job = new Job { ExportFormat = exportFormat };
            history.Insert(0, job);
            pending.Enqueue((job, run));
            StartNext();
            return new(job.Status);
        }
    }

    private void StartNext()
    {
        if (running != null || !pending.TryDequeue(out var work)) return;
        running = work.Job;
        running.Status = running.Status with { State = "running" };
        worker = Task.Run(() =>
        {
            Result? data = null;
            string? error = null;
            int? unavailable = null;
            MountChange? change = null;
            try
            {
                lock (SerializationGate)
                    data = work.Run(work.Job.Stop.Token, count =>
                    {
                        lock (pending)
                            work.Job.Status = work.Job.Status with { PackagesRead = count };
                    });
                if (data.Receipts == null && JsonSerializer.SerializeToUtf8Bytes(data).Length > 8 * 1024 * 1024)
                    error = "result_too_large";
            }
            catch (SearchFailure failure)
            {
                error = failure.Code;
                unavailable = failure.Unavailable;
                change = failure.MountChange;
                work.Job.Hint = failure.Hint;
            }
            catch (System.Text.RegularExpressions.RegexMatchTimeoutException) { error = "invalid_argument"; }
            catch (Exception) { error = "mount_failed"; }

            lock (pending)
            {
                var job = work.Job;
                if (data?.Receipts != null) job.Data = data;
                if (job.Stop.IsCancellationRequested)
                    Finish(job, "canceled");
                else if (data?.ReceiptError != null)
                    Finish(job, "failed", data.ReceiptError);
                else if (error != null)
                {
                    job.Unavailable = unavailable;
                    job.MountChange = change;
                    Finish(job, "failed", error);
                }
                else
                {
                    job.Data = data;
                    Finish(job, "completed");
                }
                running = null;
                StartNext();
            }
        });
    }

    private void Finish(Job job, string state, string? error = null)
    {
        job.Status = new(job.Status.Id, state, state == "completed" ? 1 : 0, error == null ? 0 : 1, error, job.Status.PackagesRead);
        if (job.Data?.Receipts is { } items)
            job.Status = job.Status with { Succeeded = items.Count(i => i.Written), Failed = items.Count(i => !i.Written) };
        job.Stop.Dispose();
        job.Finished = lastFinish = milliseconds();
        Trim();
    }

    private void Trim()
    {
        var finished = history.Where(j => j.Status.State is "completed" or "failed" or "canceled")
            .OrderByDescending(j => j.Finished).ToArray();
        foreach (var job in finished.Where((j, i) => i >= 16 || milliseconds() - j.Finished >= TimeSpan.FromMinutes(5).TotalMilliseconds))
            history.Remove(job);
    }

    public Response Read(string action, string? id, int start = 0, int count = 100, bool failedOnly = false)
    {
        lock (pending)
        {
            Trim();
            if (action == "list") return new(Items: history.Select(j => j.Status).ToArray());
            var job = history.Find(j => j.Status.Id == id);
            if (job == null) return new(Error: "not_found");
            if (failedOnly && job.ExportFormat == null) return new(Error: "invalid_argument");
            if (action == "cancel")
            {
                if (job == running)
                    job.Stop.Cancel();
                else if (job.Status.State == "queued")
                {
                    foreach (var item in pending.ToArray())
                    {
                        pending.Dequeue();
                        if (item.Job != job) pending.Enqueue(item);
                    }
                    Finish(job, "canceled");
                }
            }
            if (action != "result") return new(job.Status);
            if (job.Data?.Receipts is { } receipts)
            {
                var length = failedOnly ? job.Status.Failed : receipts.Length;
                if (start < 0 || count is < 1 or > 100 || start > 0 && start >= length)
                    return new(Error: "invalid_cursor");
                var page = failedOnly
                    ? receipts.Where(item => !item.Written).Skip(start).Take(count).ToArray()
                    : receipts.AsSpan(start, Math.Min(count, receipts.Length - start)).ToArray();
                return new(Data: job.Data with { Receipts = page }, ExportFormat: job.ExportFormat,
                    Unavailable: job.Data.Skipped, Hint: job.Data.ReceiptHint,
                    Error: job.Status.State == "canceled" ? "job_canceled" : job.Data.ReceiptError,
                    Total: receipts.Length, Succeeded: job.Status.Succeeded, FirstError: receipts.FirstOrDefault()?.Code,
                    MountChange: receipts.FirstOrDefault()?.MountChange);
            }
            if (job.Status.State is "queued" or "running") return new(Job: job.Status, Error: "job_pending");
            return new(Data: job.Data, ExportFormat: job.ExportFormat, Unavailable: job.Unavailable, MountChange: job.MountChange, Hint: job.Hint, Error: job.Status.State switch
            {
                "completed" => null,
                "failed" => job.Status.Error,
                "canceled" => "job_canceled",
                _ => throw new InvalidOperationException()
            });
        }
    }

    public void Dispose()
    {
        lock (pending)
        {
            foreach (var item in pending) item.Job.Stop.Dispose();
            pending.Clear();
            running?.Stop.Cancel();
        }
        worker.GetAwaiter().GetResult();
    }
}
