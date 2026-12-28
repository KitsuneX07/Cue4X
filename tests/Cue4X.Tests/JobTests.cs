using System.Text.Json;
using CUE4Parse.Compression;
using CUE4Parse.FileProvider.Objects;
using CUE4Parse.FileProvider.Vfs;
using CUE4Parse.UE4.Assets.Objects;
using CUE4Parse.UE4.Pak.Objects;
using CUE4Parse.UE4.Versions;
using CUE4Parse.UE4.VirtualFileSystem;
using Cue4X.Cli;
using Cue4X.Core;
using Xunit;

namespace Cue4X.Tests;

public sealed class JobTests(CliHost host) : CliTestBase(host)
{
    [Fact]
    public void TimeoutAllowsRetrievalOfTheSameJob()
    {
        using var queue = new JobQueue();
        using var release = new ManualResetEventSlim();
        var data = new JobQueue.Result();
        var job = queue.Submit(token =>
        {
            release.Wait(token);
            return data;
        }).Job!;
        JobQueue.Response Read(CancellationToken token) => queue.Read("result", job.Id);
        Assert.Equal("job_pending", Jobs.ReadResult(Read, TimeSpan.Zero, default).Error);
        var timeout = Jobs.ReadResult(Read, TimeSpan.FromMilliseconds(50), default);
        Assert.Equal("job_pending", timeout.Error);
        Assert.Equal(job.Id, timeout.Job!.Id);
        Assert.Contains(timeout.Job.State, new[] { "queued", "running" });
        Assert.Equal((int)Exit.Conflict, Jobs.Call(() => timeout, waiting: true));
        Assert.Equal((int)Exit.Conflict, Jobs.Call(() => timeout));
        release.Set();
        Assert.Same(data, Jobs.ReadResult(Read, TimeSpan.FromSeconds(5), default).Data);
    }

    [Fact]
    public void DeadlineBeforeFirstReplyPreservesDaemonFailure()
    {
        JobQueue.Response Read(CancellationToken token)
        {
            token.WaitHandle.WaitOne();
            throw new Daemon.Unavailable();
        }
        Assert.Throws<Daemon.Unavailable>(() => Jobs.ReadResult(Read, TimeSpan.FromMilliseconds(50), default));
    }

    [Fact]
    public void JobFailureHintsVerifyReceiptsAndKeepPendingOnSameJob()
    {
        var stdout = Console.Out;
        var stderr = Console.Error;
        using var output = new StringWriter();
        using var errors = new StringWriter();
        try
        {
            Console.SetOut(output);
            Console.SetError(errors);
            JsonElement Capture(int exit, JobQueue.Response response, bool waiting = false)
            {
                output.GetStringBuilder().Clear();
                errors.GetStringBuilder().Clear();
                Assert.Equal(exit, Jobs.Call(() => response, waiting: waiting));
                if (response.Data?.Receipts == null) Assert.Empty(output.ToString());
                var diagnostic = JsonLine(errors.ToString());
                Assert.Equal(response.Error, diagnostic.GetProperty("code").GetString());
                return diagnostic;
            }

            var pending = Capture((int)Exit.Conflict, new JobQueue.Response(
                Error: "job_pending", Job: new JobQueue.Status("job-abc", "running", 0, 0, null)));
            var pendingHint = pending.GetProperty("hint").GetString()!;
            Assert.Contains("job-abc", pendingHint);
            Assert.Contains("jobs status", pendingHint);
            Assert.Contains("--wait", pendingHint);
            Assert.DoesNotContain("Resubmit", pendingHint);

            var timeout = Capture((int)Exit.Conflict, new JobQueue.Response(
                Error: "job_pending", Job: new JobQueue.Status("job-abc", "running", 0, 0, null)), waiting: true);
            Assert.Equal("Timed out waiting for the job.", timeout.GetProperty("message").GetString());
            Assert.Equal("job-abc", timeout.GetProperty("job").GetProperty("id").GetString());
            Assert.Contains("--wait", timeout.GetProperty("hint").GetString());
            Assert.DoesNotContain("Resubmit", timeout.GetProperty("hint").GetString());

            foreach (var canceled in new[]
            {
                new JobQueue.Response(Error: "job_canceled", ExportFormat: "raw",
                    Data: new JobQueue.Result(Receipts: [new("first", true, "published", 42)]), Total: 1, Succeeded: 1),
                new JobQueue.Response(Error: "job_canceled", ExportFormat: "raw")
            })
            {
                var diagnostic = Capture((int)Exit.Conflict, canceled);
                var hint = diagnostic.GetProperty("hint").GetString()!;
                Assert.Contains("existing receipts", hint);
                Assert.Contains("--manifest", hint);
                Assert.Contains("written files", hint);
                Assert.Contains("failed or unexecuted", hint);
                Assert.DoesNotContain("original command", hint);
            }

            var lost = Capture((int)Exit.NotFound, new JobQueue.Response(Error: "not_found"));
            Assert.Equal("Job not found.", lost.GetProperty("message").GetString());
            var lostHint = lost.GetProperty("hint").GetString()!;
            Assert.Contains("expire", lostHint);
            Assert.Contains("jobs list", lostHint);
            Assert.Contains("existing receipts", lostHint);
            Assert.Contains("--manifest", lostHint);
            Assert.Contains("written files", lostHint);
            Assert.Contains("failed or unexecuted", lostHint);
            Assert.DoesNotContain("Resubmit", lostHint);
        }
        finally
        {
            Console.SetOut(stdout);
            Console.SetError(stderr);
        }
    }

