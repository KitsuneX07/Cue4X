using System.Text.Json;
using Xunit;

namespace Cue4X.Tests;

public sealed class SceneExportTests(CliHost host) : CliTestBase(host)
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ExportSpline(bool independent)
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
        async Task<string> ObjectId(string name, int slot = 0)
        {
            var package = (await Check(0, null, "search", name))[0].GetProperty("id").GetString()!;
            return (await Check(0, null, "inspect", package))[slot].GetProperty("id").GetString()!;
        }

        try
        {
            File.WriteAllText(profile, """{"game":"GAME_UE4_27","root":"data"}""");
            void Mount(string file) => File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "meshes", file),
                Path.Combine(root.FullName, file));
            Mount("Bend.pak");
            var component = await ObjectId("Bend", 3);
            string[] options = ["--format", "usda", "--output", "curves"];
            await Check(3, "not_found", ["export", component, ..options]);
            Mount("Tile.pak");
            component = await ObjectId("Bend", 3);
            var result = (await Check(0, null, ["export", component, ..options]))[0];
            var data = File.ReadAllText(result.GetProperty("path").GetString()!);
            Assert.Contains("(100, -0, 100)", data);
            Assert.Contains("faceVertexIndices = [0, 1, 2]", data);
            Assert.Contains("Section_0", data);
            static float[] EndDirection(string data, string attribute) =>
                data.Split(attribute + " = [")[1].Split('(')[2].Split(')')[0].Split(',')
                    .Select(value => float.Parse(value, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
            var tangent = EndDirection(data, "primvars:tangents");
            var normal = EndDirection(data, "normals");
            Assert.InRange(tangent[0], 0.69f, 0.72f);
            Assert.InRange(tangent[2], 0.69f, 0.72f);
            Assert.InRange(normal[0], -0.72f, -0.69f);
            Assert.InRange(normal[2], 0.69f, 0.72f);
            await Check(2, "invalid_argument", ["export", component, ..options, "--nanite", "only"]);
            var levels = (await Check(0, null, ["export", component, ..options, "--lod", "all"]))[0]
                .GetProperty("artifacts");
            Assert.Equal(2, levels.GetArrayLength());
            Assert.Contains("(50, -0, 37.5)", File.ReadAllText(levels[1].GetProperty("path").GetString()!));
            var world = await ObjectId("Bend");
            var scene = (await Check(0, null, ["export", world, ..options]))[0].GetProperty("artifacts");
            Assert.Equal(3, scene.GetArrayLength());
            string Read(int i) => File.ReadAllText(scene[i].GetProperty("path").GetString()!);
            Assert.Contains("(30, -20, 0)", Read(0));
            Assert.Contains("(50, -20, 0)", Read(0));
            Assert.Contains("(100, -0, 100)", Read(1));
            Assert.Contains("(50, -0, 37.5)", Read(2));
        }
        finally
        {
            directory.Delete(true);
        }
    }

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
            // The imported mesh is absent. Actor placement must still be readable.
            var positions = await Check(0, null, "placements", missing);
            Assert.Equal(2, positions.GetArrayLength());
            Assert.Equal(missing, positions[0].GetProperty("id").GetString());
            Assert.EndsWith("#2", positions[0].GetProperty("actor").GetString());
            Assert.EndsWith("#3", positions[0].GetProperty("root").GetString());
            Assert.Equal(4, positions[1].GetProperty("actorSlot").GetInt32());
            Assert.Equal(5, positions[1].GetProperty("rootSlot").GetInt32());
            Assert.Equal("[30,20,0]", positions[0].GetProperty("transform").GetProperty("translation").GetRawText());
            Assert.Equal("[50,20,0]", positions[1].GetProperty("transform").GetProperty("translation").GetRawText());
            await Check(3, "not_found", "export", missing, "--format", "usda", "--output", "missing");
            Assert.False(Directory.Exists(Path.Combine(directory.FullName, "missing")));
            Mount("Tile.pak");
            var stageId = (await Check(0, null, "search", "Stage"))[0].GetProperty("id").GetString()!;
            var slots = await Check(0, null, "inspect", stageId);
            var world = slots[0].GetProperty("id").GetString()!;
            var component = slots
                .EnumerateArray().First(row => row.GetProperty("type").GetString() == "StaticMeshComponent")
                .GetProperty("id").GetString()!;
            JsonElement Location(JsonElement rows) =>
                rows.EnumerateArray().Single(row => row.GetProperty("name").GetString() == "RelativeLocation");
            var location = Location(await Check(0, null, "inspect", component));
            var at = location.GetProperty("at").GetString()!;
            Assert.Equal("StructProperty", location.GetProperty("type").GetString());
            var value = location.GetProperty("value");
            Assert.Equal("[30,20,0]", value.GetProperty("vector").GetRawText());
            var selected = await Run(independent ? ["inspect", component, "--at", at, "--no-daemon"]
                : ["inspect", component, "--at", at], directory.FullName, config, profile);
            Assert.Equal(0, selected.Exit);
            Assert.Empty(selected.Stderr);
            Assert.True(JsonElement.DeepEquals(value, JsonLine(selected.Stdout).GetProperty("selected").GetProperty("value")));
            await Check(3, "not_found", "inspect", component, "--at", at + "/0");
            var ids = Path.Combine(directory.FullName, "ids.txt");
            File.WriteAllText(ids, component);
            var batch = (await Check(0, null, "inspect", "--ids-file", ids))[0].GetProperty("result");
            Assert.True(JsonElement.DeepEquals(value, Location(batch.GetProperty("items")).GetProperty("value")));
            var json = (await Check(0, null, "export", component, "--format", "json", "--output", "json"))[0];
            using var document = JsonDocument.Parse(File.ReadAllBytes(json.GetProperty("path").GetString()!));
            var properties = document.RootElement.GetProperty("objects")[0].GetProperty("properties");
            Assert.True(JsonElement.DeepEquals(value, Location(properties).GetProperty("value")));
            Assert.Empty((await Check(6, "partial", "search", "Stage", "--scan", "properties",
                "--property", "RelativeLocation", "--value", "30")).EnumerateArray());
            await Check(4, "stale_id", "placements", missing);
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

            await Check(3, "not_found", ["export", world, ..options, "--materials", "--overwrite"]);
            Assert.Equal(scene, File.ReadAllText(path));
            Mount("Painted.pak");
            Mount("Preview.pak");
            Mount("Bound.pak");
            foreach (var file in Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "Fixtures", "materials"), "*.pak"))
                File.Copy(file, Path.Combine(root.FullName, Path.GetFileName(file)));
            var gallery = await ObjectId("Gallery");
            var preview = await ObjectId("Preview_C");
            var overridden = await ObjectId("Overridden");
            string[] bound = ["--format", "usda", "--materials", "--output", "bound"];
            await Check(5, "unsupported", ["export", overridden, ..bound]);
            Assert.False(Directory.Exists(Path.Combine(directory.FullName, "bound")));
            var painted = await ObjectId("Painted");
            var paintedClass = await ObjectId("Painted_C");
            var scenes = await Check(0, null, ["export", gallery, preview, painted, paintedClass, ..bound]);
            var dependencies = new HashSet<string>();
            foreach (var item in scenes.EnumerateArray().Take(2))
            {
                var files = item.GetProperty("artifacts").EnumerateArray().ToArray();
                Assert.Equal(4, files.Length);
                string FileFor(string role) => files.Single(file => file.GetProperty("role").GetString() == role)
                    .GetProperty("path").GetString()!;
                var primary = File.ReadAllText(FileFor("primary"));
                var mesh = FileFor("mesh");
                var layer = FileFor("material");
                var png = FileFor("texture");
                var isWorld = item.GetProperty("id").GetString() == gallery;
                Assert.Equal(isWorld ? 2 : 1, primary.Split("@./" + Path.GetFileName(mesh) + "@").Length - 1);
                Assert.Contains(isWorld ? "(50, -20, 0)" : "(20, -20, 0)", primary);
                var geometry = File.ReadAllText(mesh);
                Assert.Contains("unrealMaterialIndex = 0", geometry);
                Assert.Contains("/Materials/Slot_0>", geometry);
                Assert.DoesNotContain("/Materials/Slot_1>", geometry);
                Assert.Contains("@" + Path.GetFileName(layer) + "@", geometry);
                Assert.Contains("@" + Path.GetFileName(png) + "@", File.ReadAllText(layer));
                Assert.Equal(new byte[] { 137, 80, 78, 71 }, File.ReadAllBytes(png)[..4]);
                dependencies.Add(layer);
                dependencies.Add(png);
            }
            Assert.Equal(2, dependencies.Count);
            Assert.Equal(12, Directory.GetFiles(Path.Combine(directory.FullName, "bound")).Length);
            var layers = new HashSet<string>();
            foreach (var item in scenes.EnumerateArray().Skip(2))
            {
                var files = item.GetProperty("artifacts").EnumerateArray().ToArray();
                string[] Paths(string role) => files.Where(file => file.GetProperty("role").GetString() == role)
                    .Select(file => file.GetProperty("path").GetString()!).ToArray();
                var stage = File.ReadAllText(Assert.Single(Paths("primary")));
                var image = Assert.Single(Paths("texture"));
                Assert.Contains(image, dependencies);
                var worldScene = item.GetProperty("id").GetString() == painted;
                var meshes = Paths("mesh");
                Assert.Equal(worldScene ? 2 : 1, meshes.Length);
                Assert.Equal(meshes.Length, Paths("material").Length);
                for (var i = 0; i < meshes.Length; i++)
                {
                    Assert.Contains("@./" + Path.GetFileName(meshes[i]) + "@", stage);
                    var geometry = File.ReadAllText(meshes[i]);
                    Assert.Contains("/Materials/Slot_0>", geometry);
                    var layer = Assert.Single(Paths("material"), path => geometry.Contains("@" + Path.GetFileName(path) + "@"));
                    var fallback = worldScene && i == 0;
                    Assert.Equal(fallback, dependencies.Contains(layer));
                    var previewLayer = File.ReadAllText(layer);
                    Assert.Contains("inputs:opacity = " + (fallback ? "0.75" : "0.25"), previewLayer);
                    Assert.Contains("@" + Path.GetFileName(image) + "@", previewLayer);
                    layers.Add(layer);
                }
            }
            Assert.Equal(2, layers.Count);
            var galleryPath = scenes[0].GetProperty("path").GetString()!;
            File.Delete(galleryPath);
            await Check(4, "output_exists", ["export", gallery, ..bound]);
            Assert.False(File.Exists(galleryPath));
        }
        finally { directory.Delete(true); }
    }
}
