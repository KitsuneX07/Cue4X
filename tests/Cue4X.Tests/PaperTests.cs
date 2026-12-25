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
    public async Task PaperImages(bool independent)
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

        Assert.Contains("gif", await Success("help", "export"));
        Assert.Contains("gif", JsonLine(await Success("schema", "export")).GetProperty("conversions")
            .EnumerateArray().Select(value => value.GetString()));
        try
        {
            File.WriteAllText(profile, """{"game":"GAME_UE4_27","root":"data"}""");
            foreach (var file in Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "Fixtures", "paper"), "*.pak"))
                File.Copy(file, Path.Combine(root.FullName, Path.GetFileName(file)));
            var a = await ObjectId("Tiles", 1);
            var loop = await ObjectId("Tiles", 3);
            foreach (var format in new[] { "png", "webp", "gif" })
            {
                var items = await Check(0, null, "export", loop, "--format", format, "--output", "out");
                var path = items[0].GetProperty("path").GetString()!;
                using var image = Image.Load<Rgba32>(path);
                Assert.Equal(3, image.Frames.Count);
                Assert.Equal(1, image.Width);
                Assert.Equal(2, image.Height);
                for (var i = 0; i < 3; i++)
                {
                    var frame = image.Frames[i];
                    Assert.Equal((byte)(60 + i % 2 * 60), frame[0, 0].R);
                    if (format != "gif") Assert.Equal((byte)(12 + i % 2 * 12), frame[0, 1].A);
                    var delay = format switch
                    {
                        "png" => frame.Metadata.GetPngMetadata().FrameDelay.ToDouble() * 1000,
                        "gif" => frame.Metadata.GetGifMetadata().FrameDelay * 10,
                        _ => frame.Metadata.GetWebpMetadata().FrameDelay
                    };
                    Assert.Equal(100 * (i + 1), delay, 3);
                }
            }
            var sprite = await Check(0, null, "export", a, "--format", "png", "--output", "out");
            using var crop = Image.Load<Rgba32>(sprite[0].GetProperty("path").GetString()!);
            Assert.Equal(new Rgba32(60, 28, 40, 255), crop[0, 0]);
            Assert.Equal(new Rgba32(60, 36, 40, 12), crop[0, 1]);
            for (var slot = 4; slot <= 7; slot++)
            {
                var failed = await Check(6, "partial", "export", loop, await ObjectId("Tiles", slot), "--format", "png", "--output", "bad" + slot);
                Assert.EndsWith("Loop.png", Assert.Single(Directory.GetFiles(Path.Combine(directory.FullName, "bad" + slot))));
                Assert.Equal("decode_failed", failed[1].GetProperty("code").GetString());
            }
            await Check(5, "unsupported", "export", loop, "--format", "jpeg", "--output", "bad");
            await Check(5, "unsupported", "export", a, "--format", "png", "--mip", "all", "--output", "bad");
            await Check(4, "output_exists", "export", loop, "--format", "png", "--output", "out");
        }
        finally
        {
            if (!independent && OperatingSystem.IsWindows()) await Run(["daemon", "stop"], config: config);
            directory.Delete(true);
        }
    }
}
