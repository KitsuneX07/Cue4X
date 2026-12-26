using Cue4X.Core;
using CUE4Parse.FileProvider;
using CUE4Parse.UE4.Assets.Exports.Texture;
using CUE4Parse.UE4.Versions;
using System.Text.Json;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Xunit;

namespace Cue4X.Tests;

public sealed class TextureTests(CliHost host) : CliTestBase(host)
{
    [Theory]
    [InlineData(true, "UE5_8")]
    [InlineData(false, "UE6_0")]
    public async Task VirtualLevels(bool independent, string version)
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
            if (exit == 0 && args[0] == "preview") return JsonLine(result.Stdout);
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
            File.WriteAllText(profile, $$"""{"game":"GAME_{{version}}","root":"data"}""");
            var fixtures = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,
                "../../../../../external/CUE4Parse/CUE4Parse.Tests/Fixtures", version));
            var tagged = Path.Combine(fixtures, "IoStore", "Tagged");
            foreach (var file in Directory.GetFiles(tagged, "global.u*").Concat(
                Directory.GetFiles(Path.Combine(tagged, "Uncompressed"), "*.u*")))
                File.Copy(file, Path.Combine(root.FullName, Path.GetFileName(file)));

            // Mutate only the in-memory offset table of a private fixture provider.
            using var provider = new DefaultFileProvider(root, SearchOption.TopDirectoryOnly,
                new VersionContainer(Enum.Parse<EGame>("GAME_" + version)));
            provider.Initialize();
            provider.Mount();
            var entry = provider.Files.Keys.Single(path => path.EndsWith("/T_Virtual.uasset"));
            var texture = Assert.IsType<UTexture2D>(provider.LoadPackage(entry).GetExport(0));
            var vt = texture.PlatformData.VTData!;
            vt.TileOffsetData![0].Offsets[0] = uint.MaxValue;
            Assert.Equal(new[] { 1, 2 }, VirtualTexture.Levels(texture, "all"));
            Assert.Equal(1, Assert.Single(VirtualTexture.Levels(texture, null)));
            Assert.Equal("unsupported", Assert.Throws<SelectionError>(() => VirtualTexture.Levels(texture, "0")).Code);
            Array.Fill(vt.BaseOffsetPerMip!, uint.MaxValue);
            Assert.Equal("unsupported", Assert.Throws<SelectionError>(() => VirtualTexture.Levels(texture, "all")).Code);

            foreach (var (name, side) in new[] { ("T_Virtual", 512), ("T_UDIM", 256) })
            {
                var id = await ObjectId(name);
                var preview = await Check(0, null, "preview", id);
                using var original = Image.Load<Rgba32>(preview.GetProperty("path").GetString()!);
                Assert.Equal((side, side), (original.Width, original.Height));
                // Compare each UDIM quadrant in source order, including the vertical axis.
                void Compare(Image<Rgba32> actual)
                {
                    var blocks = side == 512 ? 1 : 4;
                    for (var block = 0; block < blocks; block++)
                    {
                        var file = blocks == 1 ? "streaming.png" : $"udim.{1001 + block % 2 + 10 * (block / 2)}.png";
                        using var source = Image.Load<Rgba32>(Path.Combine(fixtures, "SourceTextures", file));
                        var sum = new long[4];
                        for (var y = 0; y < source.Height; y++)
                        for (var x = 0; x < source.Width; x++)
                        {
                            var pixel = actual[x + block % 2 * 128, y + block / 2 * 128];
                            var delta = System.Numerics.Vector4.Abs(pixel.ToVector4() - source[x, y].ToVector4()) * 255;
                            for (var c = 0; c < 4; c++)
                            {
                                var error = (int)Math.Round(delta[c]);
                                Assert.True(error <= (blocks == 1 ? 40 : 70));
                                sum[c] += error;
                            }
                        }
                        Assert.All(sum, value => Assert.True(value <= source.Width * source.Height * (blocks == 1 ? 1.5 : 2)));
                    }
                }
                Compare(original);
                foreach (var format in new[] { "png", "jpeg", "webp", "tga" })
                {
                    var item = (await Check(0, null, "export", id, "--format", format, "--output", name + format))[0];
                    using var decoded = Image.Load<Rgba32>(item.GetProperty("path").GetString()!);
                    Assert.Equal((side, side), (decoded.Width, decoded.Height));
                    if (format is "png" or "tga") Compare(decoded);
                }
                await Check(0, null, "export", id, "--format", "png", "--mip", "1", "--output", "single" + name);
                var row = (await Check(0, null, "export", id, "--format", "png", "--output", name, "--mip", "all"))[0];
                var artifacts = row.GetProperty("artifacts");
                Assert.Equal(side == 512 ? 3 : 2, artifacts.GetArrayLength());
                var level = 0;
                foreach (var artifact in artifacts.EnumerateArray())
                {
                    Assert.Equal(level, artifact.GetProperty("mip").GetInt32());
                    using var image = Image.Load<Rgba32>(artifact.GetProperty("path").GetString()!);
                    Assert.Equal((side >> level, side >> level), (image.Width, image.Height));
                    level++;
                }
                await Check(5, "unsupported", "export", id, "--format", "png", "--output", "tail", "--mip", level.ToString());
                await Check(3, "not_found", "export", id, "--format", "png", "--output", "tail", "--mip", "32");
                var tail = Path.Combine(directory.FullName, "tail");
                if (Directory.Exists(tail)) Assert.Empty(Directory.EnumerateFileSystemEntries(tail));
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
    public async Task TextureLevels(bool independent)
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

        Assert.Contains("--mip", await Success("help", "export"));
        Assert.Contains(JsonLine(await Success("schema", "export")).GetProperty("options").EnumerateArray(),
            option => option.GetProperty("name").GetString() == "--mip");
        try
        {
            File.WriteAllText(profile, """{"game":"GAME_UE4_27","root":"data"}""");
            foreach (var file in Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "Fixtures", "textures"), "*.pak"))
                File.Copy(file, Path.Combine(root.FullName, Path.GetFileName(file)));
            var radiance = await ObjectId("Radiance", 0);
            string[] hdr = ["--format", "hdr", "--output", "light", "--mip", "all"];
            var light = (await Check(0, null, ["export", radiance, ..hdr]))[0].GetProperty("artifacts");
            Assert.Equal(2, light.GetArrayLength());
            foreach (var artifact in light.EnumerateArray())
                VerifyRadiance(artifact.GetProperty("path").GetString()!, artifact.GetProperty("mip").GetInt32());
            await Check(4, "output_exists", ["export", radiance, ..hdr]);
            await Check(2, "invalid_argument", ["export", radiance, ..hdr, "--quality", "80"]);
            await Check(5, "decode_failed", ["export", await ObjectId("Truncated", 0), ..hdr]);
            var steps = await ObjectId("Steps", 0);
            await Check(5, "unsupported", ["export", steps, ..hdr]);
            var layers = await ObjectId("Layers", 0);
            var sky = await ObjectId("Sky", 0);
            string[] request = ["preview", layers, sky, steps, "--size", "64"];
            var result = await Run(independent ? [.. request, "--no-daemon"] : request, directory.FullName, config, profile);
            Assert.Equal(0, result.Exit);
            Assert.Empty(result.Stderr);
            var page = JsonLine(result.Stdout);
            using var sheet = Image.Load<Rgba32>(page.GetProperty("path").GetString()!);
            var cells = page.GetProperty("items");
            Assert.Equal(1, cells[0].GetProperty("number").GetInt32());
            Assert.Equal(2, cells[1].GetProperty("number").GetInt32());
            Assert.Equal(new Rgba32(20, 2, 3, 255), sheet[24, 56]);
            Assert.Equal(10, sheet[24, 152].R);
            Assert.Equal(55, cells[1].GetProperty("width").GetInt32());
            Assert.Equal(27, cells[1].GetProperty("height").GetInt32());
            Assert.Equal(150, sheet[95, 50].R);
            Assert.Equal(120, sheet[95, 63].R);
            Assert.Equal(180, sheet[95, 76].R);
            string[] options = ["--format", "png", "--output", "out", "--mip", "all"];
            var items = await Check(0, null, ["export", steps, layers, sky, ..options]);
            for (var index = 0; index < 3; index++)
            {
                var members = items[index].GetProperty("artifacts");
                Assert.Equal(index == 1 ? 4 : 2, members.GetArrayLength());
                Assert.Equal(items[index].GetProperty("path").GetString(), members[0].GetProperty("path").GetString());
                var ordinal = 0;
                foreach (var member in members.EnumerateArray())
                {
                    var mip = index == 1 ? ordinal / 2 : ordinal;
                    var slice = ordinal % 2;
                    Assert.Equal(mip, member.GetProperty("mip").GetInt32());
                    if (index == 1) Assert.Equal(slice, member.GetProperty("slice").GetInt32());
                    var path = member.GetProperty("path").GetString()!;
                    Assert.Equal(new FileInfo(path).Length, member.GetProperty("bytes").GetInt64());
                    using var image = Image.Load<Rgba32>(path);
                    var side = 16 >> mip;
                    Assert.Equal(index == 2 ? (int)(Math.Sqrt(12) * side) : side, image.Width);
                    Assert.Equal(index == 2 ? (int)(Math.Sqrt(3) * side) : side, image.Height);
                    if (index < 2)
                        Assert.Equal(new Rgba32((byte)(index == 0 ? 10 + mip : 20 + mip + slice * 30), 2, 3, 255), image[0, 0]);
                    else
                    {
                        // North, west seam, quarter turns along the equator, south.
                        var w = image.Width;
                        var h = image.Height;
                        int[] faces = [150, 90, 60, 120, 30, 180];
                        (int X, int Y)[] samples = [(w / 2, 0), (0, h / 2), (w / 4, h / 2),
                            (w / 2, h / 2), (3 * w / 4, h / 2), (w / 2, h - 1)];
                        for (var i = 0; i < faces.Length; i++)
                            Assert.Equal(faces[i] + mip, image[samples[i].X, samples[i].Y].R);
                    }
                    ordinal++;
                }
            }
            await Check(4, "output_exists", ["export", layers, ..options]);
            await Check(2, "invalid_argument", "export", steps, "--format", "json", "--mip", "all", "--output", "bad");
            await Check(3, "not_found", "export", sky, "--format", "png", "--mip", "2", "--output", "missing");
            var blocked = Path.Combine(directory.FullName, "mixed");
            Directory.CreateDirectory(blocked);
            File.WriteAllText(Path.Combine(blocked, "Layers.mip1.slice1.png"), "existing");
            var mixed = await Check(6, "partial", "export", layers, steps, "--format", "png", "--mip", "all", "--output", blocked);
            Assert.Equal("output_exists", mixed[0].GetProperty("code").GetString());
            Assert.True(mixed[1].GetProperty("written").GetBoolean());
            Assert.False(File.Exists(Path.Combine(blocked, "Layers.mip0.slice0.png")));
            await Check(0, null, "export", layers, "--format", "png", "--mip", "1", "--output", blocked, "--overwrite");
            var gap = await ObjectId("Gap", 0);
            await Check(3, "not_found", "export", gap, "--format", "png", "--output", "gap", "--mip", "0");
            File.WriteAllLines(Path.Combine(directory.FullName, "ids.txt"), [gap, layers]);
            var batch = await Check(0, null, "export", "--ids-file", "ids.txt", "--format", "png", "--mip", "all", "--output", "batch");
            Assert.Equal(1, Assert.Single(batch[0].GetProperty("artifacts").EnumerateArray()).GetProperty("mip").GetInt32());
            Assert.Equal(4, batch[1].GetProperty("artifacts").GetArrayLength());
            var stale = steps[..4] + new string('0', 64) + steps[68..];
            await Check(4, "stale_id", "export", "--strict", steps, stale, "--format", "png", "--mip", "all", "--output", "stale");
            Assert.False(Directory.Exists(Path.Combine(directory.FullName, "stale")));
            var first = await Check(0, null, "export", steps, "--format", "png", "--output", "first");
            Assert.EndsWith("Steps.png", first[0].GetProperty("path").GetString());
        }
        finally
        {
            if (!independent && OperatingSystem.IsWindows()) await Run(["daemon", "stop"], config: config);
            directory.Delete(true);
        }
    }

    private static void VerifyRadiance(string path, int mip)
    {
        Assert.EndsWith(".hdr", path);
        using var reader = new BinaryReader(File.OpenRead(path));
        int width = 16 >> mip, height = 8 >> mip;
        var header = $"#?RADIANCE\n# Written by CUE4Parse\nFORMAT=32-bit_rle_rgbe\n\n-Y {height} +X {width}\n";
        Assert.Equal(header, new string(reader.ReadChars(header.Length)));
        for (var y = 0; y < height; y++)
        {
            Assert.Equal(new byte[] { 2, 2, 0, (byte)width }, reader.ReadBytes(4));
            var row = new byte[4, width];
            for (var channel = 0; channel < 4; channel++)
            {
                var x = 0;
                while (x < width)
                {
                    int packet = reader.ReadByte();
                    var count = packet > 128 ? packet - 128 : packet;
                    Assert.InRange(count, 1, width - x);
                    var first = reader.ReadByte();
                    for (var i = 0; i < count; i++)
                        row[channel, x++] = packet > 128 || i == 0 ? first : reader.ReadByte();
                }
            }
            for (var x = 0; x < width; x++)
            {
                var unit = Math.ScaleB(1, row[3, x] - 136);
                Assert.Equal(2 + x / 4.0, row[0, x] * unit);
                Assert.Equal(y / 2.0, row[1, x] * unit);
                Assert.Equal(1 + mip, row[2, x] * unit);
            }
        }
        Assert.Equal(reader.BaseStream.Length, reader.BaseStream.Position);
    }
}
