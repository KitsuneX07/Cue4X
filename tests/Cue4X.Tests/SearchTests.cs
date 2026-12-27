using System.Text.Json;
using Xunit;

namespace Cue4X.Tests;

public sealed class SearchTests(CliHost host) : CliTestBase(host)
{
    [Fact]
    public async Task PathListPreservesEvidenceAndBindsPagingToInputs()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var root = directory.CreateSubdirectory("data");
            var profile = Path.Combine(directory.FullName, "demo.json");
            File.WriteAllText(profile, """{"game":"GAME_UE4_27","root":"data"}""");
            File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Base.pak"), Path.Combine(root.FullName, "Base.pak"));
            const string hit = "Fixture/Content/Shield.uasset";
            var list = Path.Combine(directory.FullName, "paths.txt");
            File.WriteAllLines(list, [hit, hit.ToLowerInvariant(), "missing.wem", "../bad", hit]);
            string[] args = ["search", "--paths-file", list, "--limit", "3", "--profile", profile];
            var first = JsonLine(await Success(args));
            var rows = first.GetProperty("items");
            Assert.Equal("found", rows[0].GetProperty("status").GetString());
            Assert.EndsWith(hit, rows[0].GetProperty("id").GetString());
            Assert.Equal("candidate", rows[1].GetProperty("status").GetString());
            Assert.Equal(hit, rows[1].GetProperty("path").GetString());
            Assert.False(rows[1].TryGetProperty("id", out _));
            Assert.Equal("not_found", rows[2].GetProperty("status").GetString());
            var cursor = first.GetProperty("next").GetString()!;
            var next = JsonLine(await Success([.. args, "--cursor", cursor, "--no-daemon"]));
            Assert.Equal("invalid_argument", next.GetProperty("items")[0].GetProperty("status").GetString());
            Assert.Equal(rows[0].GetRawText(), next.GetProperty("items")[1].GetRawText());
            File.WriteAllText(Path.Combine(root.FullName, "broken.pak"), "broken");
            await Failure(4, "stale_cursor", [.. args, "--cursor", cursor]);
            var partial = await Run(args);
            Assert.Equal(6, partial.Exit);
            Assert.Equal("partial", JsonLine(partial.Stderr).GetProperty("code").GetString());
            Assert.Equal("unknown", JsonLine(partial.Stdout).GetProperty("items")[2].GetProperty("status").GetString());
            File.WriteAllLines(list, Enumerable.Repeat(hit, 10000));
            await Failure(2, "invalid_cursor", [.. args, "--cursor", cursor]);
            Assert.Equal(6, (await Run(args)).Exit);
            File.AppendAllLines(list, [hit]);
            await Failure(2, "invalid_argument", args);
            File.WriteAllBytes(list, [255, 255]);
            await Failure(2, "invalid_argument", args);
        }
        finally { directory.Delete(true); }
    }

    [Fact]
    public async Task SearchCountsConflictsOutsideTheRequestedPrefix()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var profile = Path.Combine(directory.FullName, "demo.json");
            File.WriteAllText(profile, """{"game":"GAME_UE4_27","root":"data"}""");
            var root = directory.CreateSubdirectory("data");
            var fixtures = Path.Combine(AppContext.BaseDirectory, "Fixtures");
            File.Copy(Path.Combine(fixtures, "Base.pak"), Path.Combine(root.FullName, "Base.pak"));
            foreach (var name in new[] { "Base_1_P.pak", "Other_1_P.pak" })
                File.Copy(Path.Combine(fixtures, "Base_1_P.pak"), Path.Combine(root.FullName, name));

            var info = await Run(["info"], profile: profile);
            Assert.Equal(0, info.Exit);
            Assert.Empty(info.Stderr);
            Assert.False(JsonLine(info.Stdout).GetProperty("partial").GetBoolean());
            var result = await Run(["search", "--under", "Absent"], profile: profile);
            Assert.Equal(4, result.Exit);
            Assert.Equal("ambiguous_source", JsonLine(result.Stderr).GetProperty("code").GetString());
            var page = JsonLine(result.Stdout);
            Assert.Equal("unknown", page.GetProperty("scope").GetString());
            Assert.True(page.GetProperty("partial").GetBoolean());
            var coverage = page.GetProperty("coverage");
            Assert.Equal(3, coverage.GetProperty("scanned").GetInt32());
            Assert.Equal(0, coverage.GetProperty("skipped").GetInt32());
            Assert.Equal(1, coverage.GetProperty("conflicts").GetInt32());
            var paths = Path.Combine(directory.FullName, "paths.txt");
            File.WriteAllLines(paths, ["Fixture/Content/Shield.uasset", "Fixture/Content/Badge.uasset"]);
            var checks = await Run(["search", "--paths-file", paths], profile: profile);
            Assert.Equal(4, checks.Exit);
            Assert.Equal("ambiguous_source", JsonLine(checks.Stderr).GetProperty("code").GetString());
            var items = JsonLine(checks.Stdout).GetProperty("items");
            Assert.Equal("ambiguous_source", items[0].GetProperty("status").GetString());
            Assert.Equal(2, items[0].GetProperty("sources").GetArrayLength());
            Assert.False(items[0].TryGetProperty("id", out _));
            Assert.Equal("found", items[1].GetProperty("status").GetString());
            await Failure(2, "invalid_argument", "search", "Badge", "--paths-file", paths, "--profile", profile);
        }
        finally { directory.Delete(true); }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PartialMountPreservesVisibleScope(bool independent)
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var profile = Path.Combine(directory.FullName, "demo.json");
            File.WriteAllText(profile, """{"game":"GAME_UE4_27","root":"data"}""");
            var root = directory.CreateSubdirectory("data");
            File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Base.pak"), Path.Combine(root.FullName, "Base.pak"));
            File.WriteAllText(Path.Combine(root.FullName, "broken.pak"), "broken");
            foreach (var (prefix, scope) in new[] { ("Absent", "unknown"), ("Fixture/Content", "present") })
            {
                string[] args = ["search", "NoSuchAsset", "--under", prefix];
                var result = await Run(independent ? [..args, "--no-daemon"] : args, profile: profile);
                Assert.Equal(6, result.Exit);
                Assert.Equal("partial", JsonLine(result.Stderr).GetProperty("code").GetString());
                var page = JsonLine(result.Stdout);
                Assert.Empty(page.GetProperty("items").EnumerateArray());
                Assert.Equal(scope, page.GetProperty("scope").GetString());
                Assert.True(page.GetProperty("partial").GetBoolean());
                var coverage = page.GetProperty("coverage");
                Assert.Equal("profile-root", coverage.GetProperty("sourceScope").GetString());
                Assert.Equal("unknown", coverage.GetProperty("gameCoverage").GetString());
                Assert.Equal(1, coverage.GetProperty("mounted").GetInt32());
                Assert.Equal(0, coverage.GetProperty("looseFiles").GetInt32());
                Assert.Equal(1, coverage.GetProperty("scanned").GetInt32());
                Assert.Equal(1, coverage.GetProperty("skipped").GetInt32());
                Assert.Equal(0, coverage.GetProperty("conflicts").GetInt32());
            }
        }
        finally { directory.Delete(true); }
    }

    [Fact]
    public async Task SearchPagesEffectivePathsAcrossProcesses()
    {
        await Failure(2, "invalid_field", "search", "--fields", "type");
        await Failure(2, "invalid_argument", "search", "[", "--match", "regex");
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var profile = Path.Combine(directory.FullName, "demo.json");
            File.WriteAllText(profile, """{"game":"GAME_UE4_27","root":"data"}""");
            var root = directory.CreateSubdirectory("data");
            foreach (var file in Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "Fixtures"), "Base*.pak"))
                File.Copy(file, Path.Combine(root.FullName, Path.GetFileName(file)));

            async Task<JsonElement> Page(params string[] args)
            {
                var result = await Run(["search", ..args], profile: profile);
                Assert.Equal("", result.Stderr);
                Assert.Equal(0, result.Exit);
                return JsonLine(result.Stdout);
            }

            Assert.Empty((await Page("--children")).GetProperty("items").EnumerateArray());
            var rootItem = Assert.Single((await Page("--kind", "all", "--children")).GetProperty("items").EnumerateArray());
            Assert.Equal("Fixture", rootItem.GetProperty("path").GetString());
            var missing = await Page("--under", "Fixture/NoSuchDir");
            Assert.Equal("missing", missing.GetProperty("scope").GetString());
            var empty = await Page("NoSuchAsset", "--under", "Fixture/Content");
            Assert.Empty(empty.GetProperty("items").EnumerateArray());
            Assert.Equal("present", empty.GetProperty("scope").GetString());
            await Failure(2, "invalid_argument", "search", "--under", "Fixture/");
            await Failure(2, "invalid_argument", "search", "--scan", "properties");
            await Failure(2, "invalid_argument", "search", "Shield", "--scan", "properties");
            await Failure(2, "invalid_argument", "search", "Shield", "--scan", "properties", "--property", "Score", "--value", "secret");
            var first = await Page("--limit", "1");
            Assert.Equal(first.GetRawText(), (await Page("--no-daemon", "--limit", "1")).GetRawText());
            var token = first.GetProperty("next").GetString()!;
            var second = await Page("--limit", "1", "--cursor", token);
            Assert.Equal(second.GetRawText(), (await Page("--no-daemon", "--limit", "1", "--cursor", token)).GetRawText());
            Assert.Equal(JsonValueKind.Null, second.GetProperty("next").ValueKind);
            Assert.Equal("Fixture/Content/Badge.uasset", first.GetProperty("items")[0].GetProperty("path").GetString());
            Assert.Equal("Fixture/Content/Shield.uasset", second.GetProperty("items")[0].GetProperty("path").GetString());
            var mismatch = await Run(["search", "Badge", "--cursor", token], profile: profile);
            Assert.Equal(2, mismatch.Exit);
            Assert.Empty(mismatch.Stdout);
            Assert.Equal("invalid_cursor", JsonLine(mismatch.Stderr).GetProperty("code").GetString());
            Assert.False(JsonLine(mismatch.Stderr).TryGetProperty("mountChange", out _));
            Assert.Empty((await Page("--under", "Fixture/Cont")).GetProperty("items").EnumerateArray());
            var folder = Assert.Single((await Page("--under", "fixture", "--children", "--kind", "all")).GetProperty("items").EnumerateArray());
            Assert.Equal("Fixture/Content", folder.GetProperty("path").GetString());
            Assert.False(folder.TryGetProperty("id", out _));
            var shield = Assert.Single((await Page("Shield", "--limit", "5")).GetProperty("items").EnumerateArray());
            Assert.True(shield.TryGetProperty("id", out _));
            Assert.Single((await Page("*badge*", "--match", "glob", "--ext", "uasset")).GetProperty("items").EnumerateArray());

            var oldId = shield.GetProperty("id").GetString()!;
            File.WriteAllText(Path.Combine(root.FullName, "ignored.log"), "noise");
            Assert.Equal(oldId, (await Page("Shield", "--no-daemon")).GetProperty("items")[0].GetProperty("id").GetString());
            File.WriteAllText(Path.Combine(root.FullName, "Note.ini"), "{}");
            var currentId = (await Page("Shield")).GetProperty("items")[0].GetProperty("id").GetString()!;
            var output = Path.Combine(directory.FullName, "retry");
            var failed = await Run(["export", oldId, "--format", "raw", "--output", output], profile: profile);
            Assert.Equal(4, failed.Exit);
            Assert.Empty(failed.Stdout);
            Assert.False(Directory.Exists(output));
            var diagnostic = JsonLine(failed.Stderr);
            Assert.Equal("stale_id", diagnostic.GetProperty("code").GetString());
            var change = diagnostic.GetProperty("mountChange");
            Assert.Equal(oldId.Split(':')[1], change.GetProperty("previousVersion").GetString());
            Assert.Equal(currentId.Split(':')[1], change.GetProperty("currentVersion").GetString());
            var retry = await Run(["export", currentId, "--format", "raw", "--output", output], profile: profile);
            Assert.Equal(0, retry.Exit);
            Assert.Empty(retry.Stderr);
            Assert.True(JsonLine(retry.Stdout).GetProperty("items")[0].GetProperty("written").GetBoolean());
            var stale = await Run(["search", "--cursor", token], profile: profile);
            Assert.Equal(await Run(["search", "--no-daemon", "--cursor", token], profile: profile), stale);
            Assert.Equal(4, stale.Exit);
            Assert.Empty(stale.Stdout);
            Assert.Equal("stale_cursor", JsonLine(stale.Stderr).GetProperty("code").GetString());
            Assert.Equal(change.GetRawText(), JsonLine(stale.Stderr).GetProperty("mountChange").GetRawText());
            var fileRow = Assert.Single((await Page("note", "--kind", "file", "--fields", "path")).GetProperty("items").EnumerateArray());
            Assert.True(fileRow.TryGetProperty("id", out _));
            Assert.EndsWith("Note.ini", fileRow.GetProperty("path").GetString());
            Assert.False(fileRow.TryGetProperty("kind", out _));
            File.WriteAllText(Path.Combine(root.FullName, "broken.pak"), "broken");
            var partial = await Run(["search", "absent"], profile: profile);
            Assert.Equal(6, partial.Exit);
            Assert.True(JsonLine(partial.Stdout).GetProperty("partial").GetBoolean());
            Assert.Equal("partial", JsonLine(partial.Stderr).GetProperty("code").GetString());
        }
        finally
        {
            directory.Delete(true);
        }
    }
}
