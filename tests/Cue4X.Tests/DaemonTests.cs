using Xunit;

namespace Cue4X.Tests;

public sealed class DaemonTests(CliHost host) : CliTestBase(host)
{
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
