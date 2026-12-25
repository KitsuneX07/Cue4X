using CUE4Parse.FileProvider;
using CUE4Parse.UE4.Versions;
using CUE4Parse.UE4.Assets.Exports.Animation;
using CUE4Parse_Conversion.Animations;
using System.Text.Json;
using Xunit;

namespace Cue4X.Tests;

public partial class CliTests
{
    [Fact]
    public async Task MotionExportDiscovery()
    {
        var schema = JsonLine(await Success("schema", "export"));
        Assert.Contains("psa", schema.GetProperty("conversions").EnumerateArray().Select(value => value.GetString()));
        Assert.Contains("AnimSequence", schema.GetProperty("description").GetString());
        Assert.Contains("raw or UE-compressed tracks", await Success("help", "export"));
    }

    [Theory]
    [InlineData(true, "Motion", "Bones", "UE4_27")]
    [InlineData(false, "Motion", "Bones", "UE4_27")]
    [InlineData(true, "Packed", "Packed", "UE4_24")]
    [InlineData(false, "Packed", "Packed", "UE4_24")]
    [InlineData(true, "IoStore", "AS_Fixture", "UE5_8")]
    [InlineData(false, "IoStore", "AS_Fixture", "UE5_8")]
    public async Task ExportMotion(bool independent, string fixture, string asset, string version)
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
            File.WriteAllText(profile, $$"""{"game":"GAME_{{version}}","root":"data"}""");
            if (fixture == "IoStore")
            {
                foreach (var file in Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "Fixtures", "IoStore")))
                    File.Copy(file, Path.Combine(root.FullName, Path.GetFileName(file)));
                var id = (await Check(0, null, "search", asset))[0].GetProperty("id").GetString()!;
                var items = await Check(0, null, "inspect", id);
                var clip = items.EnumerateArray().Single(item => item.GetProperty("name").GetString() == asset);
                foreach (var format in new[] { "psa", "ueanim", "usda" })
                    await Check(5, "codec_unavailable", "export", clip.GetProperty("id").GetString()!, "--format", format, "--output", "out");
                return;
            }
            File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "meshes", fixture + ".pak"),
                Path.Combine(root.FullName, fixture + ".pak"));
            if (fixture == "Packed")
            {
                using var provider = new DefaultFileProvider(root, SearchOption.TopDirectoryOnly, new VersionContainer(EGame.GAME_UE4_24));
                provider.Initialize();
                provider.Mount();
                var entry = provider.Files.Keys.Single(path => path.EndsWith("/Packed.uasset"));
                var sequence = Assert.IsType<UAnimSequence>(provider.LoadPackage(entry).GetExport(1));
                Assert.Empty(sequence.RawAnimationData);
                Assert.NotNull(sequence.Skeleton);
                Assert.True(sequence.Skeleton.TryLoad<USkeleton>(out var rig));
                var compressed = Assert.IsType<FUECompressedAnimData>(sequence.CompressedDataStructure);
                Assert.Equal(8, compressed.CompressedTrackOffsets.Length);
                var anim = Assert.Single(rig.ConvertAnims(sequence).Sequences);
                Assert.Equal(3, anim.NumFrames);
                Assert.Equal(3f, anim.FramesPerSecond);
                Assert.Equal(new[] { 100f, 105f, 110f }, anim.Tracks[1].KeyPos.Select(key => key.X));
            }
            var package = (await Check(0, null, "search", asset))[0].GetProperty("id").GetString()!;
            var objects = await Check(0, null, "inspect", package);
            foreach (var format in new[] { "pskx", "uemodel", "psa", "ueanim", "usda" })
            {
                var slot = format is "psa" or "ueanim" or "usda" ? 1 : 0;
                var id = objects[slot].GetProperty("id").GetString()!;
                string[] options = ["--format", format, "--output", "out"];
                if (slot == 0 || format == "usda")
                    await Check(2, "invalid_argument", ["export", id, .. options, "--lod", "all"]);
                var rows = await Check(0, null, ["export", id, .. options]);
                var path = rows[0].GetProperty("path").GetString()!;
                Assert.Equal("." + format, Path.GetExtension(path));
                VerifyMotion(File.ReadAllBytes(path), format, asset, fixture == "Motion" ? "Move" : "Stride");
                if (fixture == "Motion" && format == "usda")
                {
                    var mixed = await Check(6, "partial", ["export", id, objects[2].GetProperty("id").GetString()!, .. options, "--overwrite"]);
                    Assert.Equal(path, mixed[0].GetProperty("path").GetString());
                    Assert.Equal("missing_skeleton", mixed[1].GetProperty("code").GetString());
                }
                await Check(4, "output_exists", ["export", id, .. options]);
                await Check(2, "invalid_argument", ["export", package, .. options]);
                await Check(5, "unsupported", ["export", objects[1 - slot].GetProperty("id").GetString()!, .. options]);
                if (slot == 1 && fixture == "Packed")
                    await Check(5, "decode_failed", ["export", objects[2].GetProperty("id").GetString()!, .. options]);
                if (slot == 1 && fixture == "Motion")
                {
                    await Check(5, "missing_skeleton", ["export", objects[2].GetProperty("id").GetString()!, .. options]);
                    await Check(5, "codec_unavailable", ["export", objects[3].GetProperty("id").GetString()!, .. options]);
                }
            }
        }
        finally { directory.Delete(true); }
    }

    private static void VerifyMotion(byte[] data, string format, string asset, string clip)
    {
        if (format == "usda")
        {
            var stage = System.Text.Encoding.UTF8.GetString(data).Replace("-0", "0");
            Assert.Contains("timeCodesPerSecond = 3", stage);
            Assert.Contains("startTimeCode = 0", stage);
            Assert.Contains("endTimeCode = 2", stage);
            Assert.Contains($"rel skel:animationSource = </{asset}/{clip}>", stage);
            var animation = stage.Split($"def SkelAnimation \"{clip}\"")[1];
            Assert.Contains("uniform token[] joints = [\"root\", \"root/tip\"]", animation);
            var translations = animation.Split("float3[] translations.timeSamples = {")[1].Split('}')[0];
            var rotations = animation.Split("quatf[] rotations.timeSamples = {")[1].Split('}')[0];
            var scales = animation.Split("half3[] scales.timeSamples = {")[1].Split('}')[0];
            for (var frame = 0; frame < 3; frame++)
            {
                Assert.Contains($"{frame}: [({5 * frame}, 0, 0), ({100 + 5 * frame}, 0, 0)]", translations);
                Assert.Contains($"{frame}: [(1, 0, 0, 0), (1, 0, 0, 0)]", rotations);
                Assert.Contains($"{frame}: [(1, 1, 1), (1, 1, 1)]", scales);
            }
            return;
        }
        int After(string tag)
        {
            var bytes = System.Text.Encoding.ASCII.GetBytes(tag);
            var offset = data.AsSpan().IndexOf(bytes);
            Assert.True(offset >= 0, tag);
            return offset + bytes.Length;
        }
        int Int(int offset) => BitConverter.ToInt32(data, offset);
        float Float(int offset) => BitConverter.ToSingle(data, offset);

        if (format is "pskx" or "psa")
        {
            var bones = format == "pskx" ? After("REFSKELT") + 24 : After("BONENAMES") + 23;
            Assert.Equal(2, Int(bones - 4));
            Assert.Equal(bones, After("root") - 4);
            Assert.Equal(bones + 120, After("tip") - 3);
            Assert.Equal(0, Int(bones + 120 + 72));
            Assert.Equal(100f, Float(bones + 120 + 92));
            if (format == "pskx") return;

            var keys = After("ANIMKEYS") + 24;
            Assert.Equal(6, Int(keys - 4));
            Assert.Equal(3, Int(keys - 36));
            Assert.Equal(3f, Float(keys - 48));
            for (var frame = 0; frame < 3; frame++)
            {
                Assert.Equal(5f * frame, Float(keys + frame * 64));
                Assert.Equal(100f + 5 * frame, Float(keys + frame * 64 + 32));
            }
            return;
        }

        Assert.True(data.AsSpan().StartsWith("UEFORMAT"u8));
        Assert.True(After("root") < After("tip"));
        if (format == "uemodel")
        {
            Assert.Equal(2, Int(After("BONES") + 4));
            Assert.Equal(-1, Int(After("root")));
            Assert.Equal(0, Int(After("tip")));
            Assert.Equal(100f, Float(After("tip") + 4));
            return;
        }

        Assert.Equal(3, Int(After("METADATA") + 4));
        Assert.Equal(3f, Float(After("METADATA") + 8));
        Assert.Equal(2, Int(After("TRACKS") + 4));
        var root = After("root");
        Assert.Equal(3, Int(root));
        var positions = After("tip");
        Assert.Equal(3, Int(positions));
        for (var frame = 0; frame < 3; frame++)
        {
            Assert.Equal(5f * frame, Float(root + 8 + frame * 16));
            Assert.Equal(frame, Int(positions + 4 + frame * 16));
            Assert.Equal(100f + 5 * frame, Float(positions + 8 + frame * 16));
        }
    }
}
