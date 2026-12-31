using Cue4X.Core;
using CUE4Parse.UE4.Assets.Exports.Component.StaticMesh;
using CUE4Parse.UE4.Objects.Core.Math;
using CUE4Parse_Conversion.Writers.USD;
using Xunit;

namespace Cue4X.Tests;

public sealed class StreamingWorldTests(CliHost host) : CliTestBase(host)
{
    [Theory]
    [InlineData("UE5_8", true)]
    [InlineData("UE6_0", false)]
    public async Task StreamingWorld(string version, bool independent)
    {
        var directory = Directory.CreateTempSubdirectory();
        var config = directory.CreateSubdirectory("config").FullName;
        try
        {
            var root = directory.CreateSubdirectory("data");
            var profile = Path.Combine(directory.FullName, "demo.json");

            File.WriteAllText(profile, $$"""{"game":"GAME_{{version}}","root":"data"}""");
            var tagged = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,
                "../../../../../external/CUE4Parse/CUE4Parse.Tests/Fixtures", version, "IoStore", "Tagged"));
            foreach (var file in Directory.GetFiles(tagged, "global.u*").Concat(
                Directory.GetFiles(Path.Combine(tagged, "Uncompressed"), "*.u*")))
                File.Copy(file, Path.Combine(root.FullName, Path.GetFileName(file)));

            async Task<System.Text.Json.JsonElement> Check(params string[] args)
            {
                var result = await Run(independent ? [.. args, "--no-daemon"] : args, directory.FullName, config, profile);
                Assert.True(result.Exit == 0, result.Stderr);
                Assert.Empty(result.Stderr);
                return JsonLine(result.Stdout).GetProperty("items");
            }

            var map = (await Check("search", "Streaming.umap")).EnumerateArray().Single();
            var objects = (await Check("inspect", map.GetProperty("id").GetString()!)).EnumerateArray().ToArray();
            string Id(string type) => objects.Single(o => o.GetProperty("type").GetString() == type).GetProperty("id").GetString()!;
            string[] export = ["export", Id("World"), "--format", "usda", "--output", "scene"];
            var link = Id("LevelStreamingAlwaysLoaded");
            async Task Failure(int exit, string code, params string[] args)
            {
                var result = await Run(independent ? [.. args, "--no-daemon"] : args, directory.FullName, config, profile);
                Assert.Equal(exit, result.Exit);
                Assert.Empty(result.Stdout);
                Assert.Equal(code, JsonLine(result.Stderr).GetProperty("code").GetString());
                Assert.False(Directory.Exists(Path.Combine(directory.FullName, "scene")));
            }
            await Failure(5, "unsupported", export);
            await Failure(3, "not_found", [.. export, "--streaming-level", Id("Level")]);
            await Failure(3, "not_found", "placements", Id("World"), "--streaming-level", Id("Level"));
            var placement = Assert.Single((await Check("placements", Id("World"), "--streaming-level", link)).EnumerateArray());
            Assert.Equal(link, placement.GetProperty("streamingLevel").GetString());
            Assert.NotEqual(Id("World"), placement.GetProperty("sourceWorld").GetString());
            var local = placement.GetProperty("transform");
            var parent = placement.GetProperty("levelTransform");
            Assert.Equal("[1000,2000,3000]", parent.GetProperty("translation").GetRawText());
            Assert.Equal("[2,2,2]", parent.GetProperty("scale").GetRawText());
            Assert.Equal("[125,-250,375]", local.GetProperty("translation").GetRawText());
            Assert.Equal("[1.25,0.75,1.5]", local.GetProperty("scale").GetRawText());
            Assert.False(Directory.Exists(Path.Combine(directory.FullName, "scene")));
            var receipt = (await Check([.. export, "--streaming-level", link]))[0];
            var files = receipt.GetProperty("artifacts");
            Assert.Equal(link, receipt.GetProperty("streamingLevel").GetString());
            Assert.Equal(Id("World"), receipt.GetProperty("id").GetString());
            Assert.Equal(2, files.GetArrayLength());
            var scene = File.ReadAllText(files[0].GetProperty("path").GetString()!);
            var mesh = files[1].GetProperty("path").GetString()!;
            Assert.Contains("metersPerUnit = 0.01", scene);
            Assert.Contains("upAxis = \"Z\"", scene);
            Assert.Contains($"@./{Path.GetFileName(mesh)}@", scene);
            Assert.Contains("point3f[] points", File.ReadAllText(mesh));
            var scopes = scene.Split("def Scope");
            Assert.Contains("(1000, -2000, 3000)", scopes[0]);
            Assert.Contains("(2, 2, 2)", scopes[0]);
            Assert.Equal(2, scopes.Length);
            Assert.Contains("(125, 250, 375)", scopes[1]);
            Assert.Contains("(1.25, 0.75, 1.5)", scopes[1]);
        }
        finally
        {
            if (!independent && OperatingSystem.IsWindows()) await Run(["daemon", "stop"], config: config);
            directory.Delete(true);
        }
    }
}