    [Fact]
    public async Task MissingJobIdAndLostJobHintsNameRecovery()
    {
        var missing = await Run(["jobs", "result"]);
        Assert.Equal(2, missing.Exit);
        Assert.Empty(missing.Stdout);
        var missingDiagnostic = JsonLine(missing.Stderr);
        Assert.Equal("invalid_argument", missingDiagnostic.GetProperty("code").GetString());
        Assert.Equal("id", missingDiagnostic.GetProperty("field").GetString());
        Assert.Contains("cue4x jobs result <id>", missingDiagnostic.GetProperty("hint").GetString());
        if (!Daemon.Supported) return;
        var lost = await Run(["jobs", "result", "unknown"]);
        Assert.Equal(3, lost.Exit);
        Assert.Empty(lost.Stdout);
        var lostDiagnostic = JsonLine(lost.Stderr);
        Assert.Equal("not_found", lostDiagnostic.GetProperty("code").GetString());
        var hint = lostDiagnostic.GetProperty("hint").GetString()!;
        Assert.Contains("expire", hint);
        Assert.Contains("written files", hint);
        Assert.DoesNotContain("Resubmit", hint);
    }

    [Theory]
    [InlineData("--timeout", "1")]
    [InlineData("--wait", "--timeout", "0")]
    [InlineData("--wait", "--timeout", "3601")]
    public async Task InvalidWaitOptions(params string[] options) =>
        await Failure(2, "invalid_argument", ["jobs", "result", "test", ..options]);

    [Theory]
    [InlineData(null)]
    [InlineData("job_canceled")]
    [InlineData("mount_failed")]
    public void WaitReturnsOriginalTerminalResponse(string? error)
    {
        var terminal = new JobQueue.Response(Error: error);
        var pending = new JobQueue.Response(Error: "job_pending");
        var reads = 0;
        JobQueue.Response Read(CancellationToken token) => ++reads == 1 ? pending : terminal;
        Assert.Same(terminal, Jobs.ReadResult(Read, TimeSpan.FromSeconds(5), default));
        Assert.Equal(2, reads);
        Assert.Same(terminal, Jobs.ReadResult(Read, TimeSpan.FromSeconds(5), default));
        Assert.Equal(3, reads);
    }

