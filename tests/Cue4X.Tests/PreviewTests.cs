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
    public async Task PreviewKeepsSheetNumbersAcrossProcesses(bool independent)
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
            if (exit is 0 or 6 && args[0] == "preview") return JsonLine(result.Stdout);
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
            File.WriteAllText(profile, """{"game":"GAME_UE4_27","root":"data"}""");
            foreach (var file in Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "Fixtures"), "*.pak"))
                File.Copy(file, Path.Combine(root.FullName, Path.GetFileName(file)));
            File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "preview", "Preview.pak"),
                Path.Combine(root.FullName, "Preview.pak"));
            var shield = await ObjectId("Shield", 1);
            var badge = await ObjectId("Badge", 0);
            var banner = await ObjectId("Banner", 0);
            var other = await ObjectId("Other", 0);
            await Check(2, "invalid_argument", "preview", shield, "--size", "513");
            await Check(2, "invalid_argument", "preview", "bad");
            await Check(2, "invalid_argument", ["preview", ..Enumerable.Repeat(badge, 17)]);
            await Check(3, "not_found", "preview", badge, shield[..^1] + "2");
            await Check(4, "stale_id", "preview", shield, shield[..4] + new string('0', 64) + shield[68..]);
            await Check(5, "unsupported", "preview", other);
            var original = (await Check(0, null, "preview", banner)).GetProperty("path").GetString()!;
            using (var image = Image.Load<Rgba32>(original))
            {
                Assert.Equal((128, 64), (image.Width, image.Height));
                Assert.Equal(new Rgba32(90, 2, 3, 255), image[127, 63]);
            }
            File.SetLastWriteTimeUtc(original, DateTime.UtcNow.AddDays(-2));
            var keep = Path.Combine(Path.GetDirectoryName(original)!, "user.png");
            File.WriteAllText(keep, "keep");
            File.SetLastWriteTimeUtc(keep, DateTime.UtcNow.AddDays(-2));
            var thumb = (await Check(0, null, "preview", banner, "--size", "64")).GetProperty("path").GetString()!;
            Assert.NotEqual(original, thumb);
            Assert.False(File.Exists(original));
            Assert.Equal("keep", File.ReadAllText(keep));
            using (var image = Image.Load<Rgba32>(thumb))
                Assert.Equal((64, 32), (image.Width, image.Height));
            var sheet = await Check(6, "partial", "preview", badge, other, shield, "--size", "64");
            var items = sheet.GetProperty("items");
            Assert.Equal("unsupported", items[1].GetProperty("code").GetString());
            Assert.Equal(3, items[2].GetProperty("number").GetInt32());
            Assert.Equal(shield, items[2].GetProperty("id").GetString());
            using (var image = Image.Load<Rgba32>(sheet.GetProperty("path").GetString()!))
            {
                Assert.Equal((128, 192), (image.Width, image.Height));
                Assert.Equal((byte)30, image[31, 63].R);
                Assert.Equal((byte)50, image[31, 159].R);
                for (var y = 0; y < 20; y++)
                    for (var x = 0; x < 12; x++)
                        Assert.Equal(y / 4 % 2 == 0 || x >= 8, image[8 + x, 102 + y].R == 255);
            }
            var selected = items[2].GetProperty("id").GetString()!;
            var row = (await Check(0, null, "export", selected, "--format", "png", "--output", "out"))[0];
            using var exported = Image.Load<Rgba32>(row.GetProperty("path").GetString()!);
            Assert.Equal(new Rgba32(50, 2, 3, 255), exported[0, 0]);
        }
        finally
        {
            if (!independent && OperatingSystem.IsWindows()) await Run(["daemon", "stop"], config: config);
            directory.Delete(true);
        }
    }
}
