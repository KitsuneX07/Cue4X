using System.Text;
using System.Text.Json;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Xunit;

namespace Cue4X.Tests;

public sealed class PaperTests(CliHost host) : CliTestBase(host)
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
        JsonElement? tiles = null;
        async Task<string> TilesId(int slot)
        {
            if (tiles is null)
            {
                var package = (await Check(0, null, "search", "Tiles"))[0].GetProperty("id").GetString()!;
                tiles = (await Check(0, null, "inspect", package)).Clone();
            }
            return tiles.Value[slot].GetProperty("id").GetString()!;
        }

        Assert.Contains("gif", await Success("help", "export"));
        Assert.Contains("gif", JsonLine(await Success("schema", "export")).GetProperty("conversions")
            .EnumerateArray().Select(value => value.GetString()));
        try
        {
            File.WriteAllText(profile, """{"game":"GAME_UE4_27","root":"data"}""");
            foreach (var file in Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "Fixtures", "paper"), "*.pak"))
                File.Copy(file, Path.Combine(root.FullName, Path.GetFileName(file)));
            var a = await TilesId(1);
            var loop = await TilesId(3);
            var region = await TilesId(8);
            foreach (var id in new[] { a, loop })
            {
                var result = await Run(independent ? ["preview", id, "--no-daemon"] : ["preview", id],
                    directory.FullName, config, profile);
                Assert.Equal(0, result.Exit);
                Assert.Empty(result.Stderr);
                using var still = Image.Load<Rgba32>(JsonLine(result.Stdout).GetProperty("path").GetString()!);
                Assert.Single(still.Frames);
                Assert.Equal((1, 2), (still.Width, still.Height));
                Assert.Equal(new Rgba32(60, 28, 40, 255), still[0, 0]);
                Assert.Equal(new Rgba32(60, 36, 40, 12), still[0, 1]);
            }
            await Check(5, "decode_failed", "preview", await TilesId(4));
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
            foreach (var (quality, chunk) in new (string?, string)[] { (null, "VP8L"), ("80", "VP8X") })
            {
                var folder = quality == null ? "region-webp" : "region-webp-" + quality;
                string[] args = ["export", region, "--format", "webp", "--output", folder];
                if (quality != null) args = [.. args, "--quality", quality];
                var image = await Check(0, null, args);
                var row = image[0];
                var path = Path.Combine(directory.FullName, folder, "Region.webp");
                Assert.Equal(region, row.GetProperty("id").GetString());
                Assert.True(row.GetProperty("written").GetBoolean());
                Assert.Equal(path, row.GetProperty("path").GetString());
                var bytes = File.ReadAllBytes(path);
                Assert.Equal(bytes.LongLength, row.GetProperty("bytes").GetInt64());
                Assert.Equal("webp", Image.DetectFormat(bytes).Name.ToLowerInvariant());
                Assert.Equal(chunk, Encoding.ASCII.GetString(bytes, 12, 4));
                using var decoded = Image.Load<Rgba32>(bytes);
                Assert.Equal((4, 3), (decoded.Width, decoded.Height));
                for (var y = 0; y < decoded.Height; y++)
                for (var x = 0; x < decoded.Width; x++)
                {
                    var pixel = decoded[x, y];
                    var alpha = y == 0 ? 255 : x * 12;
                    Assert.Equal(alpha, pixel.A);
                    if (alpha == 0) continue;
                    var tolerance = quality == null ? 0 : 40;
                    Assert.InRange(Math.Abs(pixel.R - x * 60), 0, tolerance);
                    Assert.InRange(Math.Abs(pixel.G - (20 + (y + 1) * 8)), 0, tolerance);
                    Assert.InRange(Math.Abs(pixel.B - 40), 0, tolerance);
                }
            }
            for (var slot = 4; slot <= 7; slot++)
            {
                var failed = await Check(6, "partial", "export", loop, await TilesId(slot), "--format", "png", "--output", "bad" + slot);
                Assert.EndsWith("Loop.png", Assert.Single(Directory.GetFiles(Path.Combine(directory.FullName, "bad" + slot))));
                Assert.Equal("decode_failed", failed[1].GetProperty("code").GetString());
            }
            await Check(5, "unsupported", "export", loop, "--format", "jpeg", "--output", "bad");
            await Check(5, "unsupported", "export", a, "--format", "png", "--mip", "all", "--output", "bad");
            await Check(5, "unsupported", "export", region, "--format", "gif", "--output", "bad-region-gif");
            await Check(5, "unsupported", "export", region, "--format", "webp", "--mip", "0", "--output", "bad-region-mip");
            foreach (var slot in new[] { 4, 7 })
            {
                await Check(5, "decode_failed", "export", await TilesId(slot), "--format", "webp", "--output", "bad-region-" + slot);
                var bad = Path.Combine(directory.FullName, "bad-region-" + slot);
                if (Directory.Exists(bad)) Assert.Empty(Directory.GetFiles(bad));
            }
            await Check(4, "output_exists", "export", region, "--format", "webp", "--output", "region-webp");
            await Check(4, "output_exists", "export", loop, "--format", "png", "--output", "out");
        }
        finally
        {
            if (!independent && OperatingSystem.IsWindows()) await Run(["daemon", "stop"], config: config);
            directory.Delete(true);
        }
    }
}
