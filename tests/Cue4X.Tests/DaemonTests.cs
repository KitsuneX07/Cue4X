using System.IO.Pipes;
using System.Text.Json;
using Cue4X.Cli;
using Cue4X.Core;
using Xunit;

namespace Cue4X.Tests;

public sealed class DaemonTests(CliHost host) : CliTestBase(host)
{
    [Theory]
    [InlineData("handshake")]
    [InlineData("twice")]
    [InlineData("version")]
    [InlineData("response")]
    [InlineData("submit")]
    public async Task RetryOnlyBeforeSending(string failure)
    {
        if (!OperatingSystem.IsWindows() || !Daemon.Supported) return;
        // Run client and transport fixture in the test process so peer identity checks stay enabled.
        using var owner = new Mutex(false, Daemon.Name + "-owner");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        var token = timeout.Token;
        using var pipe = new NamedPipeServerStream(Daemon.Name, PipeDirection.InOut, 1, PipeTransmissionMode.Message,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        var action = failure switch { "submit" => "submit", "response" => "export", _ => "list" };
        var call = Task.Run(() =>
        {
            if (action == "list") return Daemon.Jobs(action, token);
            var settings = new LocalProfile(AppContext.BaseDirectory, "GAME_UE4_27", new(), null, null);
            var export = new Export.Query([$"pkg:{new string('A', 64)}:Fixture/Item.uasset"], Path.GetTempPath(), false, "raw", null);
            const string selection = "fixture.json";
            if (action == "submit") return Daemon.Jobs(action, token, selection: selection, export: export);
            Daemon.Query(selection, settings, false, null, token, export: export);
            throw new InvalidOperationException("Unexpected response.");
        }, token);
        await pipe.WaitForConnectionAsync(token);
        var build = typeof(Daemon).Module.ModuleVersionId;
        if (failure is "handshake" or "twice")
        {
            await Task.Delay(100, token);
            pipe.Disconnect();
            var retry = pipe.WaitForConnectionAsync(token);
            Assert.Same(retry, await Task.WhenAny(retry, call));
            await retry;
            if (failure == "twice")
            {
                await Task.Delay(100, token);
                pipe.Disconnect();
                Assert.Same(call, await Task.WhenAny(call, pipe.WaitForConnectionAsync(token)));
                var lost = await Assert.ThrowsAsync<Daemon.Unavailable>(() => call.WaitAsync(token));
                Assert.Equal("handshake", lost.Stage);
                return;
            }
        }
        await pipe.WriteAsync(JsonSerializer.SerializeToUtf8Bytes(failure == "version" ? Guid.Empty : build), token);
        if (failure != "version")
        {
            var data = new byte[65536];
            var count = await pipe.ReadAsync(data, token);
            using var message = JsonDocument.Parse(data.AsMemory(0, count));
            Assert.Equal(action, message.RootElement.GetProperty("Action").GetString());
            if (action != "list") Assert.Equal("raw", message.RootElement.GetProperty("Export").GetProperty("Format").GetString());
            if (failure == "handshake")
            {
                await pipe.WriteAsync(JsonSerializer.SerializeToUtf8Bytes(new Daemon.Reply(true, Jobs: new(Items: []))), token);
                Assert.Empty((await call.WaitAsync(token)).Items!);
                return;
            }
            pipe.Disconnect();
            Assert.Same(call, await Task.WhenAny(call, pipe.WaitForConnectionAsync(token)));
        }
        var error = await Assert.ThrowsAsync<Daemon.Unavailable>(() => call.WaitAsync(token));
        Assert.Equal(failure == "submit" ? "response" : failure, error.Stage);

        var stdout = Console.Out;
        var stderr = Console.Error;
        using var output = new StringWriter();
        using var errors = new StringWriter();
        try
        {
            Console.SetOut(output);
            Console.SetError(errors);
            Assert.Equal(5, Jobs.Call(() => throw error));
            Assert.Empty(output.ToString());
            var diagnostic = JsonLine(errors.ToString());
            Assert.Equal("daemon_unavailable", diagnostic.GetProperty("code").GetString());
            Assert.Equal(error.Stage, diagnostic.GetProperty("stage").GetString());
            if (error.Stage == "response")
                Assert.Contains("may have run", diagnostic.GetProperty("hint").GetString());
        }
        finally
        {
            Console.SetOut(stdout);
            Console.SetError(stderr);
        }
    }

    [Fact]
    public async Task KeyedPartialPagesReuseMountUntilKeyReadFails()
    {
        if (!OperatingSystem.IsWindows() || !Environment.Is64BitProcess) return;
        var folder = Directory.CreateTempSubdirectory();
        var profile = Path.Combine(folder.FullName, "demo.json");
        var keys = Path.Combine(folder.FullName, "keys.json");
        File.WriteAllText(profile, """{"game":"GAME_UE4_27","roots":["data","missing"],"keysFile":"keys.json"}""");
        File.WriteAllText(keys, $$"""{"mainKey":"{{new string('a', 64)}}"}""");
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Base.pak"),
            Path.Combine(folder.CreateSubdirectory("data").FullName, "Base.pak"));
        try
        {
            await Success("daemon", "restart");
            var first = await Run(["search", "--limit", "1"], profile: profile);
            Assert.Equal(6, first.Exit);
            Assert.Contains("partial", first.Stderr);
            var cursor = JsonLine(first.Stdout).GetProperty("next").GetString()!;
            var second = await Run(["search", "--limit", "1", "--cursor", cursor], profile: profile);
            Assert.Equal(await Run(["search", "--limit", "1", "--cursor", cursor, "--no-daemon"], profile: profile), second);
            Assert.Equal(6, second.Exit);
            Assert.Contains("Shield", second.Stdout);
            var status = JsonLine(await Success("daemon", "status"));
            Assert.Equal(1, status.GetProperty("opens").GetInt32());
            Assert.Equal(1, status.GetProperty("hits").GetInt32());
            File.Delete(keys);
            var failed = await Run(["search"], profile: profile);
            Assert.Equal(5, failed.Exit);
            Assert.Empty(failed.Stdout);
            Assert.Contains("mount_failed", failed.Stderr);
        }
        finally
        {
            await Success("daemon", "stop");
            folder.Delete(true);
        }
    }

