using Cue4X.Core;
using Xunit;

namespace Cue4X.Tests;

public sealed class MountTests(CliHost host) : CliTestBase(host)
{
    [Fact]
    public void MappingProbeBoundsAndMissingTypes()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var fixtures = Path.Combine(AppContext.BaseDirectory, "Fixtures");
            var data = directory.CreateSubdirectory("data");
            var map = Path.Combine(directory.FullName, "Probe.usmap");
            var bytes = File.ReadAllBytes(Path.Combine(fixtures, "mapped/Probe.usmap"));
            File.WriteAllBytes(map, bytes);
            var profile = LocalProfile.Parse(Path.Combine(directory.FullName, "demo.json"),
                """{"game":"GAME_UE4_27","root":"data","mappings":"Probe.usmap"}""");

            MappingProbe Read()
            {
                using var mount = GameMount.Open(profile);
                return MappingProbe.Run(profile, mount.Info, default).MappingProbe!;
            }

            File.Copy(Path.Combine(fixtures, "Base.pak"), Path.Combine(data.FullName, "Base.pak"));
            var tagged = Read();
            Assert.Equal("sampled", tagged.Status);
            Assert.Equal(0, tagged.Succeeded);
            Assert.Contains(tagged.Samples, sample => sample.Reason == "tagged");

            File.Copy(Path.Combine(fixtures, "mapped/Probe.pak"), Path.Combine(data.FullName, "Probe.pak"));
            // The synthetic v0 table starts with the length-prefixed Probe name.
            "Other"u8.CopyTo(bytes.AsSpan(17));
            File.WriteAllBytes(map, bytes);
            var unrelated = Read();
            Assert.Equal(0, unrelated.Succeeded);
            Assert.Contains(unrelated.Samples, sample => sample.Reason == "missingType");

            "Probe"u8.CopyTo(bytes.AsSpan(17));
            bytes[^8] = 1; // Map slot one instead of the required zero.
            File.WriteAllBytes(map, bytes);
            var conflict = Read();
            Assert.Equal(0, conflict.Succeeded);
            Assert.Contains(conflict.Samples, sample => sample.Reason == "unknownPropertyIndex");

