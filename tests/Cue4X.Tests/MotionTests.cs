using CUE4Parse.FileProvider;
using CUE4Parse.UE4.Objects.Engine.Animation;
using CUE4Parse.UE4.Versions;
using CUE4Parse.UE4.Assets.Exports.Animation;
using CUE4Parse_Conversion.Animations;
using System.Text.Json;
using Xunit;

namespace Cue4X.Tests;

public sealed class MotionTests(CliHost host) : CliTestBase(host)
{
    // Only for the pinned tagged, uncompressed fixture. Reuse the Skeleton tag for a
    // true BoolProperty and borrow three name bytes from unused curve metadata.
    private static void MakeAdditive(DirectoryInfo root, DirectoryInfo synthetic, byte[] package, string[] names)
    {
        foreach (var file in root.GetFiles()) file.CopyTo(Path.Combine(synthetic.FullName, file.Name));
        var path = synthetic.GetFiles("*.ucas").Single(file => file.Name != "global.ucas").FullName;
        var bytes = File.ReadAllBytes(path);
        var offset = bytes.AsSpan().IndexOf(package);
        Assert.True(offset >= 0);
        var start = package.AsSpan().IndexOf("/Script/CoreUObject"u8);
        var headers = start - names.Length * 2;
        names[Array.IndexOf(names, "Skeleton")] = "bAdditivePose";
        names[Array.IndexOf(names, "ObjectProperty")] = "BoolProperty";
        names[Array.IndexOf(names, "CurveTypeFlags")] = "UnusedFlags";
        var table = System.Text.Encoding.UTF8.GetBytes(string.Concat(names));
        Assert.Equal(package.AsSpan().IndexOf("/Game/Fixtures/Animations/PA_Fixture"u8) + names.Last().Length, start + table.Length);
        for (var i = 0; i < names.Length; i++) package[headers + 2 * i + 1] = (byte)names[i].Length;
        table.CopyTo(package, start);
        Assert.Equal(4, BitConverter.ToInt32(package, package.Length - 41));
        package[^41] = 0;
        package[^37] = 0x11; // BoolTrue and HasArrayIndex keep the None terminator in place.
        Array.Clear(package, package.Length - 36, 4);

        // First tagged Translation vector, relative to identity at the origin.
        var translation = package.AsSpan().IndexOf(Convert.FromHexString("24000000000000002000000000000000010000002500000000000000010000000000000000000000000000001800000008"));
        Assert.True(translation >= 0);
        BitConverter.GetBytes(12.5d).CopyTo(package, translation + 49);
        package.CopyTo(bytes, offset);
        File.WriteAllBytes(path, bytes);
    }

    private static void VerifyPose(string path, FPoseDataContainer container)
    {
        using var reader = new BinaryReader(File.OpenRead(path));
        string Text() => System.Text.Encoding.UTF8.GetString(reader.ReadBytes(reader.ReadInt32()));
        Assert.Equal("UEFORMAT"u8.ToArray(), reader.ReadBytes(8));
        Assert.Equal("UEPOSE", Text());
        reader.ReadByte();
        Assert.Equal("PA_Fixture", Text());
        Assert.Contains("PA_Fixture", Text());
        Assert.False(reader.ReadBoolean());
        Assert.Equal(2, reader.ReadInt32());
        Assert.Equal("POSES", Text());
        var size = reader.ReadInt32();
        var end = reader.BaseStream.Position + size;
        Assert.Equal(31, reader.ReadInt32());
        Assert.Equal(new[] { "Root", "Joint_1", "Joint_2" }, container.Tracks.Select(t => t.Text));
        Assert.Equal("FixtureCurve", Assert.Single(container.Curves).CurveName.Text);
        Assert.Equal(new[] { 30, 31, 31 }, container.TrackPoseInfluenceIndices.Select(track => track!.Influences.Length));
        for (var i = 0; i < 31; i++)
        {
            Assert.Equal($"Pose_{i}", Text());
            var pose = container.Poses![i];
            var indices = container.TrackPoseInfluenceIndices.SelectMany((track, bone) =>
                track!.Influences.Where(value => value.PoseIndex == i).Select(value => (bone, value.BoneTransformIndex))).ToArray();
            Assert.Equal(pose.LocalSpacePose.Length, indices.Length);
            Assert.Equal(indices.Length, reader.ReadInt32());
            foreach (var (bone, index) in indices)
            {
                Assert.Equal(container.Tracks[bone].Text, Text());
                var transform = pose.LocalSpacePose[index];
                var t = transform.Translation;
                var r = transform.Rotation;
                if (!r.IsNormalized) r.Normalize();
                var s = transform.Scale3D;
                var x = i == 0 && index == 0 ? 12.5f : t.X;
                foreach (var value in new[] { x, t.Y, t.Z, r.X, r.Y, r.Z, r.W, s.X, s.Y, s.Z })
                    Assert.Equal(value, reader.ReadSingle());
            }
            var curve = Assert.Single(pose.CurveData);
            if (i == 0) Assert.Equal(-1f, curve);
            if (i == 30) Assert.Equal(0.25f, curve);
            if (Math.Abs(curve) < 0.001f) Assert.Equal(0, reader.ReadInt32());
            else
            {
                Assert.Equal(1, reader.ReadInt32());
                Assert.Equal(0, reader.ReadInt32());
                Assert.Equal(curve, reader.ReadSingle());
            }
        }
        Assert.Equal(end, reader.BaseStream.Position);
        Assert.Equal("CURVES", Text());
        Assert.Equal(20, reader.ReadInt32());
        Assert.Equal(1, reader.ReadInt32());
        Assert.Equal("FixtureCurve", Text());
        Assert.Equal(reader.BaseStream.Length, reader.BaseStream.Position);
    }

