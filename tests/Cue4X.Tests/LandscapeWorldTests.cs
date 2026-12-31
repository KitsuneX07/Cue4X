using Cue4X.Core;
using CUE4Parse.FileProvider;
using CUE4Parse.UE4.Assets.Exports.Actor;
using CUE4Parse.UE4.Assets.Exports.Component;
using CUE4Parse.UE4.Objects.Engine;
using CUE4Parse.UE4.Objects.UObject;
using CUE4Parse.UE4.Versions;
using Xunit;

namespace Cue4X.Tests;

public sealed class LandscapeWorldTests(CliHost host) : CliTestBase(host)
{
    [Fact]
    public void LandscapeLayers()
    {
        byte[] pixels = [11, 12, 13, 14, 21, 22, 23, 24, 31, 32, 33, 34, 41, 42, 43, 44];
        var left = new LandscapeImages.Tile(-1, 2, 1, 1, 2, 0, pixels,
            new() { ["A/Grass"] = (pixels, 0), ["B/Grass"] = (pixels, 3) });
        byte[] next = [21, 22, 23, 24, 51, 52, 53, 54, 41, 42, 43, 44, 61, 62, 63, 64];
        var right = left with { X = 0, Data = next, Layers = new() { ["A/Grass"] = (next, 0), ["B/Grass"] = (next, 3) } };
        using var red = SixLabors.ImageSharp.Image.Load<SixLabors.ImageSharp.PixelFormats.L8>(LandscapeImages.Encode([right, left], "A/Grass"));
        Assert.Equal((3, 2), (red.Width, red.Height));
        Assert.Equal(23, red[1, 0].PackedValue);
        Assert.Equal(63, red[2, 1].PackedValue);
        using var alpha = SixLabors.ImageSharp.Image.Load<SixLabors.ImageSharp.PixelFormats.L8>(LandscapeImages.Encode([left, right], "B/Grass"));
        Assert.Equal(34, alpha[0, 1].PackedValue);
        next[2]++;
        Assert.Throws<SelectionError>(() => LandscapeImages.Encode([left, right], "A/Grass"));
        Assert.Throws<SelectionError>(() => LandscapeImages.Encode([left, left], null));
    }

    [Theory]
    [InlineData("UE5_8", true)]
    [InlineData("UE6_0", false)]
    public async Task LandscapeWorld(string version, bool independent)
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

