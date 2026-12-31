using System.Text.Json;
using Cue4X.Core;
using CUE4Parse.UE4.Assets.Objects;
using CUE4Parse.UE4.Assets.Objects.Properties;
using CUE4Parse.UE4.Objects.Core.i18N;
using CUE4Parse.UE4.Objects.UObject;
using Xunit;

namespace Cue4X.Tests;

public sealed class TextScanTests(CliHost host) : CliTestBase(host)
{
    [Fact]
    public async Task TextScopeExplainsExcludedDatabases()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var profile = Path.Combine(directory.FullName, "demo.json");
            File.WriteAllText(profile, """{"game":"GAME_UE4_27","root":"data"}""");
            var root = directory.CreateSubdirectory("data");
            File.WriteAllBytes(Path.Combine(root.FullName, "stub.uasset"), [0]);
            File.WriteAllBytes(Path.Combine(root.FullName, "invalid.db"), [0]);
            foreach (var extension in new[] { "db", "ini" })
            {
                var result = await Run(["search", "word", "--scan", "text", "--kind", "file", "--ext", extension], profile: profile);
                Assert.Equal(0, result.Exit);
                Assert.Empty(result.Stderr);
                var scan = JsonLine(result.Stdout).GetProperty("scan");
                Assert.Equal(0, scan.GetProperty("text").GetProperty("files").GetInt32());
                Assert.Contains(extension == "db" ? "--find" : "--kind", scan.GetProperty("hint").GetString());
            }
        }
        finally { directory.Delete(true); }
    }

    [Theory]
    [InlineData("nodes")]
    [InlineData("files")]
    [InlineData("fileBytes")]
    public async Task EmptyTextScanContinuesAtBudget(string reason)
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var profile = Path.Combine(directory.FullName, "demo.json");
            File.WriteAllText(profile, """{"game":"GAME_UE4_27","root":"AAA"}""");
            var root = directory.CreateSubdirectory("AAA");
            File.WriteAllBytes(Path.Combine(root.FullName, "stub.uasset"), [0]);
            var prefix = reason == "nodes" ? string.Concat(Enumerable.Repeat("0,", 99999)) : "";
            TitleMediaTests.Pak(Path.Combine(root.FullName, "Hits.pak"), "hits.json",
                System.Text.Encoding.UTF8.GetBytes("[" + prefix + "\"hit\",\"hit\"]"));
            if (reason != "nodes")
            {
                var value = reason == "files" ? "x" : new string('x', 8 * 1024 * 1024);
                for (var i = 0; i < (reason == "files" ? 100 : 4); i++)
                    File.WriteAllText(Path.Combine(root.FullName, $"{i:D3}.ini"), value);
            }
            string[] args = ["search", "hit", "--kind", "file", "--scan", "text", "--limit", "1"];
            var result = await Run(args, profile: profile);
            Assert.Equal(6, result.Exit);
            Assert.Equal("partial", JsonLine(result.Stderr).GetProperty("code").GetString());
            var first = JsonLine(result.Stdout);
            Assert.Empty(first.GetProperty("items").EnumerateArray());
            Assert.Equal(reason, first.GetProperty("scan").GetProperty("text").GetProperty("limit").GetString());
            var resume = first.GetProperty("next").GetString()!;
            Assert.NotNull(resume);
            var cursor = resume;
            var selectors = new List<string>();
            for (var i = 0; i < 2; i++)
            {
                var next = await Run([.. args, "--cursor", cursor!], profile: profile);
                Assert.True(next.Exit == 0, next.Stderr);
                Assert.Empty(next.Stderr);
                var page = JsonLine(next.Stdout);
                selectors.Add(Assert.Single(page.GetProperty("items").EnumerateArray()).GetProperty("at").GetString()!);
                cursor = page.GetProperty("next").GetString();
            }
            Assert.Null(cursor);
            Assert.Equal(reason == "nodes" ? ["/99999", "/100000"] : new[] { "/0", "/1" }, selectors);
            var changed = await Run([.. args, "--ext", "json", "--cursor", resume], profile: profile);
            Assert.Equal(2, changed.Exit);
            Assert.Empty(changed.Stdout);
            File.WriteAllText(Path.Combine(root.FullName, "more.ini"), "hit");
            var stale = await Run([.. args, "--cursor", resume], profile: profile);
            Assert.Equal(4, stale.Exit);
            Assert.Empty(stale.Stdout);
        }
        finally { directory.Delete(true); }
    }

    [Fact]
    public async Task PackageScanResumesAcrossEmptyWindowsAndBindsType()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var profile = Path.Combine(directory.FullName, "profile.json");
            File.WriteAllText(profile, """{"game":"GAME_UE4_27","root":"data"}""");
            var data = directory.CreateSubdirectory("data");
            var tables = Path.Combine(data.FullName, "Tables.pak");
            File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Tables", "Tables.pak"), tables);
            using (var mount = GameMount.Open(LocalProfile.Read(profile)))
            {
                foreach (var file in mount.Provider.Files.Values.Where(f => f.Name.StartsWith("Labels") || f.Name.StartsWith("Records")))
                {
                    var bytes = file.Read();
                    var labels = file.Name.StartsWith("Labels");
                    for (var i = labels ? 0 : 200; i < (labels ? 200 : 202); i++)
                    {
                        var group = data.CreateSubdirectory($"Group{i / 100}");
                        File.WriteAllBytes(Path.Combine(group.FullName, $"{i:D3}.{file.Extension}"), bytes);
                    }
                }
            }
            File.Delete(tables);
            string[] args = ["search", "Second", "--scan", "text", "--type", "DataTable", "--limit", "1"];
            string? cursor = null;
            var paths = new List<string>();
            for (var i = 0; i < 4; i++)
            {
                var result = await Run(cursor == null ? args : [.. args, "--cursor", cursor], profile: profile);
                var page = JsonLine(result.Stdout);
                if (i < 2)
                {
                    Assert.Equal(6, result.Exit);
                    Assert.Equal("partial", JsonLine(result.Stderr).GetProperty("code").GetString());
                    Assert.Empty(page.GetProperty("items").EnumerateArray());
                    Assert.Equal((i + 1) * 100, page.GetProperty("scan").GetProperty("resume").GetProperty("input").GetInt32());
                }
                else
                {
                    Assert.Equal(0, result.Exit);
                    Assert.Empty(result.Stderr);
                    paths.Add(Assert.Single(page.GetProperty("items").EnumerateArray()).GetProperty("path").GetString()!);
                }
                cursor = page.GetProperty("next").GetString();
                if (i < 3) Assert.NotNull(cursor);
                if (i == 0)
                {
                    var changed = await Run(["search", "Second", "--scan", "text", "--type", "StringTable", "--cursor", cursor!], profile: profile);
                    Assert.Equal(2, changed.Exit);
                    Assert.Empty(changed.Stdout);
                    Assert.Equal("invalid_cursor", JsonLine(changed.Stderr).GetProperty("code").GetString());
                }
            }
            Assert.Null(cursor);
            Assert.Equal(["200.uasset", "201.uasset"], paths.Select(Path.GetFileName));
        }
        finally { directory.Delete(true); }
    }

    [Fact]
    public void NestedTextKeepsSelectorsAndHonorsLimits()
    {
        var id = ResourceId.Parse($"obj:{new string('A', 64)}:Demo.uasset#0");
        var map = new UScriptMap();
        map.Properties.Add(new StrProperty("中文"), new NameProperty(new FName("中文")));
        var array = new UScriptArray([new TextProperty(new FText("中文", "中文")), new MapProperty(map)], "Property");
        var node = Inspection.Read("/3", "中文", "ArrayProperty", new ArrayProperty(array), id);
        var hits = new List<TextHit>();
        new TextScan("中文", default).Visit(node, hits.Add);
        Assert.Equal(["/3/0", "/3/1/0/0", "/3/1/0/1"], hits.Select(hit => hit.At));
        var fieldHits = new List<TextHit>();
        new TextScan("中文", default).Visit(node, fieldHits.Add, row: 2);
        Assert.All(fieldHits, hit => Assert.Equal(2, hit.Index));
        var scan = new TextScan("中文", default);
        scan.Visit(node, hits.Add, depth: 32);
        Assert.Equal("depth", scan.Limit);
        Assert.Equal(0, scan.Matches);
        Assert.Throws<OperationCanceledException>(() => new TextScan("中文", new(true)).Visit(node, hits.Add));
    }

    [Fact]
    public async Task TextPagesAndJobsReadTablesWithoutMappings()
    {
        var schema = JsonLine(await Success("schema", "search")).GetProperty("result");
        var textMode = schema.GetProperty("modes").GetProperty("text");
        Assert.Contains("--offset", textMode.GetProperty("inspect").GetProperty("text").GetString());
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var profile = Path.Combine(directory.FullName, "profile.json");
            File.WriteAllText(profile, """{"game":"GAME_UE4_27","root":"data"}""");
            var data = directory.CreateSubdirectory("data");
            File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Tables", "Tables.pak"), Path.Combine(data.FullName, "Tables.pak"));
            async Task<JsonElement> Check(int exit, params string[] args)
            {
                var result = await Run(args, profile: profile);
                Assert.True(result.Exit == exit, result.Stderr + result.Stdout);
                if (exit == 0) Assert.Empty(result.Stderr);
                else Assert.Equal("partial", JsonLine(result.Stderr).GetProperty("code").GetString());
                return JsonLine(result.Stdout);
            }

            File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "documents", "Pages.pak"), Path.Combine(data.FullName, "Pages.pak"));
            async Task<JsonElement> FileHit(string query, string source)
            {
                var response = await Check(6, "search", query, "--scan", "text", "--kind", "file");
                var item = Assert.Single(response.GetProperty("items").EnumerateArray());
                foreach (var field in textMode.GetProperty("itemRequired").EnumerateArray())
                    Assert.True(item.TryGetProperty(field.GetString()!, out _));
                Assert.Equal(JsonValueKind.Null, response.GetProperty("resultNext").ValueKind);
                Assert.Equal(source, item.GetProperty("source").GetString());
                var id = item.GetProperty("id").GetString()!;
                var selected = item.TryGetProperty("offset", out var offset)
                    ? await Check(0, "inspect", id, "--offset", offset.ToString())
                    : await Check(0, "inspect", id, "--at", item.GetProperty("at").GetString()!);
                Assert.Contains(query, selected.GetProperty("selected").GetProperty("value").GetString()!, StringComparison.OrdinalIgnoreCase);
                return item;
            }

            var translation = await FileHit("开始", "locres.translation");
            var localized = await Check(6, "search", "开始", "--scan", "text", "--kind", "file", "--ext", "locres");
            Assert.Equal(translation.GetRawText(), localized.GetProperty("items")[0].GetRawText());
            await FileHit("tail", "text");
            Assert.Empty((await Check(0, "search", "namespace", "--scan", "text", "--ext", "locmeta")).GetProperty("items").EnumerateArray());
            await FileHit("PLAY", "locres.key");
            await FileHit("Menu", "locres.namespace");
            await FileHit("zh", "locmeta.compiledCultures");
            Assert.Equal(301, (await FileHit("end", "text")).GetProperty("offset").GetInt32());
            var json = await Check(6, "search", "中文", "--scan", "text");
            Assert.Contains(json.GetProperty("items").EnumerateArray(), item => item.GetProperty("source").GetString() == "json.string");
            Assert.True(json.GetProperty("scan").GetProperty("text").GetProperty("fileBytes").GetInt64() > 0);
            await Failure(2, "invalid_argument", "search", "Play", "--scan", "text", "--kind", "file", "--type", "Texture2D");
            Assert.Empty((await Check(0, "search", "Farewell")).GetProperty("items").EnumerateArray());
            await Failure(2, "invalid_argument", "search", "--under", "Fixture", "--scan", "text");
            await Failure(2, "invalid_argument", "search", "Bye", "--scan", "text", "--value", "1");
            string[] scan = ["--scan", "text"];
            var page = await Check(6, ["search", "Farewell", ..scan, "--no-daemon"]);
            Assert.True(page.GetProperty("partial").GetBoolean());
            Assert.True(page.GetProperty("scan").GetProperty("failed").GetInt32() > 0);
            var key = Assert.Single(page.GetProperty("items").EnumerateArray());
            Assert.EndsWith("Labels.uasset", key.GetProperty("path").GetString());
            Assert.Equal("stringTable.key", key.GetProperty("source").GetString());
            var value = Assert.Single((await Check(6, ["search", "bye", ..scan])).GetProperty("items").EnumerateArray());
            Assert.Equal("Bye", value.GetProperty("context").GetString());
            Assert.Equal(key.GetProperty("id").GetString(), value.GetProperty("id").GetString());
            Assert.Equal(key.GetProperty("index").GetInt32(), value.GetProperty("index").GetInt32());
            foreach (var hit in new[] { key, value })
            {
                var entry = await Check(0, "inspect", hit.GetProperty("id").GetString()!, "--entry", hit.GetProperty("index").ToString());
                var pair = entry.GetProperty("items");
                Assert.Equal("Farewell", pair[0].GetProperty("value").GetString());
                Assert.Equal("Bye", pair[1].GetProperty("value").GetString());
            }
            var labels = key.GetProperty("id").GetString()!;
            var index = key.GetProperty("index").ToString();
            var entryFirst = await Check(0, "inspect", labels, "--entry", index, "--limit", "1", "--no-daemon");
            var entryCursor = entryFirst.GetProperty("next").GetString()!;
            var entrySecond = await Check(0, "inspect", labels, "--entry", index, "--cursor", entryCursor, "--limit", "1");
            Assert.Equal("/1", Assert.Single(entrySecond.GetProperty("items").EnumerateArray()).GetProperty("at").GetString());
            var slice = await Check(0, "inspect", labels, "--entry", "0", "--at", "/1", "--offset", "4999");
            Assert.Equal("A", slice.GetProperty("selected").GetProperty("value").GetString());

            await Failure(2, "invalid_argument", "inspect", labels, "--entry", "-1");
            await Failure(2, "invalid_argument", "inspect", labels, "--entry", index, "--at", "/3", "--offset", "-1");
            await Failure(2, "invalid_cursor", "inspect", labels, "--entry", "0", "--limit", "1", "--cursor", entryCursor);
            await Failure(3, "not_found", "inspect", "--profile", profile, labels, "--entry", "999");
            await Failure(3, "not_found", "inspect", "--profile", profile, labels, "--entry", index, "--at", "/2");
            var empty = await Check(0, ["search", "Labels", ..scan, "--under", "Fixture/Content", "--type", "Texture2D", "--no-daemon"]);
            Assert.False(empty.GetProperty("partial").GetBoolean());
            Assert.Equal(4, empty.GetProperty("scan").GetProperty("packages").GetInt32());
            Assert.Equal("present", empty.GetProperty("scope").GetString());
            Assert.Empty(empty.GetProperty("items").EnumerateArray());
            var row = Assert.Single((await Check(6, ["search", "Second", ..scan])).GetProperty("items").EnumerateArray());
            Assert.Equal("dataTable.name", row.GetProperty("source").GetString());
            Assert.Equal(1, row.GetProperty("index").GetInt32());
            var rowPage = await Check(0, "inspect", row.GetProperty("id").GetString()!, "--entry", row.GetProperty("index").ToString());
            Assert.Equal("Second", rowPage.GetProperty("rowName").GetString());
            var longValue = await Check(6, ["search", new string('A', 150), ..scan]);
            Assert.True(Assert.Single(longValue.GetProperty("items").EnumerateArray()).GetProperty("context").GetString()!.Length <= 98);
            var first = await Check(6, ["search", "e", ..scan, "--limit", "1"]);
            var cursor = first.GetProperty("next").GetString()!;
            await Failure(2, "invalid_cursor", "search", "Bye", "--scan", "text", "--cursor", cursor);
            await Failure(2, "invalid_cursor", "search", "e", "--scan", "text", "--kind", "package", "--cursor", cursor);
            var second = await Check(6, ["search", "e", ..scan, "--cursor", cursor]);
            Assert.NotEqual(first.GetProperty("items")[0].GetProperty("context").GetString(), second.GetProperty("items")[0].GetProperty("context").GetString());
            var job = (await Check(0, ["search", "Farewell", ..scan, "--async"])).GetProperty("id").GetString()!;
            for (var attempt = 0; attempt < 30; attempt++)
            {
                if ((await Check(0, "jobs", "status", job)).GetProperty("state").GetString() == "completed") break;
                await Task.Delay(50);
            }
            var result = await Check(6, "jobs", "result", job);
            Assert.Equal(JsonValueKind.Null, result.GetProperty("resultNext").ValueKind);
            Assert.Equal(key.GetRawText(), result.GetProperty("items")[0].GetRawText());
        }
        finally
        {
            directory.Delete(true);
        }
    }
}
