using Xunit;

namespace Cue4X.Tests;

public sealed class StorageTests(CliHost host) : CliTestBase(host)
{
    [Fact]
    public async Task CacheDoesNotReplaceForeignStorage()
    {
        var config = Directory.CreateTempSubdirectory();
        try
        {
            var file = Path.Combine(config.CreateSubdirectory("Cue4X").FullName, "cache");
            File.WriteAllText(file, "untouched");
            foreach (var verb in new[] { "info", "clean" })
            {
                var result = await Run(["cache", verb], config: config.FullName);
                Assert.Equal(5, result.Exit);
                Assert.Empty(result.Stdout);
                Assert.Equal("io_error", JsonLine(result.Stderr).GetProperty("code").GetString());
            }
            Assert.Equal("untouched", File.ReadAllText(file));
        }
        finally { config.Delete(true); }
    }

    [Fact]
    public async Task NextRunOnlyReapsExpiredInactiveScratch()
    {
        if (!OperatingSystem.IsWindows()) return;
        var paths = JsonLine(await Success("paths"));
        var temp = paths.GetProperty("temp").GetString()!;
        var bin = paths.GetProperty("bin").GetString()!;
        Assert.Equal(Path.Combine(bin, "Cue4X", "temp"), temp);
        DirectoryInfo Work(string kind, int days, bool owned = true)
        {
            var directory = Directory.CreateDirectory(Path.Combine(temp, kind, Guid.NewGuid().ToString("N")));
            if (owned) File.WriteAllText(Path.Combine(directory.FullName, ".cue4x-temp"), "");
            directory.LastWriteTimeUtc = DateTime.UtcNow.AddDays(-days);
            return directory;
        }
        var expired = Work("decode", 2);
        var oldInstall = Work("install", 2);
        var fresh = Work("decode", 0);
        var foreign = Work("decode", 2, false);
        var active = Work("install", 2);
        using var lease = File.Open(Path.Combine(active.FullName, ".cue4x-temp"), FileMode.Open, FileAccess.Read, FileShare.None);
        await Success("cache", "info");
        Assert.False(Directory.Exists(expired.FullName));
        Assert.False(Directory.Exists(oldInstall.FullName));
        Assert.True(Directory.Exists(fresh.FullName));
        Assert.True(Directory.Exists(foreign.FullName));
        Assert.True(Directory.Exists(active.FullName));
    }

    [Fact]
    public async Task CacheReportsAndDeletesOnlySelectedGeneratedFiles()
    {
        var config = Directory.CreateTempSubdirectory();
        try
        {
            var root = config.CreateSubdirectory("Cue4X");
            var cache = root.CreateSubdirectory("cache");
            var previews = cache.CreateSubdirectory("previews");
            var preview = Path.Combine(previews.FullName, $"preview-{Guid.NewGuid():N}.wav");
            var other = Path.Combine(previews.FullName, "preview-mine.wav");
            var index = Path.Combine(cache.CreateSubdirectory("indexes").FullName, new string('A', 64) + ".refs");
            var secret = Path.Combine(root.CreateSubdirectory("secrets").FullName, "keep.dpapi");
            foreach (var path in new[] { preview, other, index, secret }) File.WriteAllBytes(path, [1, 2, 3]);
            var report = await Run(["cache", "info"], config: config.FullName);
            Assert.Equal(0, report.Exit);
            Assert.Empty(report.Stderr);
            var rows = JsonLine(report.Stdout).GetProperty("items").EnumerateArray().ToArray();
            Assert.Equal(3, rows.Length);
            var row = Assert.Single(rows, x => x.GetProperty("type").GetString() == "previews");
            Assert.Equal(previews.FullName, row.GetProperty("path").GetString());
            Assert.Equal(3, row.GetProperty("bytes").GetInt64());
            Assert.Equal(1, row.GetProperty("files").GetInt32());
            await Failure(2, "invalid_argument", "cache", "clean", "--type", "secrets");
            await Failure(2, "invalid_argument", "cache", "info", "--type", "indexes");
            var selected = await Run(["cache", "clean", "--type", "previews"], config: config.FullName);
            Assert.Equal(0, selected.Exit);
            Assert.Empty(selected.Stderr);
            Assert.Equal(1, JsonLine(selected.Stdout).GetProperty("files").GetInt32());
            Assert.False(File.Exists(preview));
            Assert.True(File.Exists(index));
            var all = await Run(["cache", "clean"], config: config.FullName);
            Assert.Equal(0, all.Exit);
            Assert.Equal(3, JsonLine(all.Stdout).GetProperty("bytes").GetInt64());
            Assert.False(File.Exists(index));
            Assert.True(File.Exists(secret));
            Assert.True(File.Exists(other));
        }
        finally { config.Delete(true); }
    }

    [Fact]
    public async Task PathsDescribeTheActiveLayoutWithoutCreatingIt()
    {
        var config = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var (exit, stdout, stderr) = await Run(["paths"], config: config);
        Assert.Equal(0, exit);
        Assert.Empty(stderr);
        var paths = JsonLine(stdout);
        foreach (var name in new[] { "profiles", "cache", "secrets" })
            Assert.Equal(Path.Combine(config, "Cue4X", name), paths.GetProperty(name).GetString());
        foreach (var name in new[] { "bin", "tools", "temp", "backups" })
            Assert.True(Path.IsPathFullyQualified(paths.GetProperty(name).GetString()!));
        Assert.Equal(Path.Combine(Path.GetDirectoryName(paths.GetProperty("tools").GetString()!)!, "installation.json"),
            paths.GetProperty("installationRecord").GetString());
        Assert.False(Directory.Exists(config));
        await Failure(2, "invalid_argument", "paths", "unknown");
    }
}