            for (var i = 0; i <= tagged.Limit; i++)
                File.WriteAllText(Path.Combine(data.FullName, $"A{i:D2}.uasset"), "broken");
            var bounded = Read();
            Assert.True(bounded.Truncated);
            Assert.Equal(bounded.Limit, bounded.Scanned);
            Assert.Equal(0, bounded.Succeeded);
            Assert.Contains(bounded.Samples, sample => sample.Reason == "decodeFailed");
            Assert.Equal(bounded.Samples.OrderBy(sample => ResourceId.Parse(sample.Id).Path, StringComparer.Ordinal), bounded.Samples);
        }
        finally
        {
            directory.Delete(true);
        }
    }

    [Fact]
    public async Task InfoCountsLoadedScriptMetadataAndReportsMissingPayloads()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var root = directory.CreateSubdirectory("data");
            var profile = Path.Combine(directory.FullName, "demo.json");
            File.WriteAllText(profile, """{"game":"GAME_UE5_8","root":"data"}""");
            foreach (var file in Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "Fixtures", "IoStore")))
                File.Copy(file, Path.Combine(root.FullName, Path.GetFileName(file)));

            var complete = await Run(["info", "--no-daemon"], profile: profile);
            Assert.Equal(0, complete.Exit);
            Assert.Empty(complete.Stderr);
            Assert.Equal(2, JsonLine(complete.Stdout).GetProperty("mounted").GetInt32());

            File.Delete(Path.Combine(root.FullName, "global.ucas"));
            var partial = await Run(["info", "--no-daemon"], profile: profile);
            Assert.Equal(6, partial.Exit);
            Assert.Equal(1, JsonLine(partial.Stdout).GetProperty("unavailable").GetInt32());
            Assert.Contains("partial", partial.Stderr);
        }
        finally { directory.Delete(true); }
    }

    [Fact]
    public async Task InfoSelectsProfilesAndReportsCoverageAcrossProcesses()
    {
        await Failure(5, "profile_required", "info");
        await Failure(2, "invalid_argument", "info", "--profile");
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var root = directory.CreateSubdirectory("data");
            var profile = Path.Combine(directory.FullName, "demo.json");
            File.WriteAllText(profile, """{"game":"GAME_UE4_27","root":"data"}""");
            var archive = Path.Combine(root.FullName, "Base.pak");
            File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Base.pak"), archive);
            var first = await Run(["info"], profile: profile);
            Assert.Equal(0, first.Exit);
            Assert.Empty(first.Stderr);
            var summary = JsonLine(first.Stdout);
            Assert.Equal(1, summary.GetProperty("mounted").GetInt32());
            var coverage = summary.GetProperty("coverage");
            Assert.Equal("profile-root", coverage.GetProperty("sourceScope").GetString());
            Assert.Equal("unknown", coverage.GetProperty("gameCoverage").GetString());
            Assert.Equal(1, coverage.GetProperty("mounted").GetInt32());
            Assert.Equal(0, coverage.GetProperty("looseFiles").GetInt32());
            Assert.False(coverage.TryGetProperty("conflicts", out _));
            Assert.False(summary.GetProperty("mappings").GetBoolean());
            var explicitFile = await Run(["info", "--profile", profile], profile: "missing");
            Assert.Equal(first, explicitFile);
            var saved = await Run(["profile", "create", "demo", "--from", profile], config: directory.FullName);
            Assert.Equal(0, saved.Exit);
            Assert.Equal(first, await Run(["info", "--profile", "demo"], config: directory.FullName, profile: "missing"));

            File.WriteAllText(profile, """{"game":"GAME_UE4_27","root":"data","versioning":{"options":{"Test":true}}}""");
            var changed = await Run(["info"], profile: profile);
            Assert.Equal(0, changed.Exit);
            Assert.NotEqual(first.Stdout, changed.Stdout);
            File.WriteAllText(Path.Combine(root.FullName, "Extra.ubulk"), "payload");
            var payload = await Run(["info"], profile: profile);
            Assert.NotEqual(JsonLine(changed.Stdout).GetProperty("version").GetString(),
                JsonLine(payload.Stdout).GetProperty("version").GetString());

            var keys = Path.Combine(directory.FullName, "keys.json");
            File.WriteAllText(profile, """{"game":"GAME_UE4_27","root":"data","keysFile":"keys.json","mappings":"demo.usmap"}""");
            File.WriteAllBytes(Path.Combine(directory.FullName, "demo.usmap"),
                [0xc4, 0x30, 0, 0, 12, 0, 0, 0, 12, 0, 0, 0, ..new byte[12]]);
            File.WriteAllText(keys, $$$"""{"mainKey":"{{{new string('A', 64)}}}"}""");
            var mapped = await Run(["info"], profile: profile);
            Assert.Equal(0, mapped.Exit);
            Assert.True(JsonLine(mapped.Stdout).GetProperty("mappings").GetBoolean());
            File.WriteAllText(keys, $$$"""{"mainKey":"{{{new string('B', 64)}}}"}""");
            Assert.Equal(mapped, await Run(["info"], profile: profile));

            File.WriteAllText(Path.Combine(root.FullName, "private.pak"), "private");
            var partial = await Run(["info"], profile: profile);
            Assert.Equal(6, partial.Exit);
            Assert.Equal(1, JsonLine(partial.Stdout).GetProperty("coverage").GetProperty("skipped").GetInt32());
            Assert.Equal("partial", JsonLine(partial.Stderr).GetProperty("code").GetString());
            Assert.DoesNotContain("private", partial.Stdout + partial.Stderr);

            File.Delete(archive);
            File.Delete(Path.Combine(root.FullName, "Extra.ubulk"));
            var failed = await Run(["info"], profile: profile);
            Assert.Equal(5, failed.Exit);
            Assert.Empty(failed.Stdout);
            Assert.Equal("mount_failed", JsonLine(failed.Stderr).GetProperty("code").GetString());
        }
        finally
        {
            directory.Delete(true);
        }
    }

    [Fact]
    public void MountReleasesReadersOnSuccessAndFailure()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var file = Path.Combine(directory.FullName, "Base.pak");
            File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Base.pak"), file);
            var profile = LocalProfile.Parse(Path.Combine(directory.FullName, "demo.json"),
                """{"game":"GAME_UE4_27","root":"."}""");
            using (var mount = GameMount.Open(profile))
                Assert.Equal(1, mount.Info.Mounted);
            using (File.Open(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
            Assert.ThrowsAny<IOException>(() => GameMount.Open(profile with { KeysFile = file + ".missing" }));
            using (File.Open(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
            File.WriteAllText(file, "broken");
            Assert.Throws<InvalidDataException>(() => GameMount.Open(profile));
            using var exclusive = File.Open(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        }
        finally
        {
            directory.Delete(true);
        }
    }
}