    [Fact]
    public async Task MotionExportDiscovery()
    {
        var schema = JsonLine(await Success("schema", "export"));
        Assert.Contains("PoseAsset", schema.GetProperty("description").GetString());
        Assert.Contains("uepose", schema.GetProperty("conversions").EnumerateArray().Select(value => value.GetString()));
        Assert.Contains("psa", schema.GetProperty("conversions").EnumerateArray().Select(value => value.GetString()));
        Assert.Contains("AnimSequence", schema.GetProperty("description").GetString());
        Assert.Contains("AnimMontage", schema.GetProperty("description").GetString());
        Assert.Contains("additive PoseAsset", await Success("help", "export"));
        Assert.Contains("AnimComposite", await Success("help", "export"));
        Assert.Contains("raw or UE-compressed tracks", await Success("help", "export"));
    }

    [Theory]
    [InlineData(true, "Segments", "Rigs", "UE4_27")]
    [InlineData(false, "Segments", "Rigs", "UE4_27")]
    [InlineData(true, "Motion", "Bones", "UE4_27")]
    [InlineData(false, "Motion", "Bones", "UE4_27")]
    [InlineData(true, "Packed", "Packed", "UE4_24")]
    [InlineData(false, "Packed", "Packed", "UE4_24")]
    [InlineData(true, "IoStore", "PA_Fixture", "UE5_8")]
    [InlineData(false, "IoStore", "PA_Fixture", "UE5_8")]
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
            else
            {
                var error = JsonLine(result.Stderr);
                Assert.Equal(code, error.GetProperty("code").GetString());
                if (code == "codec_unavailable")
                    Assert.Contains("source sequence", error.GetProperty("hint").GetString());
            }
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
                using var provider = new DefaultFileProvider(root, SearchOption.TopDirectoryOnly, new VersionContainer(EGame.GAME_UE5_8));
                provider.Initialize();
                provider.Mount();
                if (asset == "PA_Fixture")
                {
                    var entry = provider.Files.Keys.Single(path => path.EndsWith("/PA_Fixture.uasset"));
                    var posePackage = provider.LoadPackage(entry);
                    var source = Assert.IsType<UPoseAsset>(posePackage.GetExport("PA_Fixture"));
                    var container = source.PoseContainer;
                    Assert.False(source.bAdditivePose);
                    var poseId = clip.GetProperty("id").GetString()!;
                    string[] options = ["--format", "uepose", "--output", "out"];
                    await Check(5, "unsupported", ["export", poseId, .. options]);
                    await Check(2, "invalid_argument", ["export", id, .. options]);
                    await Check(2, "invalid_argument", ["export", poseId, .. options, "--lod", "all"]);
                    Assert.False(File.Exists(Path.Combine(directory.FullName, "out", "PA_Fixture.uepose")));

                    var synthetic = directory.CreateSubdirectory("synthetic");
                    MakeAdditive(root, synthetic, provider.Files[entry].Read(), posePackage.NameMap.Select(n => n.Name).ToArray());
                    profile = Path.Combine(directory.FullName, "synthetic.json");
                    File.WriteAllText(profile, """{"game":"GAME_UE5_8","root":"synthetic"}""");
                    var packageId = (await Check(0, null, "search", asset))[0].GetProperty("id").GetString()!;
                    var selected = (await Check(0, null, "inspect", packageId)).EnumerateArray().Single(item => item.GetProperty("name").GetString() == asset);
                    var selectedId = selected.GetProperty("id").GetString()!;
                    var row = (await Check(0, null, "export", selectedId, "--format", "uepose", "--output", "out"))[0];
                    Assert.Equal(selectedId, row.GetProperty("id").GetString());
                    var output = row.GetProperty("path").GetString()!;
                    Assert.EndsWith("PA_Fixture.uepose", output);
                    Assert.Equal(new FileInfo(output).Length, row.GetProperty("bytes").GetInt64());
                    VerifyPose(output, container);
                    await Check(4, "output_exists", ["export", selectedId, .. options]);
                    var sequence = (await Check(0, null, "search", "AS_Fixture"))[0].GetProperty("id").GetString()!;
                    var other = (await Check(0, null, "inspect", sequence)).EnumerateArray().Single(item => item.GetProperty("name").GetString() == "AS_Fixture");
                    var mixed = await Check(6, "partial", ["export", selectedId, other.GetProperty("id").GetString()!, .. options, "--overwrite"]);
                    Assert.True(mixed[0].GetProperty("written").GetBoolean());
                    Assert.Equal("unsupported", mixed[1].GetProperty("code").GetString());
                    return;
                }
                var packageSource = provider.LoadPackage(provider.Files.Keys.Single(path => path.EndsWith("/AS_Fixture.uasset")));
                var fixtureSequence = Assert.IsType<UAnimSequence>(packageSource.GetExport("AS_Fixture"));
                Assert.Equal("AnimCompress_PerTrackCompression_1", fixtureSequence.BoneCodecDDCHandle);
                Assert.Null(fixtureSequence.BoneCompressionSettings);
                Assert.Equal(3, fixtureSequence.GetTrackMap().Length);
                Assert.Null(fixtureSequence.CompressedDataStructure);
                Assert.Equal(0, fixtureSequence.NumFrames);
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
            if (fixture == "Segments")
            {
                string Id(int slot) => objects[slot].GetProperty("id").GetString()!;
                foreach (var format in new[] { "psa", "ueanim", "usda" })
                {
                    string[] options = ["--format", format, "--output", "out"];
                    await Check(5, "decode_failed", ["export", Id(5), .. options]);
                    Assert.Empty(Directory.GetFiles(directory.FullName, $"Lost*.{format}", SearchOption.AllDirectories));
                    if (format == "usda") await Check(5, "unsupported", ["export", Id(7), .. options]);
                    foreach (var slot in new[] { 3, 4, 6 })
                    {
                        var name = objects[slot].GetProperty("name").GetString()!;
                        var item = (await Check(0, null, ["export", Id(slot), .. options]))[0];
                        Assert.Equal(Id(slot), item.GetProperty("id").GetString());
                        var path = item.GetProperty("path").GetString()!;
                        Assert.Equal($"{name}.{format}", Path.GetFileName(path));
                        if (format == "usda")
                        {
                            var stage = File.ReadAllText(path).Replace("-0", "0");
                            Assert.Contains("endTimeCode = 5", stage);
                            Assert.Contains("uniform token[] joints = [\"root\", \"root/tip\"]", stage);
                            var samples = stage.Split("float3[] translations.timeSamples = {")[1].Split('}')[0];
                            for (var frame = 0; frame < 6; frame++)
                            {
                                var x = frame % 3 * 5 + (frame >= 3 && slot != 4 ? 20 : 0);
                                var pair = samples.Split($"{frame}: [")[1].Split(']')[0].Split("), (");
                                Assert.Equal(x, float.Parse(pair[0].TrimStart('(').Split(',')[0], System.Globalization.CultureInfo.InvariantCulture), 4);
                                Assert.Equal(100 + x, float.Parse(pair[1].Split(',')[0], System.Globalization.CultureInfo.InvariantCulture), 4);
                            }
                            continue;
                        }
                        var files = item.GetProperty("artifacts");
                        Assert.Equal(2, files.GetArrayLength());
                        Assert.Equal(path, files[0].GetProperty("path").GetString());
                        Assert.Equal(0, files[0].GetProperty("index").GetInt32());
                        Assert.Equal(1, files[1].GetProperty("index").GetInt32());
                        Assert.Equal("sequence", files[1].GetProperty("role").GetString());
                        var second = files[1].GetProperty("path").GetString()!;
                        Assert.Equal($"{name}_SEQ1.{format}", Path.GetFileName(second));
                        Assert.Equal(new FileInfo(second).Length, files[1].GetProperty("bytes").GetInt64());
                        VerifyMotion(File.ReadAllBytes(path), format, asset, "Move");
                        VerifyMotion(File.ReadAllBytes(second), format, asset, "Step", slot == 4 ? 0 : 20);
                        File.Delete(path);
                        await Check(4, "output_exists", ["export", Id(slot), .. options]);
                        Assert.False(File.Exists(path));
                    }
                }
                return;
            }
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
        finally
        {
            if (!independent && OperatingSystem.IsWindows()) await Run(["daemon", "stop"], config: config);
            directory.Delete(true);
        }
    }

    private static void VerifyMotion(byte[] data, string format, string asset, string clip, int offsetX = 0)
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
                Assert.Equal(offsetX + 5f * frame, Float(keys + frame * 64));
                Assert.Equal(100f + offsetX + 5 * frame, Float(keys + frame * 64 + 32));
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
            Assert.Equal(offsetX + 5f * frame, Float(root + 8 + frame * 16));
            Assert.Equal(frame, Int(positions + 4 + frame * 16));
            Assert.Equal(100f + offsetX + 5 * frame, Float(positions + 8 + frame * 16));
        }
    }
}
