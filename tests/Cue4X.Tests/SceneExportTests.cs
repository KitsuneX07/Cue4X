using System.Text.Json;
using Xunit;

namespace Cue4X.Tests;

public sealed class SceneExportTests(CliHost host) : CliTestBase(host)
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ExportScene(bool independent)
    {
        var directory = Directory.CreateTempSubdirectory();
        var profile = Path.Combine(directory.FullName, "demo.json");
        var config = directory.CreateSubdirectory("config").FullName;
        var root = directory.CreateSubdirectory("data");
        async Task<JsonElement> Check(int exit, string? code, params string[] args)
        {
            var result = await Run(independent ? [.. args, "--no-daemon"] : args, directory.FullName, config, profile);
            Assert.True(result.Exit == exit, result.Stderr);
            if (code == null) Assert.Empty(result.Stderr);
            else Assert.Equal(code, JsonLine(result.Stderr).GetProperty("code").GetString());
            if (exit is 0 or 6) return JsonLine(result.Stdout).GetProperty("items");
            Assert.Empty(result.Stdout);
            return default;
        }
        async Task<string> ObjectId(string name)
        {
            var package = (await Check(0, null, "search", name))[0].GetProperty("id").GetString()!;
            return (await Check(0, null, "inspect", package))[0].GetProperty("id").GetString()!;
        }

        try
        {
            File.WriteAllText(profile, """{"game":"GAME_UE4_27","root":"data"}""");
            void Mount(string file) => File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "meshes", file),
                Path.Combine(root.FullName, file));
            Mount("Scene.pak");
            Mount("Block.pak");
            var missing = await ObjectId("Stage");
            await Check(3, "not_found", "export", missing, "--format", "usda", "--output", "missing");
            Assert.False(Directory.Exists(Path.Combine(directory.FullName, "missing")));
            Mount("Tile.pak");
            var world = await ObjectId("Stage");
            string[] options = ["--format", "usda", "--output", "out"];
            await Check(4, "stale_id", ["export", missing, ..options]);
            await Check(2, "invalid_argument", ["export", world, ..options, "--lod", "all"]);
            var result = (await Check(0, null, ["export", world, ..options]))[0];
            var members = result.GetProperty("artifacts");
            Assert.Equal(2, members.GetArrayLength());
            var path = members[0].GetProperty("path").GetString()!;
            var scene = File.ReadAllText(path);
            Assert.Contains("def Mesh", scene);
            Assert.Contains("(30, -20, 0)", scene);
            Assert.Contains("(50, -20, 0)", scene);
            Assert.Contains("Actor_2", scene);
            Assert.Contains("Actor_4", scene);
            Assert.Equal(2, scene.Split("@./Stage.mesh0.usda@").Length - 1);
            Assert.Contains("points", File.ReadAllText(members[1].GetProperty("path").GetString()!));
            var block = await ObjectId("Block_C");
            var mixed = await Check(6, "partial", ["export", world, block, ..options]);
            Assert.Equal("output_exists", mixed[0].GetProperty("code").GetString());
            Assert.True(mixed[1].GetProperty("written").GetBoolean());
            await Check(4, "output_exists", ["export", world, ..options]);
            File.Delete(path);
            await Check(4, "output_exists", ["export", world, ..options]);
            Assert.False(File.Exists(path));
            await Check(0, null, ["export", world, ..options, "--overwrite"]);
        }
        finally { directory.Delete(true); }
    }
}
