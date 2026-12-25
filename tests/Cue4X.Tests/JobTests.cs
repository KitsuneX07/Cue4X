using Cue4X.Cli;
using Xunit;

namespace Cue4X.Tests;

public sealed class JobTests(CliHost host) : CliTestBase(host)
{
    [Fact]
    public async Task CanceledExportRetainsPublishedReceipts()
    {
        using var queue = new JobQueue();
        var published = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var job = queue.Submit(token =>
        {
            published.SetResult();
            token.WaitHandle.WaitOne(TimeSpan.FromSeconds(10));
            return new JobQueue.Result(Receipts: [new("first", true, "published", 42), new("second", false, Code: "canceled")]);
        }).Job!;
        await published.Task.WaitAsync(TimeSpan.FromSeconds(5));
        queue.Read("cancel", job.Id);
        queue.Dispose();
        var status = queue.Read("status", job.Id).Job!;
        Assert.Equal("canceled", status.State);
        Assert.Equal(1, status.Succeeded);
        Assert.Equal(1, status.Failed);
        var result = queue.Read("result", job.Id);
        Assert.Equal("job_canceled", result.Error);
        Assert.Equal("published", result.Data!.Receipts![0].Path);
    }

    [Fact]
    public async Task CancellationWinsBeforePublicationAndFreesWaitingSlots()
    {
        using var queue = new JobQueue();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        var active = queue.Submit((token, report) =>
        {
            report(7);
            entered.SetResult();
            release.Wait(TimeSpan.FromSeconds(10));
            token.ThrowIfCancellationRequested();
            throw new InvalidDataException();
        }).Job!;
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(7, queue.Read("status", active.Id).Job!.PackagesRead);
            Assert.Equal(TimeSpan.Zero, queue.Idle(TimeSpan.FromMinutes(1)));
            var waiting = Enumerable.Range(0, 8).Select(_ => queue.Submit(_ => throw new IOException()).Job!).ToArray();
            Assert.All(waiting, job => Assert.Equal("queued", job.State));
            Assert.Equal("queue_full", queue.Submit(_ => throw new IOException()).Error);
            Assert.Equal("job_pending", queue.Read("result", active.Id).Error);
            Assert.Equal("canceled", queue.Read("cancel", waiting[0].Id).Job!.State);
            Assert.Equal("job_canceled", queue.Read("result", waiting[0].Id).Error);
            Assert.Equal("queued", queue.Submit(_ => throw new IOException()).Job!.State);
            queue.Read("cancel", active.Id);
        }
        finally { release.Set(); }
        queue.Dispose();
        Assert.Equal("canceled", queue.Read("status", active.Id).Job!.State);
    }

    [Fact]
    public void ExpiryAndCapacityEvictOnlyTerminalJobs()
    {
        long now = 0;
        using var queue = new JobQueue(() => now);
        var active = queue.Submit(token =>
        {
            token.WaitHandle.WaitOne(TimeSpan.FromSeconds(10));
            throw new IOException();
        }).Job!;
        var ids = new List<string>();
        for (var i = 0; i < 17; i++)
        {
            var waiting = queue.Submit(_ => throw new IOException()).Job!;
            ids.Add(waiting.Id);
            queue.Read("cancel", waiting.Id);
            now++;
        }
        Assert.Equal("not_found", queue.Read("status", ids[0]).Error);
        Assert.Equal(17, queue.Read("list", null).Items!.Length);
        now += 300000;
        Assert.Equal("not_found", queue.Read("result", ids[^1]).Error);
        Assert.Equal(active.Id, Assert.Single(queue.Read("list", null).Items!).Id);
    }

    [Fact]
    public async Task BackgroundPageSurvivesClientExit()
    {
        await Failure(2, "invalid_argument", "search", "--async", "--no-daemon");
        await Failure(2, "invalid_argument", "jobs", "list", "extra");
        await Failure(2, "invalid_argument", "jobs", "result", "unknown", "--limit", "0");
        if (!Daemon.Supported) return;
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            await Success("daemon", "stop");
            Assert.Empty(JsonLine(await Success("jobs", "list")).GetProperty("items").EnumerateArray());
            foreach (var action in new[] { "status", "cancel", "result" })
                await Failure(3, "not_found", "jobs", action, "unknown");
            var profile = Path.Combine(folder.FullName, "demo.json");
            File.WriteAllText(profile, """{"game":"GAME_UE4_27","root":"data"}""");
            var data = folder.CreateSubdirectory("data");
            foreach (var file in Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "Fixtures"), "*.pak"))
                File.Copy(file, Path.Combine(data.FullName, Path.GetFileName(file)));

            async Task<string> Submit(string path, string expected)
            {
                var job = JsonLine(await Success("search", "--profile", path, "--limit", "2", "--async"));
                var id = job.GetProperty("id").GetString()!;
                for (var attempt = 0; attempt < 30; attempt++)
                {
                    var status = JsonLine(await Success("jobs", "status", id));
                    if (status.GetProperty("state").GetString() == expected)
                    {
                        Assert.Equal(1, status.GetProperty(expected == "completed" ? "succeeded" : "failed").GetInt32());
                        return id;
                    }
                    await Task.Delay(50);
                }
                throw new TimeoutException();
            }

            var id = await Submit(profile, "completed");
            var sync = JsonLine(await Success("search", "--profile", profile, "--limit", "2", "--no-daemon"));
            Assert.Contains(JsonLine(await Success("jobs", "list")).GetProperty("items").EnumerateArray(),
                item => item.GetProperty("id").GetString() == id);
            await Failure(2, "invalid_cursor", "jobs", "result", id, "--cursor", "bad");
            var first = JsonLine(await Success("jobs", "result", id, "--limit", "1"));
            var second = JsonLine(await Success("jobs", "result", id, "--cursor", first.GetProperty("resultNext").GetString()!));
            Assert.Equal(sync.GetProperty("items")[0].GetRawText(), first.GetProperty("items")[0].GetRawText());
            Assert.Equal(sync.GetProperty("items")[1].GetRawText(), second.GetProperty("items")[0].GetRawText());
            Assert.Equal(sync.GetProperty("next").GetRawText(), second.GetProperty("next").GetRawText());
            Assert.Equal("completed", JsonLine(await Success("jobs", "cancel", id)).GetProperty("state").GetString());
            var failed = await Submit(Path.Combine(folder.FullName, "missing.json"), "failed");
            await Failure(5, "mount_failed", "jobs", "result", failed);
            await Success("daemon", "restart");
            await Failure(3, "not_found", "jobs", "status", id);
        }
        finally
        {
            await Success("daemon", "stop");
            folder.Delete(true);
        }
    }
}
