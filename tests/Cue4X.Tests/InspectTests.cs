using System.Text.Json;
using Cue4X.Core;
using CUE4Parse.UE4.Assets.Objects;
using CUE4Parse.UE4.Assets.Objects.Properties;
using CUE4Parse.UE4.Objects.UObject;
using Xunit;

namespace Cue4X.Tests;

public sealed class InspectTests(CliHost host) : CliTestBase(host)
{
    [Fact]
    public async Task InspectRetainsSlotsAndPropertyOrdinalsAcrossProcesses()
    {
        await Failure(2, "invalid_argument", "inspect", "pkg:old:Shield");
        var schema = JsonLine(await Success("schema", "inspect")).GetProperty("result");
        Assert.Contains("--entry", await Success("inspect", "--help"));
        Assert.Contains("rowName", schema.GetProperty("constraints").GetProperty("entry").GetString());
        var modes = schema.GetProperty("modes");
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var profile = Path.Combine(directory.FullName, "demo.json");
            File.WriteAllText(profile, """{"game":"GAME_UE4_27","root":"data"}""");
            var root = directory.CreateSubdirectory("data");
            foreach (var file in Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "Fixtures"), "*.pak"))
                File.Copy(file, Path.Combine(root.FullName, Path.GetFileName(file)));

            async Task<JsonElement> Check(int exit, string? code, params string[] args)
            {
                var result = await Run(args, profile: profile);
                Assert.Equal(result, await Run([..args, "--no-daemon"], profile: profile));
                Assert.True(result.Exit == exit, result.Stderr);
                if (exit == 0)
                {
                    Assert.Empty(result.Stderr);
                    return JsonLine(result.Stdout);
                }
                Assert.Empty(result.Stdout);
                Assert.Equal(code, JsonLine(result.Stderr).GetProperty("code").GetString());
                return default;
            }

            var grouped = await Check(0, null, "search", "--under", "Fixture/Content", "--scan", "exports", "--group", "type");
            var texture = grouped.GetProperty("items").EnumerateArray().Single(row => row.GetProperty("group").GetString() == "Texture2D");
            Assert.Equal(3, texture.GetProperty("count").GetInt32());
            var directoryStats = await Check(0, null, "search", "Shield", "--group", "directory");
            var folder = directoryStats.GetProperty("items")[0];
            Assert.Equal("Fixture/Content", folder.GetProperty("group").GetString());
            Assert.Equal(1, folder.GetProperty("count").GetInt32());
            Assert.Equal(740, folder.GetProperty("bytes").GetInt64());
            var sizes = await Check(0, null, "search", "Shield", "--group", "size");
            Assert.Equal(folder.GetProperty("bytes").GetInt64(), sizes.GetProperty("items")[0].GetProperty("bytes").GetInt64());
            string[] scan = ["search", "Shield", "--scan", "properties", "--type", "Texture2D", "--property", "Score"];
            var matches = await Check(0, null, [..scan, "--limit", "1"]);
            var continuation = matches.GetProperty("next").GetString()!;
            await Check(2, "invalid_cursor", [..scan, "--cursor", continuation, "--value", "41"]);
            foreach (var unmatched in new[] { "\"41\"", "true" })
                Assert.Empty((await Check(0, null, [..scan, "--value", unmatched])).GetProperty("items").EnumerateArray());
            var selected = await Check(0, null, [..scan, "--value", "41"]);
            var hit = Assert.Single(selected.GetProperty("items").EnumerateArray());
            Assert.Equal("/1", hit.GetProperty("at").GetString());
            Assert.EndsWith("#0", hit.GetProperty("id").GetString());
            Assert.Empty((await Check(0, null, [..scan, "--value", "null"])).GetProperty("items").EnumerateArray());
            await Check(2, "invalid_argument", "search", "--scan", "exports");
            File.WriteAllBytes(Path.Combine(root.FullName, "Broken.uasset"), [0]);
            var broken = await Run(["search", "Broken", "--scan", "exports", "--no-daemon"], profile: profile);
            Assert.Equal(6, broken.Exit);
            Assert.Equal("partial", JsonLine(broken.Stderr).GetProperty("code").GetString());
            Assert.Equal(1, JsonLine(broken.Stdout).GetProperty("scan").GetProperty("failed").GetInt32());
            File.Delete(Path.Combine(root.FullName, "Broken.uasset"));
            var search = await Check(0, null, "search", "Shield");
            var package = search.GetProperty("items")[0].GetProperty("id").GetString()!;
            var refs = await Check(0, null, "refs", package);
            Assert.Equal("live", refs.GetProperty("source").GetString());
            Assert.Equal("pak-imports", refs.GetProperty("scope").GetString());
            Assert.Empty(refs.GetProperty("items").EnumerateArray());
            Assert.Equal(3, refs.GetProperty("coverage").GetProperty("scanned").GetInt32());
            Assert.False(refs.GetProperty("partial").GetBoolean());
            var first = await Check(0, null, "inspect", package, "--limit", "1");
            AssertRequired(schema, first);
            AssertRequired(modes.GetProperty("package"), first);
            AssertRequired(modes.GetProperty("package"), first.GetProperty("items")[0], "itemRequired");
            var token = first.GetProperty("next").GetString()!;
            var second = await Check(0, null, "inspect", package, "--cursor", token);
            var export = second.GetProperty("items")[0];
            Assert.Equal("Shield", export.GetProperty("name").GetString());
            Assert.Equal("Texture2D", export.GetProperty("type").GetString());
            Assert.Equal(first.GetProperty("items")[0].GetProperty("name").GetString(), export.GetProperty("name").GetString());
            var id = export.GetProperty("id").GetString()!;
            Assert.EndsWith("#1", id);
            await Check(5, "unsupported", "inspect", id, "--entry", "0");
            var example = await Check(0, null, "inspect", id, "--fields", "name,value", "--limit", "1");
            AssertRequired(schema, example);
            AssertRequired(modes.GetProperty("children"), example);
            AssertRequired(modes.GetProperty("children"), example.GetProperty("items")[0], "itemRequired");
            var exampleRow = example.GetProperty("items")[0];
            Assert.Equal(50, exampleRow.GetProperty("value").GetInt32());
            Assert.True(exampleRow.TryGetProperty("at", out _));
            Assert.False(exampleRow.TryGetProperty("type", out _));
            await Check(2, "invalid_argument", "inspect", package, "--at", "/0");
            await Check(2, "invalid_argument", "inspect", id, "--at", "/1", "--length", "4097");
            await Check(2, "invalid_argument", "inspect", id, "--at", "/1", "--offset", "0");
            await Check(2, "invalid_argument", "inspect", id, "--at", "/1", "--offset", "1", "--limit", "2");
            await Check(2, "invalid_cursor", "inspect", package, "--cursor", token, "--fields", "name");
            var page = await Check(0, null, "inspect", id, "--limit", "1", "--fields", "name");
            Assert.True(page.GetProperty("items")[0].TryGetProperty("at", out _));
            Assert.False(page.GetProperty("items")[0].TryGetProperty("value", out _));
            Assert.Equal("Score", page.GetProperty("items")[0].GetProperty("name").GetString());
            var next = page.GetProperty("next").GetString()!;
            await Check(2, "invalid_cursor", "inspect", id, "--at", "/1", "--fields", "name", "--cursor", next);
            var row = (await Check(0, null, "inspect", id, "--cursor", next, "--fields", "name")).GetProperty("items")[0];
            Assert.Equal("Score", row.GetProperty("name").GetString());
            Assert.False(row.TryGetProperty("value", out _));
            var at = row.GetProperty("at").GetString()!;
            Assert.Equal("/1", at);
            var scalar = await Check(0, null, "inspect", id, "--at", at);
            AssertRequired(schema, scalar);
            AssertRequired(modes.GetProperty("selected"), scalar);
            AssertRequired(modes.GetProperty("selected"), scalar.GetProperty("selected"), "itemRequired");
            var firstSlot = first.GetProperty("items")[0].GetProperty("id").GetString()!;
            var outgoing = await Check(0, null, "inspect", id, "--at", "/2");
            Assert.Equal(firstSlot, outgoing.GetProperty("selected").GetProperty("value").GetProperty("id").GetString());
            var other = await Check(0, null, "inspect", firstSlot, "--at", at);
            Assert.Equal(41, other.GetProperty("selected").GetProperty("value").GetInt32());
            Assert.Equal(51, scalar.GetProperty("selected").GetProperty("value").GetInt32());
            await Check(2, "invalid_cursor", "inspect", id, "--cursor", next);
            await Check(2, "invalid_cursor", "inspect", id, "--cursor", token);
            await Check(3, "not_found", "inspect", id[..^1] + "2");
            await Check(3, "not_found", "inspect", id, "--at", "/3");
            await Check(2, "invalid_argument", "inspect", id, "--at", "/01");
            await Check(2, "invalid_field", "inspect", package, "--fields", "value");
            File.WriteAllText(Path.Combine(root.FullName, "Changed.ini"), "changed");
            await Check(4, "stale_id", "inspect", id);
            await Check(4, "stale_cursor", "inspect", package, "--cursor", token);
        }
        finally
        {
            directory.Delete(true);
        }
    }

    [Fact]
    public void NestedCollectionsKeepNullEntriesAndAbsoluteSelectors()
    {
        var id = ResourceId.Parse($"obj:{new string('A', 64)}:Demo.uasset#0");
        var map = new UScriptMap();
        map.Properties.Add(new StrProperty("key"), null);
        var array = new UScriptArray([new ObjectProperty(new FPackageIndex()), new MapProperty(map)], "Property");
        var node = Inspection.Read("/3", "Children", "ArrayProperty", new ArrayProperty(array), id);
        Assert.Null(node.Select([0]).Value);
        var entry = node.Select([1, 0]);
        Assert.Equal("/3/1/0/0", entry.Select([0]).At);
        Assert.Equal("key", entry.Select([0]).Value);
        Assert.Null(entry.Select([1]).Value);
        Assert.Equal("not_found", Assert.Throws<SelectionError>(() => entry.Select([2])).Code);
    }

    [Fact]
    public void SlicesUnicodeScalarsAcrossPreviewBoundary()
    {
        var text = new string('a', 255) + "🌙末";
        Assert.Equal((text[..257], (int?)256), Inspection.Slice(text, 0, 256));
        Assert.Equal(("末", (int?)null), Inspection.Slice(text, 256, 1));
    }
}