    [Fact]
    public async Task ConcurrentClientsShareOneValidatedMount()
    {
        if (!OperatingSystem.IsWindows() || !Environment.Is64BitProcess)
            return;

        var folder = Directory.CreateTempSubdirectory();
        var profile = Path.Combine(folder.FullName, "demo.json");
        File.WriteAllText(profile, """{"game":"GAME_UE4_27","root":"."}""");
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Base.pak"), Path.Combine(folder.FullName, "Base.pak"));
        try
        {
            await Success("daemon", "stop");
            Assert.False(JsonLine(await Success("daemon", "status")).GetProperty("running").GetBoolean());
            var baseline = await Run(["info", "--no-daemon"], profile: profile);
            Assert.Equal(0, baseline.Exit);
            Assert.Empty(baseline.Stderr);
            Assert.False(JsonLine(await Success("daemon", "status")).GetProperty("running").GetBoolean());

            var calls = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ =>
                Run(["info", "--profile", "./demo.json"], folder.FullName)));
            Assert.All(calls, call => Assert.Equal(baseline, call));
            var status = JsonLine(await Success("daemon", "status"));
            Assert.Equal(1, status.GetProperty("opens").GetInt32());
            Assert.Equal(3, status.GetProperty("hits").GetInt32());

            File.WriteAllText(Path.Combine(folder.FullName, "Extra.ubulk"), "payload");
            var next = await Run(["info"], profile: profile);
            Assert.NotEqual(baseline.Stdout, next.Stdout);
            Assert.Equal(await Run(["info", "--no-daemon"], profile: profile), next);
            Assert.Equal(2, JsonLine(await Success("daemon", "status")).GetProperty("opens").GetInt32());
            Assert.Equal(0, JsonLine(await Success("daemon", "restart")).GetProperty("opens").GetInt32());
        }
        finally
        {
            await Success("daemon", "stop");
            folder.Delete(true);
        }
    }
}