            var map = (await Check("search", "Landscape.umap")).EnumerateArray().Single();
            var objects = (await Check("inspect", map.GetProperty("id").GetString()!)).EnumerateArray().ToArray();
            string Id(string type) => objects.Single(o => o.GetProperty("type").GetString() == type).GetProperty("id").GetString()!;
            if (version == "UE5_8")
            {
                var landscape = await Check("inspect", Id("Landscape"));
                var fields = (await Check("inspect", Id("LandscapeComponent"))).EnumerateArray()
                    .Where(row => row.GetProperty("type").GetString() == "StructProperty")
                    .ToDictionary(row => row.GetProperty("name").GetString()!, row => row.GetProperty("value"));
                Assert.Contains(landscape.EnumerateArray(), row => row.GetProperty("name").GetString() == "LandscapeGuid"
                    && row.GetProperty("value").GetProperty("guid").GetString() == "51000001520000025300000354000004");
                Assert.Equal("D932DF27470EEBA2A09C6D846F2976DD", fields["MapBuildDataId"].GetProperty("guid").GetString());
                Assert.Equal("[0.015625,0.015625,0,0]", fields["HeightmapScaleBias"].GetProperty("vector").GetRawText());
                Assert.Equal("[0.015625,0.015625,0.0078125,0.0078125]", fields["WeightmapScaleBias"].GetProperty("vector").GetRawText());
                Assert.Equal("[0,0,-124.90625]", fields["CachedLocalBox"].GetProperty("min").GetRawText());
                Assert.Equal("[63,63,124.953125]", fields["CachedLocalBox"].GetProperty("max").GetRawText());
                Assert.True(fields["CachedLocalBox"].GetProperty("isValid").GetBoolean());
            }
            var placement = Assert.Single((await Check("placements", Id("World"))).EnumerateArray());
            Assert.Equal(Id("Landscape"), placement.GetProperty("actor").GetString());
            Assert.Equal(Id("SceneComponent"), placement.GetProperty("root").GetString());
            var transform = placement.GetProperty("transform");
            Assert.Equal("[0,0,0]", transform.GetProperty("translation").GetRawText());
            Assert.Equal("[1,1,1]", transform.GetProperty("scale").GetRawText());
            Assert.Equal(1, transform.GetProperty("rotation")[3].GetSingle());
            var files = (await Check("export", Id("World"), "--format", "usda", "--output", "scene"))[0].GetProperty("artifacts");
            Assert.Equal(2, files.GetArrayLength());
            var scene = File.ReadAllText(files[0].GetProperty("path").GetString()!);
            Assert.Equal(2, scene.Split("@./Landscape.mesh0.usda@").Length);
            var conflict = await Run(independent
                ? ["export", Id("World"), "--format", "usda", "--output", "scene", "--no-daemon"]
                : ["export", Id("World"), "--format", "usda", "--output", "scene"], directory.FullName, config, profile);
            Assert.Equal(4, conflict.Exit);
            Assert.Empty(conflict.Stdout);
            Assert.Equal("output_exists", JsonLine(conflict.Stderr).GetProperty("code").GetString());
            var partial = await Run(independent
                ? ["export", Id("World"), Id("LandscapeComponent"), "--format", "usda", "--output", "scene", "--no-daemon"]
                : ["export", Id("World"), Id("LandscapeComponent"), "--format", "usda", "--output", "scene"], directory.FullName, config, profile);
            Assert.Equal(6, partial.Exit);
            Assert.Equal("partial", JsonLine(partial.Stderr).GetProperty("code").GetString());
            var results = JsonLine(partial.Stdout).GetProperty("items");
            Assert.Equal("output_exists", results[0].GetProperty("code").GetString());
            Assert.True(results[1].GetProperty("written").GetBoolean());
            var geometry = File.ReadAllLines(files[1].GetProperty("path").GetString()!);
            var points = geometry.Single(line => line.Contains("points = "));
            Assert.Equal(4096, points.Count(c => c == '('));
            Assert.Contains("[(0, -0, 45), (1, -0, 58.53125)", points);
            Assert.Contains("(0, -1,", points);
            var indices = geometry.Single(line => line.Contains("faceVertexIndices = "));
            Assert.StartsWith("[0, 65, 1, 0, 64, 65,", indices[indices.IndexOf('[', indices.IndexOf('='))..]);
            Assert.Equal(63 * 63 * 6, indices.Split(',').Length);
            var proxy = (await Check("export", Id("Landscape"), "--format", "usda", "--output", "proxy"))[0];
            var height = (await Check("export", Id("Landscape"), "--format", "heightmap", "--output", "terrain"))[0];
            var png = File.ReadAllBytes(height.GetProperty("path").GetString()!);
            Assert.Equal(16, png[24]);
            Assert.Equal(0, png[25]);
            using var decoded = SixLabors.ImageSharp.Image.Load<SixLabors.ImageSharp.PixelFormats.L16>(png);
            Assert.Equal((64, 64), (decoded.Width, decoded.Height));
            Assert.Equal(38528, decoded[0, 0].PackedValue);
            Assert.Equal(40260, decoded[1, 0].PackedValue);
            var componentHeight = (await Check("export", Id("LandscapeComponent"), "--format", "heightmap", "--output", "terrain"))[0];
            Assert.Equal(png, File.ReadAllBytes(componentHeight.GetProperty("path").GetString()!));
            var missing = await Run(independent
                ? ["export", Id("LandscapeComponent"), "--format", "weightmap", "--output", "terrain", "--no-daemon"]
                : ["export", Id("LandscapeComponent"), "--format", "weightmap", "--output", "terrain"], directory.FullName, config, profile);
            Assert.Equal(5, missing.Exit);
            Assert.Empty(missing.Stdout);
            Assert.Equal("unsupported", JsonLine(missing.Stderr).GetProperty("code").GetString());
            var standalone = File.ReadAllLines(proxy.GetProperty("path").GetString()!);
            Assert.Contains(points, standalone);
            Assert.Contains(indices, standalone);

