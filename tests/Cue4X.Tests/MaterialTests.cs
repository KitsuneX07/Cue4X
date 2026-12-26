using CUE4Parse.UE4.Assets;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Exports.StaticMesh;
using CUE4Parse.UE4.Assets.Exports.SkeletalMesh;
using CUE4Parse.UE4.Objects.UObject;
using CUE4Parse.UE4.Versions;
using Cue4X.Core;
using CUE4Parse.UE4.Assets.Exports.Material.Parameters;
using CUE4Parse.UE4.Assets.Objects;
using System.Text.Json;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Xunit;

namespace Cue4X.Tests;

public sealed class MaterialTests(CliHost host) : CliTestBase(host)
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task BoundMesh(bool independent)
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
        try
        {
            File.WriteAllText(profile, """{"game":"GAME_UE4_27","root":"data"}""");
            foreach (var file in Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "Fixtures", "materials"), "*.pak"))
                File.Copy(file, Path.Combine(root.FullName, Path.GetFileName(file)));
            File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "meshes", "Bound.pak"),
                Path.Combine(root.FullName, "Bound.pak"));
            var package = (await Check(0, null, "search", "Bound.uasset"))[0].GetProperty("id").GetString()!;
            var mesh = (await Check(0, null, "inspect", package))[0].GetProperty("id").GetString()!;
            var otherPackage = (await Check(0, null, "search", "Similar.uasset"))[0].GetProperty("id").GetString()!;
            var similar = (await Check(0, null, "inspect", otherPackage))[0].GetProperty("id").GetString()!;
            var result = await Check(0, null, "export", mesh, similar, "--format", "usda", "--materials", "--lod", "all", "--output", "bound");
            var files = result[0].GetProperty("artifacts").EnumerateArray().ToArray();
            Assert.Equal(4, files.Length);
            string PathFor(string role) => files.Single(item => item.GetProperty("role").GetString() == role).GetProperty("path").GetString()!;
            var layer = PathFor("material");
            var image = PathFor("texture");
            Assert.Contains("@" + Path.GetFileName(image) + "@", File.ReadAllText(layer));
            using var png = Image.Load<Rgba32>(image);
            Assert.Equal(1, png.Width);
            for (var i = 0; i < 2; i++)
            {
                var text = File.ReadAllText(PathFor(i == 0 ? "primary" : "lod"));
                Assert.Contains($"unrealMaterialIndex = {i}", text);
                Assert.Contains($"/Materials/Slot_{i}>", text);
                Assert.Contains("@" + Path.GetFileName(layer) + "@", text);
                Assert.DoesNotContain("def Material \"Child\"", text);
            }
            var other = result[1].GetProperty("artifacts").EnumerateArray().ToArray();
            Assert.Equal(5, other.Length);
            Assert.Equal(image, other.Single(item => item.GetProperty("role").GetString() == "texture").GetProperty("path").GetString());
            var layers = other.Where(item => item.GetProperty("role").GetString() == "material")
                .Select(item => item.GetProperty("path").GetString()!).ToArray();
            Assert.Contains(layer, layers);
            var twin = Assert.Single(layers, file => file != layer);
            var second = File.ReadAllText(other.Single(item => item.GetProperty("role").GetString() == "lod").GetProperty("path").GetString()!);
            Assert.Contains("@" + Path.GetFileName(twin) + "@", second);
            Assert.Contains("/Materials/Slot_1>", second);
            foreach (var item in files.Concat(other))
            {
                Assert.Equal(item.GetProperty("bytes").GetInt64(), new FileInfo(item.GetProperty("path").GetString()!).Length);
            }
        }
        finally
        {
            if (!independent && OperatingSystem.IsWindows()) await Run(["daemon", "stop"], config: config);
            directory.Delete(true);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MaterialParameters(bool independent)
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
        async Task<string> ObjectId(string name, int slot)
        {
            var package = (await Check(0, null, "search", name))[0].GetProperty("id").GetString()!;
            return (await Check(0, null, "inspect", package))[slot].GetProperty("id").GetString()!;
        }

        Assert.Contains("material-png", await Success("help", "export"));
        Assert.Contains("material-png", JsonLine(await Success("schema", "export")).GetProperty("conversions")
            .EnumerateArray().Select(item => item.GetString()));
        try
        {
            File.WriteAllText(profile, """{"game":"GAME_UE4_27","root":"data"}""");
            foreach (var file in Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "Fixtures", "materials"), "*.pak"))
                File.Copy(file, Path.Combine(root.FullName, Path.GetFileName(file)));
            var child = await ObjectId("Instances", 1);
            var parent = await ObjectId("Instances", 0);
            var swatch = await ObjectId("Swatch", 0);
            string[] options = ["--format", "material-png", "--output", "out"];
            var items = await Check(0, null, ["export", child, parent, ..options]);
            var artifacts = items[0].GetProperty("artifacts");
            Assert.Equal(2, artifacts.GetArrayLength());
            var path = artifacts[1].GetProperty("path").GetString()!;
            Assert.Equal(path, items[1].GetProperty("artifacts")[1].GetProperty("path").GetString());
            using var image = Image.Load<Rgba32>(path);
            Assert.Equal(new Rgba32(81, 2, 3, 255), image[0, 0]);
            var json = JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(artifacts[0].GetProperty("path").GetString()!));
            var values = json.GetProperty("parameters").EnumerateArray().ToDictionary(p => p.GetProperty("name").GetString()!);
            Assert.Equal(.125, values["Tint"].GetProperty("value")[3].GetDouble());
            Assert.Equal(.75, values["Opacity"].GetProperty("value").GetDouble());
            Assert.Equal(.5, values["Roughness"].GetProperty("value").GetDouble());
            Assert.Equal(parent, values["Roughness"].GetProperty("source").GetString());
            foreach (var key in new[] { "Mask", "Alpha" })
            {
                Assert.Equal(swatch, values[key].GetProperty("value").GetString());
                Assert.Equal(Path.GetFileName(path), values[key].GetProperty("file").GetString());
            }
            await Check(4, "output_exists", ["export", child, ..options]);
            await Check(0, null, ["export", child, "--overwrite", ..options]);
            string[] usd = ["--format", "usda", "--output", "usd"];
            var previews = await Check(0, null, ["export", child, parent, ..usd]);
            var outputs = previews[0].GetProperty("artifacts");
            Assert.Equal(2, outputs.GetArrayLength());
            var png = outputs[1].GetProperty("path").GetString()!;
            Assert.Equal(png, previews[1].GetProperty("artifacts")[1].GetProperty("path").GetString());
            Assert.Equal(File.ReadAllBytes(path), File.ReadAllBytes(png));
            var stage = File.ReadAllText(outputs[0].GetProperty("path").GetString()!);
            Assert.StartsWith("#usda 1.0", stage);
            Assert.Contains("def Material \"Child\"", stage);
            Assert.Contains("outputs:surface.connect = </Child/PBRShader.outputs:surface>", stage);
            Assert.Contains("info:id = \"UsdPreviewSurface\"", stage);
            Assert.Contains("inputs:roughness = 0.5", stage);
            Assert.Contains("inputs:opacity = 0.75", stage);
            Assert.Equal(2, stage.Split($"@{Path.GetFileName(png)}@").Length - 1);
            Assert.DoesNotContain("UsdUVTexture", stage);
            await Check(4, "output_exists", ["export", child, ..usd]);
            var broken = await ObjectId("Instances", 2);
            var cycle = await ObjectId("Instances", 3);
            await Check(6, "partial", ["export", cycle, child, "--overwrite", ..usd]);
            var failed = await Check(6, "partial", ["export", broken, cycle, swatch, child, "--overwrite", ..options]);
            Assert.All(failed.EnumerateArray().Take(3), item => Assert.False(item.GetProperty("written").GetBoolean()));
            Assert.Equal("not_found", failed[0].GetProperty("code").GetString());
            Assert.Equal("decode_failed", failed[1].GetProperty("code").GetString());
            Assert.Equal("unsupported", failed[2].GetProperty("code").GetString());
            Assert.True(failed[3].GetProperty("written").GetBoolean());
            var result = await Check(0, null, "export", child, "--format", "material", "--output", "params");
            Assert.Single(result[0].GetProperty("artifacts").EnumerateArray());
            Assert.Empty(Directory.GetFiles(Path.Combine(directory.FullName, "params"), "*.png"));
            File.WriteAllLines(Path.Combine(directory.FullName, "ids.txt"), [child, child, broken]);
            var batch = await Check(6, "partial", "export", "--ids-file", "ids.txt", "--format", "material-png", "--output", "batch");
            Assert.True(batch[0].GetProperty("written").GetBoolean());
            Assert.Equal("invalid_argument", batch[1].GetProperty("code").GetString());
            Assert.Equal("not_found", batch[2].GetProperty("code").GetString());
            if (independent)
            {
                File.Delete(Path.Combine(root.FullName, "Swatch.pak"));
                var refreshed = await ObjectId("Instances", 1);
                await Check(3, "not_found", "export", refreshed, "--format", "material", "--output", "missing");
                File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "materials", "duplicate", "Swatch.pak"),
                    Path.Combine(root.FullName, "Swatch.pak"));
                var duplicate = await ObjectId("Instances", 1);
                await Check(4, "ambiguous_source", "export", duplicate, "--format", "material-png", "--output", "duplicate");
            }
        }
        finally
        {
            if (!independent && OperatingSystem.IsWindows()) await Run(["daemon", "stop"], config: config);
            directory.Delete(true);
        }
    }

    [Fact]
    public void StaticSwitchOverrideFlagControlsPrecedence()
    {
        var child = new FStaticSwitchParameter(new FStructFallback()) { Value = true, bOverride = false };
        var parent = new FStaticSwitchParameter(new FStructFallback()) { Value = false, bOverride = true };
        Assert.Empty(MaterialExport.Overrides([child]));
        Assert.Same(parent, Assert.Single(MaterialExport.Overrides([parent])));
        child.bOverride = true;
        Assert.Same(child, Assert.Single(MaterialExport.Overrides([child])));
    }

    [Theory]
    [InlineData("UE5_8", true)]
    [InlineData("UE6_0", false)]
    public async Task IoStoreMaterial(string version, bool independent)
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
        async Task<string> ObjectId(string name, int slot)
        {
            var package = (await Check(0, null, "search", name))[0].GetProperty("id").GetString()!;
            return (await Check(0, null, "inspect", package))[slot].GetProperty("id").GetString()!;
        }

        try
        {
            File.WriteAllText(profile, $$"""{"game":"GAME_{{version}}","root":"data"}""");
            var tagged = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,
                "../../../../../external/CUE4Parse/CUE4Parse.Tests/Fixtures", version, "IoStore", "Tagged"));
            foreach (var file in Directory.GetFiles(tagged, "global.u*").Concat(
                Directory.GetFiles(Path.Combine(tagged, "Uncompressed"), "*.u*")))
                File.Copy(file, Path.Combine(root.FullName, Path.GetFileName(file)));

            async Task<string> Model(string name, string type)
            {
                var package = (await Check(0, null, "search", name))[0].GetProperty("id").GetString()!;
                return (await Check(0, null, "inspect", package)).EnumerateArray()
                    .Single(row => row.GetProperty("type").GetString() == type).GetProperty("id").GetString()!;
            }
            var mesh = await Model("/SM_Fixture.uasset", "StaticMesh");
            var rig = await Model("/SK_Fixture.uasset", "SkeletalMesh");
            foreach (var model in new[] { mesh, rig })
                await Check(3, "not_found", "export", model, "--format", "usda", "--materials", "--lod", "0", "--output", "missing");
            await Check(5, "unsupported", "export", mesh, "--format", "glb", "--materials", "--output", "bad");
            var child = await ObjectId("MI_Fixture.uasset", 0);
            var parent = await ObjectId("/M_Fixture.uasset", 0);
            var texture = await ObjectId("T_BC3.uasset", 0);
            // The cooked meshes have unresolved slots. Supply a local export reference in memory.
            var game = Enum.Parse<EGame>("GAME_" + version);
            var local = new LocalProfile(root.FullName, game.ToString(), new VersionContainer(game), null, null);
            using var mount = GameMount.Open(local);
            var index = new ResourceIndex(mount);
            var package = mount.Provider.LoadPackage(index.Resolve(child).File);
            var pointer = new FPackageIndex(package, 1);
            var triangle = mount.Provider.LoadPackage(index.Resolve(mesh).File).GetExports().OfType<UStaticMesh>().Single();
            var skeleton = mount.Provider.LoadPackage(index.Resolve(rig).File).GetExports().OfType<USkeletalMesh>().Single();
            foreach (var slot in triangle.StaticMaterials) slot.MaterialInterface = pointer;
            foreach (var slot in skeleton.SkeletalMaterials) slot.MaterialInterface = pointer;
            foreach (var model in new UObject[] { triangle, skeleton })
            {
                var folder = directory.CreateSubdirectory(model.Name).FullName;
                var path = Path.Combine(folder, "model.usda");
                Artifact Write() => MeshExport.Write(child, model, local.Versions.Platform, "usda", "0",
                    CUE4Parse_Conversion.Options.ESocketFormat.None, null, false, path, folder, root.FullName,
                    false, [], default, new MaterialExport(mount, index, local, folder, false, [], default, true));
                var receipt = Write();
                Assert.True(receipt.Written, receipt.Code);
                var members = receipt.Artifacts!;
                Assert.Equal(3, members.Length);
                Assert.All(members, member => Assert.Equal(member.Bytes, new FileInfo(member.Path).Length));
                var stageText = File.ReadAllText(receipt.Path!);
                Assert.Contains("material:binding", stageText);
                foreach (var match in System.Text.RegularExpressions.Regex.Matches(stageText, @"unrealMaterialIndex = (\d+)"))
                {
                    var slot = ((System.Text.RegularExpressions.Match)match).Groups[1].Value;
                    Assert.Contains("/Materials/Slot_" + slot + ">", stageText);
                }
                Assert.Contains("/Materials/Slot_1>", stageText);
                var layerFile = members.Single(item => item.Role == "material").Path;
                Assert.Contains("@" + Path.GetFileName(layerFile) + "@", stageText);
                var image = members.Single(item => item.Role == "texture").Path;
                Assert.Contains("@" + Path.GetFileName(image) + "@", File.ReadAllText(layerFile));
                using var decoded = Image.Load<Rgba32>(image);
                Assert.True(decoded.Width > 0);
                Assert.Equal("output_exists", Write().Code);
            }
            var stages = await Check(0, null, "export", child, parent, "--format", "usda", "--output", "usd");
            var preview = stages[0].GetProperty("artifacts");
            Assert.Equal(2, preview.GetArrayLength());
            Assert.All(preview.EnumerateArray(), file =>
                Assert.Equal(file.GetProperty("bytes").GetInt64(), new FileInfo(file.GetProperty("path").GetString()!).Length));
            var layer = File.ReadAllText(preview[0].GetProperty("path").GetString()!);
            Assert.Contains("def Material \"MI_Fixture\"", layer);
            Assert.Contains("FixtureRoughness", layer);
            Assert.Contains("0.8125", layer);
            Assert.Contains("FixtureTexture", layer);
            Assert.Contains($"@{Path.GetFileName(preview[1].GetProperty("path").GetString())}@", layer);
            Assert.Contains("def Material \"M_Fixture\"", File.ReadAllText(stages[1].GetProperty("path").GetString()!));
            foreach (var format in new[] { "material", "material-png" })
            {
                var item = (await Check(0, null, "export", child, "--format", format, "--output", format))[0];
                var files = item.GetProperty("artifacts");
                Assert.Equal(format == "material" ? 1 : 2, files.GetArrayLength());
                foreach (var file in files.EnumerateArray())
                    Assert.Equal(file.GetProperty("bytes").GetInt64(), new FileInfo(file.GetProperty("path").GetString()!).Length);
                var json = JsonSerializer.Deserialize<JsonElement>(File.ReadAllBytes(item.GetProperty("path").GetString()!));
                Assert.Equal(new[] { child, parent }, json.GetProperty("chain").EnumerateArray().Select(x => x.GetString()));
                var values = json.GetProperty("parameters").EnumerateArray().ToDictionary(x => x.GetProperty("name").GetString()!);
                Assert.All(values.Values, x => Assert.Equal(child, x.GetProperty("source").GetString()));
                Assert.Equal(.8125, values["FixtureRoughness"].GetProperty("value").GetDouble());
                Assert.Equal(new[] { .25, .75, .5, .875 }, values["PrimaryColor"].GetProperty("value").Deserialize<double[]>());
                Assert.True(values["UseAlternateColor"].GetProperty("value").GetBoolean());
                var reference = values["FixtureTexture"];
                Assert.Equal(texture, reference.GetProperty("value").GetString());
                if (format == "material-png")
                {
                    var path = files[1].GetProperty("path").GetString()!;
                    Assert.Equal(Path.GetFileName(path), reference.GetProperty("file").GetString());
                    using var image = Image.Load<Rgba32>(path);
                    Assert.Equal((64, 64), (image.Width, image.Height));
                }
                else Assert.Null(reference.GetProperty("file").GetString());
                await Check(4, "output_exists", "export", child, "--format", format, "--output", format);
            }
        }
        finally
        {
            if (!independent && OperatingSystem.IsWindows()) await Run(["daemon", "stop"], config: config);
            directory.Delete(true);
        }
    }
}
