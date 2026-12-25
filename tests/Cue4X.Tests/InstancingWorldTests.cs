using Cue4X.Core;
using CUE4Parse.UE4.Assets.Exports.Component.StaticMesh;
using CUE4Parse.UE4.Objects.Core.Math;
using CUE4Parse_Conversion.Writers.USD;
using Xunit;

namespace Cue4X.Tests;

public sealed class InstancingWorldTests(CliHost host) : CliTestBase(host)
{
    [Fact]
    public void InstanceHierarchy()
    {
        var parent = new FTransform(new FRotator(0, 90, 0), new FVector(10, 20, 30), new FVector(2, 3, 4));
        var child = new FInstancedStaticMeshInstanceData(new FTransform(FRotator.ZeroRotator, new FVector(5, 6, 7), FVector.OneVector));
        Assert.Equal("not_found", Assert.Throws<SelectionError>(() =>
            SceneExport.InstanceGroup(0, parent, [], "mesh.usda", default)).Message);
        var stage = new UsdStage(SceneExport.InstanceGroup(0, parent, [child], "mesh.usda", default));
        var parts = System.Text.Encoding.UTF8.GetString(stage.SerializeToBinary()).Split("def Mesh");
        Assert.Contains("(10, -20, 30)", parts[0]);
        Assert.Contains("-0.707", parts[0]);
        Assert.Contains("(2, 3, 4)", parts[0]);
        Assert.Contains("(5, -6, 7)", parts[1]);
    }

    [Theory]
    [InlineData("UE5_8", true)]
    [InlineData("UE6_0", false)]
    public async Task InstancingWorld(string version, bool independent)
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

            var map = (await Check("search", "Instancing.umap")).EnumerateArray().Single();
            var objects = (await Check("inspect", map.GetProperty("id").GetString()!)).EnumerateArray().ToArray();
            var world = objects.Single(o => o.GetProperty("type").GetString() == "World").GetProperty("id").GetString()!;
            string[] export = ["export", world, "--format", "usda", "--output", "scene"];
            var files = (await Check(export))[0].GetProperty("artifacts");
            Assert.Equal(2, files.GetArrayLength());
            var mesh = files[1].GetProperty("path").GetString()!;
            Assert.Equal("Instancing.mesh0.usda", Path.GetFileName(mesh));
            Assert.Contains("point3f[] points", File.ReadAllText(mesh));
            var scene = File.ReadAllText(files[0].GetProperty("path").GetString()!);
            Assert.Contains("metersPerUnit = 0.01", scene);
            Assert.Contains("upAxis = \"Z\"", scene);
            Assert.Equal(21, scene.Split("@./Instancing.mesh0.usda@").Length - 1);
            var groups = scene.Split("def Xform \"Component_");
            Assert.Equal(4, groups.Length);
            CheckGroup("4", 4, "(125, -0, 15)", "(1.125, 1.125, 1.125)", "-0.147");
            CheckGroup("2", 12, "(450, -650, 88)", "(1.025, 1.025, 1.025)", "-0.868");
            CheckGroup("1", 5, "(175, 300, 20)", "(0.9, 0.9, 0.9", "-0.199");

            void CheckGroup(string slot, int count, string location, string scale, string rotation)
            {
                var group = groups.Single(g => g.StartsWith(slot + "\""));
                var instances = group.Split("def Mesh \"Instance_");
                Assert.Equal(count + 1, instances.Length);
                var sample = instances.Single(i => i.Contains("xformOp:translate = " + location));
                Assert.Contains("xformOp:scale = " + scale, sample);
                Assert.Contains(rotation, sample);
            }

            var failure = await Run(independent ? [.. export, "--no-daemon"] : export, directory.FullName, config, profile);
            Assert.Equal(4, failure.Exit);
            Assert.Equal("output_exists", JsonLine(failure.Stderr).GetProperty("code").GetString());
            Assert.Empty(failure.Stdout);
        }
        finally
        {
            if (!independent && OperatingSystem.IsWindows()) await Run(["daemon", "stop"], config: config);
            directory.Delete(true);
        }
    }
}
