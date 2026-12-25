using System.Text.Json;
using Cue4X.Core;
using CUE4Parse.UE4.Assets.Objects;
using CUE4Parse.UE4.Assets.Objects.Properties;
using CUE4Parse.UE4.Objects.UObject;
using Xunit;

namespace Cue4X.Tests;

public partial class CliTests
{
    [Fact]
    public async Task InspectRetainsSlotsAndPropertyOrdinalsAcrossProcesses()
    {
        await Failure(2, "invalid_argument", "inspect", "pkg:old:Shield");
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

            var search = await Check(0, null, "search", "Shield");
            var package = search.GetProperty("items")[0].GetProperty("id").GetString()!;
            await Check(5, "unsupported", "refs", package);
            var first = await Check(0, null, "inspect", package, "--limit", "1");
            var token = first.GetProperty("next").GetString()!;
            var second = await Check(0, null, "inspect", package, "--cursor", token);
            var export = second.GetProperty("items")[0];
            Assert.Equal("Shield", export.GetProperty("name").GetString());
            Assert.Equal("Texture2D", export.GetProperty("type").GetString());
            Assert.Equal(first.GetProperty("items")[0].GetProperty("name").GetString(), export.GetProperty("name").GetString());
            var id = export.GetProperty("id").GetString()!;
            Assert.EndsWith("#1", id);
            var example = await Check(0, null, "inspect", id, "--fields", "name,value", "--limit", "1");
            Assert.Equal(50, example.GetProperty("items")[0].GetProperty("value").GetInt32());
            await Check(2, "invalid_argument", "inspect", package, "--at", "/0");
            await Check(2, "invalid_argument", "inspect", id, "--at", "/1", "--length", "4097");
            await Check(2, "invalid_argument", "inspect", id, "--at", "/1", "--offset", "0");
            await Check(2, "invalid_argument", "inspect", id, "--at", "/1", "--offset", "1", "--limit", "2");
            await Check(2, "invalid_cursor", "inspect", package, "--cursor", token, "--fields", "name");
            var page = await Check(0, null, "inspect", id, "--limit", "1", "--fields", "name");
            Assert.Equal("Score", page.GetProperty("items")[0].GetProperty("name").GetString());
            var next = page.GetProperty("next").GetString()!;
            await Check(2, "invalid_cursor", "inspect", id, "--at", "/1", "--fields", "name", "--cursor", next);
            var row = (await Check(0, null, "inspect", id, "--cursor", next, "--fields", "name")).GetProperty("items")[0];
            Assert.Equal("Score", row.GetProperty("name").GetString());
            Assert.False(row.TryGetProperty("value", out _));
            var at = row.GetProperty("at").GetString()!;
            Assert.Equal("/1", at);
            var scalar = await Check(0, null, "inspect", id, "--at", at);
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
