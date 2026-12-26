using System.Text.Json;
using Xunit;

namespace Cue4X.Tests;

public sealed class SearchTests(CliHost host) : CliTestBase(host)
{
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
            await Failure(2, "invalid_cursor", "search", "Badge", "--cursor", token);
            Assert.Empty((await Page("--under", "Fixture/Cont")).GetProperty("items").EnumerateArray());
            var folder = Assert.Single((await Page("--under", "fixture", "--children", "--kind", "all")).GetProperty("items").EnumerateArray());
            Assert.Equal("Fixture/Content", folder.GetProperty("path").GetString());
            Assert.False(folder.TryGetProperty("id", out _));
            var shield = Assert.Single((await Page("Shield", "--limit", "5")).GetProperty("items").EnumerateArray());
            Assert.True(shield.TryGetProperty("id", out _));
            Assert.Single((await Page("*badge*", "--match", "glob", "--ext", "uasset")).GetProperty("items").EnumerateArray());

            File.WriteAllText(Path.Combine(root.FullName, "Note.ini"), "{}");
            var stale = await Run(["search", "--cursor", token], profile: profile);
            Assert.Equal(await Run(["search", "--no-daemon", "--cursor", token], profile: profile), stale);
            Assert.Equal(4, stale.Exit);
            Assert.Empty(stale.Stdout);
            Assert.Equal("stale_cursor", JsonLine(stale.Stderr).GetProperty("code").GetString());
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
