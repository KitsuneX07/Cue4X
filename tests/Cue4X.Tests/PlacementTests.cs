using System.Text.Json;
using Xunit;

namespace Cue4X.Tests;

public sealed class PlacementTests(CliHost host) : CliTestBase(host)
{
    [Fact]
    public async Task ListContinuesWithinWorldAndAcrossFailedInputs()
    {
        var directory = Directory.CreateTempSubdirectory();
        var profile = Path.Combine(directory.FullName, "demo.json");
        var root = directory.CreateSubdirectory("data");
        var config = directory.CreateSubdirectory("config").FullName;
        var list = Path.Combine(directory.FullName, "worlds.txt");
        void Mount(string file) => File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "meshes", file),
            Path.Combine(root.FullName, file));
        async Task<JsonElement> Page(int expected, string? code, params string[] args)
        {
            var result = await Run(args, directory.FullName, config, profile);
            Assert.True(result.Exit == expected, result.Stderr);
            if (code == null) Assert.Empty(result.Stderr);
            else Assert.Equal(code, JsonLine(result.Stderr).GetProperty("code").GetString());
            if (expected is 0 or 6) return JsonLine(result.Stdout);
            Assert.Empty(result.Stdout);
            return default;
        }
        try
        {
            File.WriteAllText(profile, """{"game":"GAME_UE4_27","root":"data"}""");
            Mount("Scene.pak");
            var package = (await Page(0, null, "search", "Stage")).GetProperty("items")[0].GetProperty("id").GetString()!;
            var slots = (await Page(0, null, "inspect", package)).GetProperty("items");
            var id = slots[0].GetProperty("id").GetString()!;
            var bad = slots[1].GetProperty("id").GetString()!;
            File.WriteAllLines(list, [id, bad, id]);
            string[] command = ["placements", "--ids-file", list, "--limit", "3"];
            var first = await Page(6, "partial", command);
            Assert.Equal("unsupported", first.GetProperty("items")[2].GetProperty("code").GetString());
            var cursor = first.GetProperty("next").GetString()!;
            var second = await Page(0, null, [.. command, "--cursor", cursor, "--no-daemon"]);
            Assert.Equal(2, second.GetProperty("items").GetArrayLength());
            Assert.Equal(JsonValueKind.Null, second.GetProperty("next").ValueKind);
            var single = await Page(0, null, "placements", id, "--limit", "1");
            var next = single.GetProperty("next").GetString()!;
            var tail = await Page(0, null, "placements", id, "--cursor", next);
            Assert.Equal(4, Assert.Single(tail.GetProperty("items").EnumerateArray()).GetProperty("actorSlot").GetInt32());
            Assert.Equal(JsonValueKind.Null, tail.GetProperty("next").ValueKind);
            File.WriteAllLines(list, [id, id, bad]);
            await Page(2, "invalid_cursor", [.. command, "--cursor", cursor]);
            await Page(2, "invalid_argument", [.. command, "--streaming-level", bad]);
            Mount("Tile.pak");
            await Page(4, "stale_cursor", "placements", id, "--cursor", next);
        }
        finally
        {
            if (OperatingSystem.IsWindows()) await Run(["daemon", "stop"], config: config);
            directory.Delete(true);
        }
    }
}