            // Change only decoded objects in a private provider. Both public maps have identity roots.
            var versions = new VersionContainer(Enum.Parse<EGame>("GAME_" + version));
            using var provider = new DefaultFileProvider(root, SearchOption.TopDirectoryOnly, versions);
            provider.Initialize();
            provider.Mount();
            var package = provider.LoadPackage(provider.Files.Keys.Single(p => p.EndsWith("/Landscape.umap")));
            int Slot(string type) => Array.FindIndex(objects, o => o.GetProperty("type").GetString() == type);
            var world = Assert.IsType<UWorld>(package.GetExport(Slot("World")));
            var actor = Assert.IsType<ALandscape>(package.GetExport(Slot("Landscape")));
            var component = Assert.IsType<USceneComponent>(package.GetExport(Slot("SceneComponent")));
            component.RelativeLocation = new(12, 34, 56);
            component.RelativeScale3D = new(2, 3, 4);
            component.RelativeRotation = new(0, 90, 0);
            var output = Path.Combine(directory.FullName, "synthetic");
            var path = Path.Combine(output, "Map.usda");
            void Write() => SceneExport.Write(world, Id("World"), new ObjectDependency(null!, null!),
                new LocalProfile(root.FullName, version, versions, null, null), path, output, false, [], default);
            Write();
            var transformed = File.ReadAllText(path);
            Assert.Contains("(12, -34, 56)", transformed);
            Assert.Contains("(2, 3, 4)", transformed);
            Assert.Contains("-0.707", transformed);
            Assert.Contains(points, File.ReadLines(Path.Combine(output, "Map.mesh0.usda")));
            var level = SceneLevel.Select(world, Id("World"), null, new ObjectDependency(null!, null!));
            var parent = new ResourceId(ResourceId.Parse(Id("World")).Version, "Fixture/Parent.umap", true, 0);
            foreach (var instance in new[] { 1, 2 })
            {
                var link = parent.Object(instance).ToString();
                var offset = CUE4Parse.UE4.Objects.Core.Math.FTransform.Identity;
                offset.Translation = new(100 * instance, 0, 0);
                var selected = level with { LinkSlot = instance, TransformToParent = offset };
                var row = Assert.Single(ScenePlacements.Enumerate(selected, parent.ToString(), link, default));
                Assert.Equal(link, row.StreamingLevel);
                Assert.Equal(Id("Landscape"), row.Actor);
                // Local (1,0,0) scales to (2,0,0), then yaw turns it towards +Y in UE.
                static System.Numerics.Vector3 Apply(PlacementTransform value, System.Numerics.Vector3 point)
                {
                    var rotation = value.Rotation;
                    return System.Numerics.Vector3.Transform(point * new System.Numerics.Vector3(value.Scale),
                        new System.Numerics.Quaternion(rotation[0], rotation[1], rotation[2], rotation[3])) +
                        new System.Numerics.Vector3(value.Translation);
                }
                var actual = Apply(row.LevelTransform!, Apply(row.Transform!, System.Numerics.Vector3.UnitX));
                Assert.Equal(100 * instance + 12f, actual.X, 4);
                Assert.Equal(36f, actual.Y, 4);
                Assert.Equal(56f, actual.Z, 4);
            }
            actor.LandscapeComponents[0] = new FPackageIndex(package, package.ExportMapLength + 1);
            Assert.Equal("not_found", Assert.Throws<SelectionError>(Write).Message);
            Assert.Equal(transformed, File.ReadAllText(path));
        }
        finally
        {
            if (!independent && OperatingSystem.IsWindows()) await Run(["daemon", "stop"], config: config);
            directory.Delete(true);
        }
    }
}
