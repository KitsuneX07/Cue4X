using Cue4X.Core;
using Xunit;

namespace Cue4X.Tests;

public sealed class MountTests(CliHost host) : CliTestBase(host)
{
    [Theory]
    [InlineData("null")]
    [InlineData("[1]")]
    [InlineData("""["C:\\Game"]""")]
    [InlineData("""["/Video"]""")]
    [InlineData("""["Video/../Patch"]""")]
    [InlineData("""["."]""")]
    [InlineData("""["Video/*"]""")]
    [InlineData("""["Video//Cache"]""")]
    public async Task RejectInvalidExclusions(string rules)
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var profile = Path.Combine(directory.FullName, "demo.json");
            File.WriteAllText(profile, $$"""{"game":"GAME_UE4_27","root":".","excludeDirectories":{{rules}}}""");
            var result = await Run(["profile", "check", profile]);
            Assert.Equal(2, result.Exit);
            Assert.Empty(result.Stdout);
            Assert.Equal("excludeDirectories", JsonLine(result.Stderr).GetProperty("field").GetString());
        }
        finally { directory.Delete(true); }
    }

    [Fact]
    public async Task ExclusionsChangeVersionEvenWhenTheSameFilesMount()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var profile = Path.Combine(directory.FullName, "demo.json");
            var data = directory.CreateSubdirectory("data");
            var patch = directory.CreateSubdirectory("patch");
            var fixtures = Path.Combine(AppContext.BaseDirectory, "Fixtures");
            File.Copy(Path.Combine(fixtures, "Base.pak"), Path.Combine(data.FullName, "Base.pak"));
            File.Copy(Path.Combine(fixtures, "Base_1_P.pak"), Path.Combine(patch.FullName, "Patch_1_P.pak"));
            foreach (var root in new[] { data, patch })
                File.WriteAllBytes(Path.Combine(root.CreateSubdirectory("Video/Cache").FullName, "bad.pak"), [1]);
            File.WriteAllText(profile, """{"game":"GAME_UE4_27","roots":["data","patch"],"excludeDirectories":["Video\\Cache"]}""");
            var first = await Run(["search", "--limit", "1"], profile: profile);
            Assert.Equal(0, first.Exit);
            Assert.Empty(first.Stderr);
            var page = JsonLine(first.Stdout);
            var coverage = page.GetProperty("coverage");
            Assert.Equal(2, coverage.GetProperty("mounted").GetInt32());
            Assert.Equal(2, coverage.GetProperty("excluded").GetInt32());
            Assert.Equal("Video/Cache", Assert.Single(coverage.GetProperty("excludeDirectories").EnumerateArray()).GetString());
            var id = page.GetProperty("items")[0].GetProperty("id").GetString()!;
            var cursor = page.GetProperty("next").GetString()!;
            File.WriteAllText(profile, """{"game":"GAME_UE4_27","roots":["data","patch"],"excludeDirectories":["Video/Cache","Absent"]}""");
            var stale = await Run(["search", "--limit", "1", "--cursor", cursor], profile: profile);
            Assert.Equal(4, stale.Exit);
            Assert.Empty(stale.Stdout);
            Assert.Equal("stale_cursor", JsonLine(stale.Stderr).GetProperty("code").GetString());
            var inspect = await Run(["inspect", id], profile: profile);
            Assert.Equal(4, inspect.Exit);
            Assert.Empty(inspect.Stdout);
            Assert.Equal("stale_id", JsonLine(inspect.Stderr).GetProperty("code").GetString());
        }
        finally { directory.Delete(true); }
    }

    [Fact]
    public async Task IgnoreOnlyConfirmedForeignArchives()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var root = directory.CreateSubdirectory("data");
            var profile = Path.Combine(directory.FullName, "demo.json");
            File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Base.pak"), Path.Combine(root.FullName, "Base.pak"));
            var path = Path.Combine(root.FullName, "other.pak");
            using (var zip = new System.IO.Compression.ZipArchive(File.Create(path), System.IO.Compression.ZipArchiveMode.Create))
                zip.CreateEntry("readme.txt").Open().Dispose();
            var video = root.CreateSubdirectory("Video");
            File.WriteAllBytes(Path.Combine(video.FullName, "bad.pak"), [1]);
            File.Copy(Path.Combine(root.FullName, "Base.pak"), Path.Combine(video.FullName, "copy.pak"));
            File.WriteAllText(profile, """{"game":"GAME_UE4_27","root":"data","excludeDirectories":["Video"]}""");
            var complete = await Run(["info", "--explain"], profile: profile);
            Assert.Equal(0, complete.Exit);
            Assert.Empty(complete.Stderr);
            var data = JsonLine(complete.Stdout);
            Assert.Equal(1, data.GetProperty("coverage").GetProperty("excluded").GetInt32());
            Assert.Equal(1, data.GetProperty("ignored").GetInt32());
            Assert.Equal(1, data.GetProperty("mounted").GetInt32());
            Assert.Equal(0, data.GetProperty("unavailable").GetInt32());
            Assert.False(data.GetProperty("partial").GetBoolean());
            File.WriteAllBytes(Path.Combine(root.FullName, "truncated.pak"), File.ReadAllBytes(path)[..^1]);
            File.WriteAllBytes(Path.Combine(root.CreateSubdirectory("ThirdParty").FullName, "unknown.pak"), new byte[512]);
            foreach (var command in new[] { "info", "search" })
            {
                var partial = await Run([command], profile: profile);
                Assert.Equal(partial, await Run([command, "--no-daemon"], profile: profile));
                Assert.Equal(6, partial.Exit);
                Assert.Equal("partial", JsonLine(partial.Stderr).GetProperty("code").GetString());
                var coverage = JsonLine(partial.Stdout).GetProperty("coverage");
                Assert.Equal("unknown", coverage.GetProperty("gameCoverage").GetString());
                Assert.Equal(1, coverage.GetProperty("excluded").GetInt32());
                Assert.Equal(1, coverage.GetProperty("ignored").GetInt32());
                Assert.Equal(2, coverage.GetProperty("skipped").GetInt32());
            }
        }
        finally { directory.Delete(true); }
    }

    [Fact]
    public async Task ExplainPagesUnavailableSourcesEvenWithoutAUsableMount()
    {
        await Failure(2, "invalid_argument", "info", "--limit", "1");
        await Failure(2, "invalid_argument", "info", "--explain", "--limit", "0");
        await Failure(2, "invalid_cursor", "info", "--explain", "--cursor", "bad");
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var profile = Path.Combine(directory.FullName, "demo.json");
            File.WriteAllText(profile, """{"game":"GAME_UE5_8","roots":["a","b","missing"]}""");
            foreach (var name in new[] { "a", "b" })
            {
                var root = directory.CreateSubdirectory(name);
                File.WriteAllBytes(Path.Combine(root.FullName, "same.pak"), [1]);
            }
            File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "IoStore", "global.utoc"),
                Path.Combine(directory.FullName, "b", "global.utoc"));

            async Task<System.Text.Json.JsonElement> Check(int exit, string code, params string[] options)
            {
                string[] args = ["info", "--explain", .. options];
                var result = await Run(args, profile: profile);
                Assert.Equal(result, await Run([.. args, "--no-daemon"], profile: profile));
                Assert.Equal(exit, result.Exit);
                Assert.Equal(code, JsonLine(result.Stderr).GetProperty("code").GetString());
                Assert.DoesNotContain(directory.Name, result.Stdout);
                return JsonLine(result.Stdout);
            }

            var first = await Check(5, "mount_failed", "--limit", "2");
            Assert.Equal(4, first.GetProperty("unavailable").GetInt32());
            var reasons = first.GetProperty("reasons");
            Assert.Equal(1, reasons.GetProperty("missing_companion").GetInt32());
            Assert.Equal(1, reasons.GetProperty("access_failed").GetInt32());
            Assert.Equal(2, reasons.GetProperty("unknown").GetInt32());
            var cursor = first.GetProperty("next").GetString()!;
            var second = await Check(5, "mount_failed", "--cursor", cursor);
            Assert.Equal(reasons.GetRawText(), second.GetProperty("reasons").GetRawText());
            Assert.Equal(System.Text.Json.JsonValueKind.Null, second.GetProperty("next").ValueKind);
            var rows = first.GetProperty("items").EnumerateArray().Concat(second.GetProperty("items").EnumerateArray()).ToArray();
            Assert.Equal(4, rows.Length);
            Assert.Equal(["root1", "root2"], rows.Where(row => row.GetProperty("path").GetString() == "same.pak")
                .Select(row => row.GetProperty("root").GetString()));
            Assert.All(rows, row => Assert.NotEmpty(row.GetProperty("stage").GetString()!));

            File.WriteAllBytes(Path.Combine(directory.FullName, "a", "loose.uasset"), [0]);
            var partial = await Check(6, "partial");
            Assert.Equal(4, partial.GetProperty("items").GetArrayLength());
            var stale = await Run(["info", "--explain", "--cursor", cursor], profile: profile);
            Assert.Equal(4, stale.Exit);
            Assert.Empty(stale.Stdout);
            Assert.Equal("stale_cursor", JsonLine(stale.Stderr).GetProperty("code").GetString());
        }
        finally { directory.Delete(true); }
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void ReuseValidatedMountAndIndex(bool keyed, bool partial)
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var root = folder.CreateSubdirectory("data");
            File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Base.pak"), Path.Combine(root.FullName, "Base.pak"));
            var file = Path.Combine(folder.FullName, "profile.json");
            var keys = Path.Combine(folder.FullName, "keys.json");
            var roots = partial ? """["data","missing"]""" : """["data"]""";
            var source = keyed ? ",\"keysFile\":\"keys.json\"" : "";
            File.WriteAllText(file, $$"""{"game":"GAME_UE4_27","roots":{{roots}}{{source}}}""");
            void WriteKey(char digit) => File.WriteAllText(keys, $$"""{"mainKey":"{{new string(digit, 64)}}"}""");
            if (keyed) WriteKey('a');
            using var session = new MountSession();
            ResourceIndex Read() => session.Use(LocalProfile.Read(file), (mount, index) =>
            {
                Assert.Equal(partial, mount.Info.Partial);
                return index();
            });
            var first = Read();
            if (keyed) WriteKey('A');
            Assert.Same(first, Read());
            Assert.Equal((1, 1), (session.Opens, session.Hits));
            if (keyed)
            {
                WriteKey('b');
                var rotated = Read();
                Assert.NotSame(first, rotated);
                Assert.Equal(first.Version, rotated.Version);
                File.Delete(keys);
                Assert.Throws<FileNotFoundException>(() => Read());
                WriteKey('b');
                Assert.NotSame(rotated, Read());
                Assert.Equal((3, 1), (session.Opens, session.Hits));
            }
            File.WriteAllText(Path.Combine(root.FullName, "Extra.ubulk"), "new");
            Assert.NotEqual(first.Version, Read().Version);
        }
        finally { folder.Delete(true); }
    }

    [Fact]
    public async Task MultiRootPatchAndCoverage()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var file = Path.Combine(directory.FullName, "multi.json");
            var fixtures = Path.Combine(AppContext.BaseDirectory, "Fixtures");
            var primary = directory.CreateSubdirectory("primary");
            var extra = directory.CreateSubdirectory("extra");
            var other = directory.CreateSubdirectory("other");
            File.Copy(Path.Combine(fixtures, "Base.pak"), Path.Combine(primary.FullName, "Base.pak"));
            File.Copy(Path.Combine(fixtures, "Base_1_P.pak"), Path.Combine(extra.FullName, "Base_1_P.pak"));
            File.WriteAllText(file, """{"game":"GAME_UE4_27","roots":["primary","extra","other"]}""");
            var config = directory.CreateSubdirectory("config").FullName;
            var created = await Run(["profile", "create", "multi", "--from", file], config: config);
            Assert.Equal(0, created.Exit);
            Assert.Empty(created.Stderr);
            Assert.Equal("multi", JsonLine(created.Stdout).GetProperty("name").GetString());
            var saved = await Run(["profile", "check", "multi"], config: config);
            Assert.Equal(0, saved.Exit);
            Assert.Empty(saved.Stderr);
            Assert.True(JsonLine(saved.Stdout).GetProperty("root").GetBoolean());
            var illegal = await Run(["profile", "create", "bad", "--from", file], config: extra.FullName);
            Assert.Equal(2, illegal.Exit);
            Assert.Empty(illegal.Stdout);
            Assert.Contains("roots", illegal.Stderr);
            Assert.False(Directory.Exists(Path.Combine(extra.FullName, "profiles")));
            using (var patched = GameMount.Open(LocalProfile.Read(file)))
            {
                var entry = new ResourceIndex(patched).Entries.Single(item => item.File.Name == "Shield.uasset");
                Assert.Same(entry.File, patched.Provider.Files[entry.File.Path]);
                Assert.Equal("Shield", patched.Provider.LoadPackage(entry.File).GetExport(1)!.Name);
            }
            var original = await Run(["search", "Shield"], profile: file);
            Assert.Equal(0, original.Exit);
            Assert.Empty(original.Stderr);
            var id = JsonLine(original.Stdout).GetProperty("items")[0].GetProperty("id").GetString()!;
            File.WriteAllText(file, """{"game":"GAME_UE4_27","roots":["other","extra","primary"]}""");
            var stale = await Run(["inspect", id], profile: file);
            Assert.Equal(4, stale.Exit);
            Assert.Empty(stale.Stdout);
            var change = JsonLine(stale.Stderr).GetProperty("mountChange");
            Assert.Equal(id.Split(':')[1], change.GetProperty("previousVersion").GetString());
            Assert.NotEqual(id.Split(':')[1], change.GetProperty("currentVersion").GetString());
            File.Copy(Path.Combine(fixtures, "Base_1_P.pak"), Path.Combine(other.FullName, "Base_1_P.pak"));
            foreach (var roots in new[] { """["primary","extra","other"]""", """["other","extra","primary"]""" })
            {
                File.WriteAllText(file, $$"""{"game":"GAME_UE4_27","roots":{{roots}}}""");
                using var mount = GameMount.Open(LocalProfile.Read(file));
                var view = new ResourceIndex(mount);
                var conflict = Assert.Single(view.Conflicts);
                Assert.Equal(2, conflict.Sources.Distinct().Count());
                Assert.False(mount.Provider.Files.ContainsKey(conflict.Path));
                Assert.NotEmpty(mount.Provider.Files[Assert.Single(view.Entries).File.Path].Read());
            }
            File.WriteAllText(file, """{"game":"GAME_UE4_27","roots":["primary","missing"]}""");
            foreach (var args in new[] { new[] { "info" }, new[] { "info", "--no-daemon" } })
            {
                var partial = await Run(args, profile: file);
                Assert.Equal(6, partial.Exit);
                Assert.Contains("partial", partial.Stderr);
                Assert.Equal("root2", JsonLine(partial.Stdout).GetProperty("coverage").GetProperty("unavailableRoots")[0].GetString());
            }
            foreach (var args in new[] { new[] { "search", "Shield" }, new[] { "search", "Shield", "--no-daemon" } })
            {
                var page = await Run(args, profile: file);
                Assert.Equal(6, page.Exit);
                Assert.Contains("partial", page.Stderr);
                Assert.Single(JsonLine(page.Stdout).GetProperty("items").EnumerateArray());
            }
            File.WriteAllText(file, """{"game":"GAME_UE4_27","roots":["gone","missing"]}""");
            var failed = await Run(["info", "--no-daemon"], profile: file);
            Assert.Equal(5, failed.Exit);
            Assert.Empty(failed.Stdout);
            Assert.Contains("mount_failed", failed.Stderr);
            foreach (var folder in new[] { extra, other })
                foreach (var name in new[] { "global.utoc", "global.ucas" })
                    File.Copy(Path.Combine(fixtures, "IoStore", name), Path.Combine(folder.FullName, name));
            foreach (var roots in new[] { """["primary","extra","other"]""", """["other","extra","primary"]""" })
            {
                File.WriteAllText(file, $$"""{"game":"GAME_UE5_8","roots":{{roots}}}""");
                using var mount = GameMount.Open(LocalProfile.Read(file));
                Assert.True(mount.Info.GlobalConflict);
                Assert.Equal(2, mount.Info.GlobalSources.Length);
                Assert.True(mount.Info.Partial);
                Assert.Null(mount.Provider.GlobalData);
                Assert.NotEmpty(Assert.Single(new ResourceIndex(mount).Entries).File.Read());
            }
        }
        finally { directory.Delete(true); }
    }

    [Fact]
    public void OrderedRootsShareOneView()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var file = Path.Combine(directory.FullName, "multi.json");
            LocalProfile Parse(string roots) => LocalProfile.Parse(file,
                $$"""{"game":"GAME_UE4_27","roots":{{roots}}}""");
            Assert.Throws<InvalidSetting>(() => Parse("[]"));
            Assert.Throws<InvalidSetting>(() => Parse("[null]"));
            Assert.Throws<InvalidSetting>(() => Parse("""["a"],"root":"b" """));
            var left = directory.CreateSubdirectory("a/Game");
            var right = directory.CreateSubdirectory("b/Game");
            File.WriteAllText(Path.Combine(left.FullName, "One.uasset"), "one");
            File.WriteAllText(Path.Combine(right.FullName, "Two.uasset"), "two");
            var profile = Parse("""["a/Game","b/Game"]""");
            Assert.Throws<SelectionError>(() => profile.CheckDestination(Path.Combine(right.FullName, "out")));
            using var mount = GameMount.Open(profile);
            var index = new ResourceIndex(mount);
            Assert.Equal(2, index.Entries.Count);
            Assert.Empty(index.Conflicts);
            using var reverse = GameMount.Open(Parse("""["b/Game","a/Game"]"""));
            Assert.NotEqual(mount.Info.Version, reverse.Info.Version);
            using var nested = GameMount.Open(Parse("""["a","a/Game","a"]"""));
            Assert.Equal(1, nested.Info.LooseFiles);
            using var partial = GameMount.Open(Parse("""["absent","b/Game"]"""));
            Assert.True(partial.Info.Partial);
            Assert.Equal(["root1"], partial.Info.UnavailableRoots);
            File.WriteAllText(Path.Combine(right.FullName, "One.uexp"), "right");
            File.WriteAllText(Path.Combine(left.FullName, "One.uexp"), "left");
            foreach (var settings in new[] { profile, Parse("""["b/Game","a/Game"]""") })
            {
                using var conflict = GameMount.Open(settings);
                var view = new ResourceIndex(conflict);
                Assert.Equal("Game/One.uasset", Assert.Single(view.Conflicts).Path);
                Assert.Equal("Game/Two.uasset", Assert.Single(view.Entries).Id.Path);
                Assert.False(conflict.Provider.Files.ContainsKey("Game/One.uasset"));
                Assert.Equal("two"u8.ToArray(), conflict.Provider.Files["Game/Two.uasset"].Read());
            }
        }
        finally { directory.Delete(true); }
    }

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
            directory.CreateSubdirectory("extra");
            var several = LocalProfile.Parse(Path.Combine(directory.FullName, "several.json"),
                """{"game":"GAME_UE4_27","roots":["data","extra"],"mappings":"Probe.usmap"}""");
            using (var isolated = GameMount.Open(several))
                Assert.Equal(tagged.Status, MappingProbe.Run(several, isolated.Info, default).MappingProbe!.Status);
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
            var explained = await Run(["info", "--explain"], profile: profile);
            Assert.Equal(0, explained.Exit);
            Assert.Empty(explained.Stderr);
            Assert.Empty(JsonLine(explained.Stdout).GetProperty("items").EnumerateArray());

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
