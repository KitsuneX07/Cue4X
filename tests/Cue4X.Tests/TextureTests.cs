using System.Text.Json;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Xunit;

namespace Cue4X.Tests;

public partial class CliTests
{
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
            var steps = await ObjectId("Steps", 0);
            var layers = await ObjectId("Layers", 0);
            var sky = await ObjectId("Sky", 0);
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
            await Check(4, "stale_id", "export", steps, stale, "--format", "png", "--mip", "all", "--output", "stale");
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
}
