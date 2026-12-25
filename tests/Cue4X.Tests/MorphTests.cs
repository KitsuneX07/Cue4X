using Cue4X.Core;
using CUE4Parse.FileProvider;
using CUE4Parse.UE4.Assets.Exports.SkeletalMesh;
using CUE4Parse.UE4.Assets.Exports.Animation;
using System.Text;
using System.Text.Json;
using CUE4Parse.UE4.Versions;
using Xunit;

namespace Cue4X.Tests;

public sealed class MorphTests(CliHost host) : CliTestBase(host)
{
    [Theory]
    [InlineData("UE5_8", true)]
    [InlineData("UE6_0", false)]
    public async Task MorphExport(string version, bool independent)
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
            var game = Enum.Parse<EGame>("GAME_" + version);
            using var mount = GameMount.Open(new LocalProfile(root.FullName, game.ToString(), new VersionContainer(game), null, null));
            var entry = new ResourceIndex(mount).Entries.Single(e => e.File.Name == "SK_Fixture.uasset");
            var mesh = mount.Provider.LoadPackage(entry.File).GetExports().OfType<USkeletalMesh>().Single();
            var target = Assert.Single(mesh.MorphTargets).Load<UMorphTarget>()!;
            Assert.Empty(Assert.Single(target.MorphLODModels).Vertices);
            mesh.PopulateMorphTargetVerticesData();
            var deltas = target.MorphLODModels[0].Vertices;
            Assert.Equal(2, deltas.Length);
            var asset = (await Check("search", "SK_Fixture.uasset")).EnumerateArray().Single();
            var obj = (await Check("inspect", asset.GetProperty("id").GetString()!)).EnumerateArray()
                .Single(item => item.GetProperty("type").GetString() == "SkeletalMesh");
            var id = obj.GetProperty("id").GetString()!;
            foreach (var format in new[] { "usda", "glb", "psk", "uemodel" })
            {
                var item = (await Check("export", id, "--format", format, "--morph-targets", "--lod", "0",
                    "--output", "out"))[0];
                var path = item.GetProperty("path").GetString()!;
                ReadMorph(File.ReadAllBytes(path), format);
            }
            var plain = (await Check("export", id, "--format", "usda", "--output", "plain"))[0];
            Assert.DoesNotContain("BlendShape", File.ReadAllText(plain.GetProperty("path").GetString()!));
            foreach (var (format, exit, code) in new[] { ("pskx", 2, "invalid_argument"), ("usda", 3, "not_found") })
            {
                string[] args = ["export", id, "--format", format, "--morph-targets", "--lod", "9", "--output", "bad"];
                var result = await Run(independent ? [.. args, "--no-daemon"] : args, directory.FullName, config, profile);
                Assert.Equal(exit, result.Exit);
                Assert.Empty(result.Stdout);
                Assert.Equal(code, JsonLine(result.Stderr).GetProperty("code").GetString());
            }
            target.MorphLODModels[0].Vertices = [];
            mesh.LODModels![0].MorphTargetVertexInfoBuffers = null;
            Assert.Equal("unsupported", Assert.Throws<SelectionError>(() => MeshExport.Write(id, mesh,
                mount.Provider.Versions.Platform, "usda", null, CUE4Parse_Conversion.Options.ESocketFormat.None,
                null, true, Path.Combine(directory.FullName, "empty.usda"), directory.FullName, root.FullName,
                false, [], default)).Code);
        }
        finally
        {
            if (!independent && OperatingSystem.IsWindows()) await Run(["daemon", "stop"], config: config);
            directory.Delete(true);
        }
    }

    private static void ReadMorph(byte[] data, string format)
    {
        const string name = "Morph_Fixture";
        if (format == "usda")
        {
            var text = Encoding.UTF8.GetString(data);
            Assert.Contains("def BlendShape " + (char)34 + name + (char)34, text);
            Assert.Contains("pointIndices = [0, 1]", text);
            Assert.Contains("offsets = [(0, -0, 12.499999), (2.4999998, 1.2519999, 4.9999995)]", text);
            Assert.Contains("normalOffsets = [(-0.0703125, 0.051757812, -0.0063476562)", text);
            return;
        }

        using var reader = new BinaryReader(new MemoryStream(data));
        void Vector(float x, float y, float z)
        {
            foreach (var value in new[] { x, y, z }) Assert.Equal(value, reader.ReadSingle(), 5);
        }
        if (format == "glb")
        {
            reader.BaseStream.Position = 12;
            var size = reader.ReadInt32();
            reader.ReadInt32();
            using var json = JsonDocument.Parse(reader.ReadBytes(size));
            var root = json.RootElement;
            var mesh = root.GetProperty("meshes")[0];
            Assert.Equal(name, mesh.GetProperty("extras").GetProperty("targetNames")[0].GetString());
            var target = mesh.GetProperty("primitives")[0].GetProperty("targets")[0];
            void Channel(string channel)
            {
                var accessor = root.GetProperty("accessors")[target.GetProperty(channel).GetInt32()];
                Assert.Equal(3, accessor.GetProperty("count").GetInt32());
                var view = root.GetProperty("bufferViews")[accessor.GetProperty("bufferView").GetInt32()];
                reader.BaseStream.Position = 28 + size + view.GetProperty("byteOffset").GetInt32();
            }
            Channel("POSITION");
            Vector(0, .125f, 0);
            Vector(.025f, .05f, -.01252f);
            Vector(0, 0, 0);
            Channel("NORMAL");
            Vector(-.0703125f, -.00634765625f, -.0517578125f);
            return;
        }

        var actor = format == "psk";
        var start = data.AsSpan().IndexOf(actor ? "MRPHINFO"u8 : "MORPHTARGETS"u8);
        Assert.True(start >= 0);
        reader.BaseStream.Position = start + (actor ? 32 : 24);
        Assert.Equal(name, Encoding.ASCII.GetString(reader.ReadBytes(actor ? 64 : 13)).TrimEnd((char)0));
        Assert.Equal(2, reader.ReadInt32());
        if (actor) Assert.Equal("MRPHDATA", Encoding.ASCII.GetString(reader.ReadBytes(32), 0, 8));
        for (var index = 0; index < 2; index++)
        {
            if (index == 0) Vector(0, 0, 12.5f);
            else Vector(2.5f, -1.252f, 5);
            Vector(-.0703125f, -.0517578125f, -.00634765625f);
            Assert.Equal(index, reader.ReadInt32());
        }
    }
}