    [Fact]
    public void BatchCancellationRetainsDependencyReceiptsAndStopsRemainingItems()
    {
        var directory = Directory.CreateTempSubdirectory();
        var root = directory.CreateSubdirectory("data");
        var output = Path.Combine(directory.FullName, "out");
        try
        {
            var fixtures = Path.Combine(AppContext.BaseDirectory, "Fixtures");
            foreach (var file in new[] { "materials/Instances.pak", "materials/Swatch.pak", "meshes/Bound.pak" })
                File.Copy(Path.Combine(fixtures, file), Path.Combine(root.FullName, Path.GetFileName(file)));
            var settings = new LocalProfile(root.FullName, "GAME_UE4_27", new VersionContainer(EGame.GAME_UE4_27), null, null);
            using var mount = GameMount.Open(settings);
            var initial = new ResourceIndex(mount);
            ResourceId Entry(string name, int slot) => initial.Entries.Single(entry =>
                entry.Id.Path.EndsWith("/" + name + ".uasset", StringComparison.Ordinal)).Id.Object(slot);
            var bound = Entry("Bound", 0).ToString();
            var similar = Entry("Similar", 0);
            var instances = Entry("Instances", 1);

            // Existing files in the in-flight and not-started destinations must survive.
            string Keep(ResourceId id)
            {
                var folder = Path.Combine(output, id.Path.Replace('/', Path.DirectorySeparatorChar), id.Slot!.Value.ToString());
                Directory.CreateDirectory(folder);
                var file = Path.Combine(folder, "keep.txt");
                File.WriteAllText(file, "keep");
                return file;
            }
            var existingInFlight = Keep(similar);
            var existingNotStarted = Keep(instances);

            using var queue = new JobQueue();
            using var gate = new ManualResetEventSlim();
            JobQueue.Status? job = null;
            var original = mount.Provider.Files[similar.Path];
            var hook = new CancelingFile(new HookVfs(mount.Provider.Versions,
                (original as VfsEntry)?.Vfs.Name ?? "hook", 1000), original,
                () => queue.Read("cancel", job!.Id));
            mount.Provider.Files.AddFiles(new Dictionary<string, GameFile> { [similar.Path] = hook }, readOrder: 1000);
            var index = new ResourceIndex(mount);
            var query = new Export.Query([bound, similar.ToString(), instances.ToString()], output, false,
                "usda", null, Batch: true, Lod: "all", Materials: true);
            job = queue.Submit((token, progress) =>
            {
                gate.Wait(TimeSpan.FromSeconds(5));
                var result = query.Run(settings, mount, () => index, token, progress);
                if (result.Error != null) throw new JobQueue.SearchFailure(result.Error);
                return new JobQueue.Result(Receipts: result.Items);
            }).Job!;
            gate.Set();
            Assert.True(SpinWait.SpinUntil(() => queue.Read("status", job.Id).Job!.State is not ("queued" or "running"),
                TimeSpan.FromSeconds(10)));

            var status = queue.Read("status", job.Id).Job!;
            Assert.Equal("canceled", status.State);
            Assert.Equal(1, status.Succeeded);
            Assert.Equal(1, status.Failed);
            var result = queue.Read("result", job.Id);
            Assert.Equal("job_canceled", result.Error);
            var receipts = result.Data!.Receipts!;
            Assert.Equal(2, receipts.Length);
            Assert.Equal(bound, receipts[0].Id);
            Assert.True(receipts[0].Written);
            var members = receipts[0].Artifacts!;
            Assert.Equal(4, members.Length);
            Assert.Equal("primary", members[0].Role);
            Assert.Equal(new[] { "lod", "material", "texture" }, members.Skip(1).Select(item => item.Role).OrderBy(item => item, StringComparer.Ordinal).ToArray());
            foreach (var member in members)
            {
                Assert.StartsWith(output, member.Path);
                var bytes = File.ReadAllBytes(member.Path);
                Assert.Equal(member.Bytes, bytes.LongLength);
                if (member.Role == "texture")
                    Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47 }, bytes[..4]);
                else Assert.StartsWith("#usda 1.0", System.Text.Encoding.UTF8.GetString(bytes));
            }
            var material = members.Single(item => item.Role == "material");
            var texture = members.Single(item => item.Role == "texture");
            Assert.Contains("@" + Path.GetFileName(material.Path) + "@", File.ReadAllText(members[0].Path));
            Assert.Contains("@" + Path.GetFileName(texture.Path) + "@", File.ReadAllText(material.Path));
            Assert.Equal(similar.ToString(), receipts[1].Id);
            Assert.False(receipts[1].Written);
            Assert.Equal("canceled", receipts[1].Code);
            Assert.Null(receipts[1].Artifacts);
            Assert.DoesNotContain(receipts, receipt => receipt.Id == instances.ToString());
            Assert.Equal([existingInFlight], Directory.GetFiles(Path.GetDirectoryName(existingInFlight)!));
            Assert.Equal("keep", File.ReadAllText(existingInFlight));
            Assert.Equal([existingNotStarted], Directory.GetFiles(Path.GetDirectoryName(existingNotStarted)!));
            Assert.Equal("keep", File.ReadAllText(existingNotStarted));
            Assert.Equal(members.Select(item => item.Path).Append(existingInFlight).Append(existingNotStarted)
                .OrderBy(path => path, StringComparer.Ordinal).ToArray(),
                Directory.GetFiles(output, "*", SearchOption.AllDirectories).OrderBy(path => path, StringComparer.Ordinal).ToArray());
        }
        finally { directory.Delete(true); }
    }

    private sealed class HookVfs(VersionContainer versions, string name, long readOrder) : IVfsReader
    {
        public string Path => name;
        public string Name => name;
        public long ReadOrder => readOrder;
        public IReadOnlyDictionary<string, GameFile> Files { get; } = new Dictionary<string, GameFile>();
        public int FileCount => 0;
        public string MountPoint => "/";
        public bool HasDirectoryIndex => true;
        public bool IsConcurrent { get; set; }
        public VersionContainer Versions { get; set; } = versions;
        public EGame Game { get; set; } = versions.Game;
        public FPackageFileVersion Ver { get; set; } = versions.Ver;
        public void Mount(StringComparer pathComparer) { }
        public void MountTo(FileProviderDictionary files, StringComparer pathComparer, EventHandler<int>? vfsMounted = null) { }
        public byte[] Extract(VfsEntry entry, FByteBulkDataHeader? header = null) => throw new NotSupportedException();
        public void Dispose() { }
    }

    [Fact]
    public void ExportReceiptsAbove32MiBAreFramedAndPagedBeforeSerialization()
    {
        using var queue = new JobQueue();
        var path = new string('x', 4096);
        var rows = Enumerable.Range(0, 10000).Select(i => new Artifact(i.ToString(), true, i is >= 1000 and < 9900 ? path : "ok", 1)).ToArray();
        rows[500] = new("500", false, Code: "not_found");
        Daemon.Reply RoundTrip(Daemon.Reply reply, out long size)
        {
            using var frames = Daemon.Frames(reply).GetEnumerator();
            long total = 0;
            var result = Daemon.Receive(() =>
            {
                Assert.True(frames.MoveNext());
                Assert.InRange(frames.Current.Length, 1, 32 * 1024 * 1024);
                total += frames.Current.Length;
                return System.Text.Json.JsonSerializer.Deserialize<Daemon.Reply>(frames.Current)!;
            });
            Assert.False(frames.MoveNext());
            size = total;
            return result;
        }

        var sync = RoundTrip(new(true, Export: new Export.Result(rows)), out var bytes);
        Assert.True(bytes > 32 * 1024 * 1024);
        Assert.Equal(rows, sync.Export!.Items!);
        var job = queue.Submit((_, _) => new JobQueue.Result(Receipts: rows), "raw").Job!;
        Assert.True(SpinWait.SpinUntil(() => queue.Read("status", job.Id).Job!.State is not ("queued" or "running"),
            TimeSpan.FromSeconds(10)));
        Assert.Equal("completed", queue.Read("status", job.Id).Job!.State);
        Assert.Equal(9999, queue.Read("status", job.Id).Job!.Succeeded);
        Assert.Equal(1, queue.Read("status", job.Id).Job!.Failed);
        foreach (var start in new[] { 0, 500, 9900 })
        {
            var response = queue.Read("result", job.Id, start, 100);
            Assert.Equal(100, response.Data!.Receipts!.Length);
            var page = RoundTrip(new(true, Jobs: response), out var length).Jobs!;
            Assert.True(length < 32 * 1024);
            Assert.Equal(10000, page.Total);
            Assert.Equal(9999, page.Succeeded);
            Assert.Equal(rows[start..(start + 100)], page.Data!.Receipts!);
            Assert.Equal((int)Exit.Partial, Jobs.Call(() => page, start: start, count: 100));
        }
        var filtered = queue.Read("result", job.Id, failedOnly: true);
        Assert.Equal(rows[500], Assert.Single(filtered.Data!.Receipts!));
        Assert.Equal(10000, filtered.Total);
        Assert.Equal("invalid_cursor", queue.Read("result", job.Id, 1, failedOnly: true).Error);
        Assert.Equal("invalid_cursor", queue.Read("result", job.Id, 10000).Error);
    }

    private sealed class SyntheticFile(IVfsReader vfs, string path) : FPakEntry(vfs, path)
    {
        public override bool IsEncrypted => false;
        public override CompressionMethod CompressionMethod => CompressionMethod.None;
        public override byte[] Read(FByteBulkDataHeader? header = null) => System.Text.Encoding.UTF8.GetBytes(Path);
    }

    [Fact]
    public void ExportBatchesMirrorLongRawPathsAndRetainCanceledRows()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var root = directory.CreateSubdirectory("data");
            File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Base.pak"), Path.Combine(root.FullName, "Base.pak"));
            var settings = new LocalProfile(root.FullName, "GAME_UE4_27", new VersionContainer(EGame.GAME_UE4_27), null, null);
            using var mount = GameMount.Open(settings);
            var vfs = new HookVfs(mount.Provider.Versions, "synthetic", 1000);
            var files = Enumerable.Range(0, 431).Select(i => $"Fixture/Content/Lang{i:D3}/voice.txt").ToDictionary(path => path,
                path => (GameFile)new SyntheticFile(vfs, path));
            mount.Provider.Files.AddFiles(files, readOrder: 1000);
            var index = new ResourceIndex(mount);
            var ids = index.Entries.Where(e => files.ContainsKey(e.Id.Path)).Select(e => e.Id.ToString()).ToArray();
            Assert.Equal(431, ids.Length);
            var output = Path.Combine(directory.FullName, new string('a', 115), new string('b', 115));
            var report = Path.Combine(output, "rows.jsonl");
            var query = new Export.Query(ids, output, false, "raw", null, Batch: true, Manifest: report);
            var flat = (query with { Ids = [ids[0], ids[^1]], Flat = true, Overwrite = true }).Run(settings, mount, () => index);
            Assert.Equal("invalid_argument", flat.Error);
            Assert.Contains(ids[0], flat.Hint);
            Assert.Contains(ids[^1], flat.Hint);
            Assert.Contains("voice.txt", flat.Hint);
            var ambiguous = (query with { Strict = true }).Run(settings, mount,
                () => throw new SelectionError("ambiguous_source", ["first.pak", "second.pak", "third.pak"]));
            Assert.Equal("ambiguous_source", ambiguous.Error);
            Assert.Null(ambiguous.Hint);
            var target = Path.Combine(output, ResourceId.Parse(ids[^1]).Path.Replace('/', Path.DirectorySeparatorChar));
            foreach (var blocked in new[] { target, Path.Combine(target, "rows.jsonl"), Path.GetDirectoryName(target)! })
            {
                var rejected = (query with { Manifest = blocked, Overwrite = true }).Run(settings, mount, () => index);
                Assert.Equal("invalid_argument", rejected.Error);
                Assert.False(Directory.Exists(output));
            }
            report = Path.Combine(Path.GetDirectoryName(target)!, "rows.jsonl");
            query = query with { Manifest = report };
            var strict = (query with { Ids = [.. ids, ids[0]], Strict = true }).Run(settings, mount, () => index);
            Assert.Equal("invalid_argument", strict.Error);
            Assert.False(Directory.Exists(output));
            var result = query.Run(settings, mount, () => index);
            Assert.Null(result.Error);
            Assert.Equal(ids, result.Items!.Select(item => item.Id));
            foreach (var item in result.Items!)
            {
                var path = ResourceId.Parse(item.Id).Path;
                Assert.Equal(Path.Combine(output, path.Replace('/', Path.DirectorySeparatorChar)), item.Path);
                Assert.Equal(path, File.ReadAllText(item.Path!));
            }
            Assert.True(report.Length > 260);
            Assert.Equal(431, File.ReadLines(report).Count());
            Assert.Equal("output_exists", query.Run(settings, mount, () => index).Error);
            var occupied = (query with { Ids = [ids[0]], Manifest = null }).Run(settings, mount, () => index);
            var conflict = Assert.Single(occupied.Items!);
            Assert.Equal("output_exists", conflict.Code);
            Assert.Contains(result.Items![0].Path!, conflict.Hint);
            using var stop = new CancellationTokenSource();
            var canceled = (query with { Overwrite = true }).Run(settings, mount, () => index, stop.Token,
                count => { if (count == 100) stop.Cancel(); });
            Assert.Equal(100, canceled.Items!.Length);
            Assert.Contains("canceled", File.ReadLines(report).Last());
        }
        finally { directory.Delete(true); }
    }

    private sealed class CancelingFile(IVfsReader vfs, GameFile inner, Action canceled) : FPakEntry(vfs, inner.Path)
    {
        public override bool IsEncrypted => false;
        public override CompressionMethod CompressionMethod => CompressionMethod.None;
        public override byte[] Read(FByteBulkDataHeader? header = null)
        {
            var bytes = inner.Read(header);
            canceled();
            return bytes;
        }
    }

    [Fact]
    public async Task CanceledExportRetainsPublishedReceipts()
    {
        using var queue = new JobQueue();
        var published = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var job = queue.Submit((token, _) =>
        {
            published.SetResult();
            token.WaitHandle.WaitOne(TimeSpan.FromSeconds(10));
            return new JobQueue.Result(Receipts: [new("first", true, "published", 42), new("second", false, Code: "canceled")]);
        }, "raw").Job!;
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
        var failures = queue.Read("result", job.Id, failedOnly: true);
        Assert.Equal("job_canceled", failures.Error);
        Assert.Equal("second", Assert.Single(failures.Data!.Receipts!).Id);
        Assert.Equal((int)Exit.Conflict, Jobs.Call(() => failures, failedOnly: true));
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
        await Failure(2, "invalid_argument", "jobs", "status", "unknown", "--profile", "unused");
        await Failure(2, "invalid_argument", "jobs", "cancel", "unknown", "--limit", "1");
        await Failure(2, "invalid_argument", "jobs", "result");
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

            async Task<string> Submit(string path, string expected, params string[] options)
            {
                var job = JsonLine(await Success(["search", "--profile", path, "--limit", "2", "--async", ..options]));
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
            var first = JsonLine(await Success("jobs", "result", id, "--wait", "--timeout", "30", "--limit", "1"));
            var second = JsonLine(await Success("jobs", "result", id, "--cursor", first.GetProperty("resultNext").GetString()!));
            Assert.Equal(sync.GetProperty("items")[0].GetRawText(), first.GetProperty("items")[0].GetRawText());
            Assert.Equal(sync.GetProperty("items")[1].GetRawText(), second.GetProperty("items")[0].GetRawText());
            Assert.Equal(sync.GetProperty("next").GetRawText(), second.GetProperty("next").GetRawText());
            Assert.Equal("completed", JsonLine(await Success("jobs", "cancel", id)).GetProperty("state").GetString());
            File.WriteAllText(Path.Combine(data.FullName, "Added.ini"), "{}");
            var stale = await Submit(profile, "failed", "--cursor", sync.GetProperty("next").GetString()!);
            var result = await Run(["jobs", "result", stale]);
            Assert.Equal(4, result.Exit);
            Assert.Empty(result.Stdout);
            var diagnostic = JsonLine(result.Stderr);
            Assert.Equal("stale_cursor", diagnostic.GetProperty("code").GetString());
            var versions = diagnostic.GetProperty("mountChange");
            Assert.Equal(sync.GetProperty("items")[0].GetProperty("id").GetString()!.Split(':')[1],
                versions.GetProperty("previousVersion").GetString());
            Assert.Equal(JsonLine(await Success("info", "--profile", profile)).GetProperty("version").GetString(),
                versions.GetProperty("currentVersion").GetString());
            var failed = await Submit(Path.Combine(folder.FullName, "missing.json"), "failed");
            await Failure(5, "mount_failed", "jobs", "result", failed, "--wait");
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
