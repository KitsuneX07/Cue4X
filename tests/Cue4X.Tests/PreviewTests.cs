using System.Text.Json;
using Cue4X.Core;
using CUE4Parse.FileProvider;
using CUE4Parse.UE4.Assets.Exports.Sound;
using CUE4Parse.UE4.Versions;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Xunit;

namespace Cue4X.Tests;

public sealed class PreviewTests(CliHost host) : CliTestBase(host)
{
    [Theory]
    [InlineData("UE5_8")]
    [InlineData("UE6_0")]
    public void StreamedWaveMatchesSourceThroughEndAndAcrossChunkBoundary(string version)
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var root = directory.CreateSubdirectory("data");
            var fixtures = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,
                "../../../../../external/CUE4Parse/CUE4Parse.Tests/Fixtures", version));
            var tagged = Path.Combine(fixtures, "IoStore", "Tagged");
            foreach (var file in Directory.GetFiles(tagged, "global.u*").Concat(
                Directory.GetFiles(Path.Combine(tagged, "Uncompressed"), "*.u*")))
                File.Copy(file, Path.Combine(root.FullName, Path.GetFileName(file)));

            using var provider = new DefaultFileProvider(root, SearchOption.TopDirectoryOnly,
                new VersionContainer(Enum.Parse<EGame>("GAME_" + version)));
            provider.Initialize();
            provider.Mount();
            var entry = provider.Files.Keys.Single(path => path.EndsWith("/SW_Streaming.uasset"));
            var wave = Assert.IsType<USoundWave>(provider.LoadPackage(entry).GetExport(0));
            var chunks = Assert.IsType<FStreamedAudioPlatformData>(wave.RunningPlatformData).Chunks;
            var source = File.ReadAllBytes(Path.Combine(fixtures, "SourceAudio", "streaming.wav"));
            var pcm = source.AsSpan(source.Length - 132300 * 2);
            foreach (var format in new[] { "audio", "wav" })
            {
                var full = AudioExport.Extract(wave, format);
                var offset = full.AsSpan().IndexOf("data"u8) + 8;
                Assert.True(full.AsSpan(offset).SequenceEqual(pcm));
            }
            var clip = AudioExport.Extract(wave, "wav", 5999);
            Assert.True(clip.AsSpan(44).SequenceEqual(pcm[..(132277 * 2)]));
            Assert.True(chunks.Length > 1 && chunks[0].AudioDataSize < clip.Length);
            chunks[^1] = null!;
            Assert.Throws<InvalidDataException>(() => AudioExport.Extract(wave, "audio"));
            chunks[^1] = chunks[0];
            Assert.Throws<InvalidDataException>(() => AudioExport.Extract(wave, "wav", 1000));
        }
        finally { directory.Delete(true); }
    }

    [Fact]
    public void NonPcmWaveDoesNotRequestAnExternalDecoder()
    {
        var pak = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Audio.pak"));
        var wave = pak.AsSpan(pak.AsSpan().IndexOf("RIFF"u8), 1644).ToArray();
        wave[20] = 2; // WAVE_FORMAT_ADPCM
        Assert.Throws<NotSupportedException>(() => AudioExport.Convert(wave, "wav", codec: "adpcm"));
        Assert.Throws<NotSupportedException>(() => AudioExport.Convert(wave, "wav", 25, "adpcm"));
    }

    [Fact]
    public void PreviewRoundsDownToWholeStereoFrames()
    {
        var pak = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Audio.pak"));
        var source = pak.AsSpan(pak.AsSpan().IndexOf("RIFF"u8), 1644).ToArray();
        BitConverter.GetBytes((short)2).CopyTo(source, 22);
        BitConverter.GetBytes(11025).CopyTo(source, 24);
        BitConverter.GetBytes(44100).CopyTo(source, 28);
        BitConverter.GetBytes((short)4).CopyTo(source, 32);
        for (short i = 0; i < 800; i++)
            BitConverter.GetBytes(i).CopyTo(source, 44 + i * 2);

        var clip = AudioExport.Convert(source, "wav", 1);
        Assert.Equal(44 + 11 * 4, clip.Length);
        Assert.Equal(source[20..36], clip[20..36]);
        Assert.Equal(source[44..88], clip[44..]);
    }

    [Fact]
    public async Task PreviewExplainsAudioLimits()
    {
        Assert.Contains("--duration-ms", await Success("help", "preview"));
        var schema = JsonLine(await Success("schema", "preview"));
        Assert.Contains("durationMs", schema.GetProperty("result").GetRawText());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PreviewSingleTrack(bool independent)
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
        async Task<string> Track(string name) =>
            (await Check(0, null, "search", name, "--kind", "file"))[0].GetProperty("id").GetString()!;

        try
        {
            File.WriteAllText(profile, """{"game":"GAME_UE4_27","root":"data"}""");
            File.Copy(Path.Combine(AppContext.BaseDirectory, "Audio.pak"), Path.Combine(root.FullName, "Audio.pak"));
            var package = (await Check(0, null, "search", "Pulse"))[0].GetProperty("id").GetString()!;
            var sound = (await Check(0, null, "inspect", package))[0].GetProperty("id").GetString()!;
            var click = await Track("Click");
            var ogg = await Track("Impulse");
            await Check(2, "invalid_argument", "preview", click, "--duration-ms", "0");
            await Check(2, "invalid_argument", "preview", sound, "--duration-ms", "30001");
            await Check(2, "invalid_argument", "preview", sound, "--size", "128", "--duration-ms", "10");
            await Check(2, "invalid_argument", "preview", click, ogg);
            await Check(4, "stale_id", "preview", click[..5] + new string('0', 64) + click[69..]);
            await Check(5, "decode_failed", "preview", await Track("Broken"));
            await Check(5, "unsupported", "preview", await Track("Unsupported"));
            var full = await Check(0, null, "preview", sound);
            var audio = JsonLine(await Success("schema", "preview")).GetProperty("result");
            AssertRequired(audio, full);
            AssertRequired(audio.GetProperty("modes").GetProperty("audio"), full);
            var shortOgg = await Check(0, null, "preview", ogg, "--duration-ms", "30000");
            Assert.Equal(800, shortOgg.GetProperty("frames").GetInt32());
            Assert.Equal(100, full.GetProperty("durationMs").GetDouble());
            var path = full.GetProperty("path").GetString()!;
            Assert.Equal(Path.Combine(config, "Cue4X", "cache", "previews"), Path.GetDirectoryName(path));
            Assert.Equal(1644, new FileInfo(path).Length);
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddDays(-2));
            var keep = Path.Combine(Path.GetDirectoryName(path)!, "user.wav");
            File.Copy(path, keep);
            File.SetLastWriteTimeUtc(keep, DateTime.UtcNow.AddDays(-2));
            foreach (var id in new[] { click, ogg, sound })
            {
                var clip = await Check(0, null, "preview", id, "--duration-ms", "25");
                Assert.Equal(id, clip.GetProperty("id").GetString());
                Assert.Equal(25, clip.GetProperty("durationMs").GetDouble());
                Assert.Equal(200, clip.GetProperty("frames").GetInt32());
                Assert.Equal(8000, clip.GetProperty("sampleRateHz").GetInt32());
                Assert.Equal(1, clip.GetProperty("channels").GetInt32());
                var bytes = File.ReadAllBytes(clip.GetProperty("path").GetString()!);
                Assert.Equal(444, bytes.Length);
                Assert.True(bytes.AsSpan().StartsWith("RIFF"u8));
                Assert.True(bytes.AsSpan(8, 8).SequenceEqual("WAVEfmt "u8));
                Assert.Equal(436, BitConverter.ToInt32(bytes, 4));
                Assert.Equal(1, BitConverter.ToInt16(bytes, 20));
                Assert.Equal(1, BitConverter.ToInt16(bytes, 22));
                Assert.Equal(8000, BitConverter.ToInt32(bytes, 24));
                Assert.Equal(16, BitConverter.ToInt16(bytes, 34));
                Assert.Equal(400, BitConverter.ToInt32(bytes, 40));
                Assert.True(BitConverter.ToInt16(bytes, 44) > 1000);
            }
            Assert.False(File.Exists(path));
            Assert.True(File.Exists(keep));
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
    public async Task BitmapFilesRoundTripAcrossProcesses(bool independent)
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
            File.WriteAllText(Path.Combine(root.FullName, "Mark.svg"),
                """<svg xmlns="http://www.w3.org/2000/svg" width="40" height="20"><path fill="#ff0000" d="M0 0H20V20H0Z"/></svg>""");
            File.WriteAllText(Path.Combine(root.FullName, "Link.svg"), """<svg><image href="file:///missing"/></svg>""");
            File.WriteAllText(Path.Combine(root.FullName, "Bad.svg"), "<svg>");
            File.WriteAllText(profile, """{"game":"GAME_UE4_27","root":"data"}""");
            foreach (var file in Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "Fixtures"), "*.pak"))
                File.Copy(file, Path.Combine(root.FullName, Path.GetFileName(file)));
            File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "preview", "Preview.pak"),
                Path.Combine(root.FullName, "Preview.pak"));
            using var pattern = new Image<Rgba32>(32, 16, new Rgba32(210, 30, 10));
            pattern[0, 0] = new Rgba32(10, 50, 220, 90);
            pattern.SaveAsPng(Path.Combine(root.FullName, "Alpha.png"));
            pattern.SaveAsBmp(Path.Combine(root.FullName, "Bottom.bmp"));
            pattern.SaveAsJpeg(Path.Combine(root.FullName, "Photo.JPG"));
            pattern.SaveAsJpeg(Path.Combine(root.FullName, "Long.jpeg"));
            File.WriteAllText(Path.Combine(root.FullName, "Broken.png"), "broken");
            File.Copy(Path.Combine(root.FullName, "Bottom.bmp"), Path.Combine(root.FullName, "Wrong.jpg"));
            var huge = File.ReadAllBytes(Path.Combine(root.FullName, "Bottom.bmp"));
            BitConverter.GetBytes(8193).CopyTo(huge, 18);
            File.WriteAllBytes(Path.Combine(root.FullName, "Huge.bmp"), huge);
            var shield = await ObjectId("Shield", 1);
            async Task<string> Find(string name) =>
                (await Check(0, null, "search", name, "--kind", "file"))[0].GetProperty("id").GetString()!;
            var alpha = await Find("Alpha.png");
            var broken = await Find("Broken.png");
            var mark = await Find("Mark.svg");
            var vector = await Check(0, null, "preview", mark);
            using (var raster = Image.Load<Rgba32>(vector.GetProperty("path").GetString()!))
            {
                Assert.Equal(new Size(512, 512), raster.Size);
                Assert.Equal(new Rgba32(255, 0, 0), raster[30, 200]);
                Assert.Equal((byte)0, raster[300, 30].A);
                Assert.Equal((byte)0, raster[30, 300].A);
            }
            var source = (await Check(0, null, "export", mark, "--format", "raw", "--output", "source"))[0];
            Assert.Equal(File.ReadAllBytes(Path.Combine(root.FullName, "Mark.svg")), File.ReadAllBytes(source.GetProperty("path").GetString()!));
            await Check(5, "unsupported", "preview", await Find("Link.svg"));
            await Check(5, "decode_failed", "preview", await Find("Bad.svg"));
            var grid = await Check(0, null, "preview", alpha, mark, "--size", "64");
            Assert.Equal(mark, grid.GetProperty("items")[1].GetProperty("id").GetString());
            Assert.Equal(2, grid.GetProperty("items")[1].GetProperty("number").GetInt32());
            foreach (var id in new[] { alpha, await Find("Bottom.bmp"), await Find("Photo.JPG"), await Find("Long.jpeg") })
            {
                var page = await Check(0, null, "preview", id);
                using var image = Image.Load<Rgba32>(page.GetProperty("path").GetString()!);
                Assert.Equal(new Size(32, 16), image.Size);
                Assert.InRange(image[31, 15].R, (byte)200, (byte)220);
                if (id == alpha) Assert.Equal(pattern[0, 0], image[0, 0]);
                else if (id.EndsWith(".bmp")) Assert.Equal((byte)220, image[0, 0].B);
                var row = (await Check(0, null, "export", id, "--format", "png", "--output", "out"))[0];
                using var saved = Image.Load<Rgba32>(row.GetProperty("path").GetString()!);
                Assert.Equal(image[0, 0], saved[0, 0]);
            }
            foreach (var format in new[] { "jpeg", "webp", "tga" })
            {
                var row = (await Check(0, null, "export", alpha, "--format", format, "--output", "out"))[0];
                using var image = Image.Load<Rgba32>(row.GetProperty("path").GetString()!);
                Assert.Equal(pattern.Size, image.Size);
                Assert.InRange(image[31, 15].R, (byte)200, (byte)220);
                if (format != "jpeg") Assert.Equal(pattern[0, 0], image[0, 0]);
            }
            var raw = (await Check(0, null, "export", alpha, "--format", "raw", "--output", "raw"))[0];
            Assert.Equal(File.ReadAllBytes(Path.Combine(root.FullName, "Alpha.png")), File.ReadAllBytes(raw.GetProperty("path").GetString()!));
            await Check(2, "invalid_argument", "export", alpha, "--format", "png", "--mip", "0", "--output", "bad");
            await Check(5, "unsupported", "preview", alpha, "--duration-ms", "50");
            await Check(5, "decode_failed", "preview", broken);
            await Check(5, "unsupported", "preview", await Find("Wrong.jpg"));
            await Check(5, "unsupported", "preview", await Find("Huge.bmp"));
            await Check(5, "decode_failed", "export", broken, "--format", "png", "--output", "out");
            Assert.False(File.Exists(Path.Combine(directory.FullName, "out", "Broken.png")));
            var sheet = await Check(6, "partial", "preview", shield, broken, alpha, "--size", "64");
            var preview = JsonLine(await Success("schema", "preview")).GetProperty("result");
            var imageMode = preview.GetProperty("modes").GetProperty("image");
            AssertRequired(preview, sheet);
            AssertRequired(imageMode, sheet);
            AssertRequired(imageMode, sheet.GetProperty("items")[0], "success");
            AssertRequired(imageMode, sheet.GetProperty("items")[1], "failure");
            var items = sheet.GetProperty("items");
            Assert.Equal(alpha, items[2].GetProperty("id").GetString());
            Assert.Equal(3, items[2].GetProperty("number").GetInt32());
            var mixed = await Check(6, "partial", "export", shield, alpha, "--format", "png", "--output", "out");
            var receipt = JsonLine(await Success("schema", "export")).GetProperty("result").GetProperty("modes").GetProperty("receipt");
            AssertRequired(receipt, mixed[0], "success");
            AssertRequired(receipt, mixed[1], "failure");
            Assert.True(mixed[0].GetProperty("written").GetBoolean());
            Assert.Equal("output_exists", mixed[1].GetProperty("code").GetString());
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
            await Check(2, "invalid_argument", "preview", shield, "--size", "64", "--duration-ms", "100");
            await Check(2, "invalid_argument", "preview", "bad");
            await Check(2, "invalid_argument", ["preview", .. Enumerable.Repeat(badge, 17)]);
            await Check(3, "not_found", "preview", "--strict", badge, shield[..^1] + "2");
            await Check(4, "stale_id", "preview", "--strict", shield, shield[..4] + new string('0', 64) + shield[68..]);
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
            Assert.Contains("Inspect", items[1].GetProperty("hint").GetString());
            Assert.DoesNotContain("vgmstream", sheet.GetRawText());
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

            if (!independent) await Run(["daemon", "stop"], config: config);
            File.WriteAllText(Path.Combine(root.FullName, "Broken.pak"), "broken");
            var failed = await Run(independent ? ["preview", shield, "--strict", "--no-daemon"] : ["preview", shield, "--strict"],
                directory.FullName, config, profile);
            Assert.Equal(5, failed.Exit);
            Assert.Empty(failed.Stdout);
            var error = JsonLine(failed.Stderr);
            Assert.Equal("mount_failed", error.GetProperty("code").GetString());
            Assert.Equal(1, error.GetProperty("unavailable").GetInt32());
            Assert.Contains("info", error.GetProperty("hint").GetString());
            Assert.DoesNotContain("vgmstream", failed.Stderr);
            Assert.DoesNotContain("radadec", failed.Stderr);
            var current = (await Check(6, "partial", "search", "Shield"))[0].GetProperty("id").GetString()!;
            var fresh = (await Check(6, "partial", "inspect", current))[1].GetProperty("id").GetString()!;
            Assert.NotEqual(shield, fresh);
            var partial = await Check(6, "partial", "preview", shield, fresh[..^1] + "9", fresh);
            Assert.Equal(1, partial.GetProperty("unavailable").GetInt32());
            var cells = partial.GetProperty("items");
            var change = cells[0].GetProperty("mountChange");
            Assert.Equal(shield.Split(':')[1], change.GetProperty("previousVersion").GetString());
            Assert.Equal(fresh.Split(':')[1], change.GetProperty("currentVersion").GetString());
            Assert.Equal("stale_id", cells[0].GetProperty("code").GetString());
            Assert.Equal("not_found", cells[1].GetProperty("code").GetString());
            Assert.Equal(3, cells[2].GetProperty("number").GetInt32());
            Assert.True(File.Exists(partial.GetProperty("path").GetString()));
            var files = await Check(6, "partial", "export", shield, fresh, "--format", "png", "--output", "usable");
            Assert.Equal("stale_id", files[0].GetProperty("code").GetString());
            Assert.True(File.Exists(files[1].GetProperty("path").GetString()));
            await Check(5, "mount_failed", "export", fresh, "--strict", "--format", "png", "--output", "strict");
            if (!independent)
            {
                foreach (var strict in new[] { false, true })
                {
                    var destination = strict ? "queued-strict" : "queued";
                    string[] args = ["export", fresh, "--async", "--format", "png", "--output", destination];
                    var submit = await Run(strict ? [.. args, "--strict"] : args, directory.FullName, config, profile);
                    Assert.Equal(0, submit.Exit);
                    Assert.Empty(submit.Stderr);
                    var job = JsonLine(submit.Stdout).GetProperty("id").GetString()!;
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                    while (true)
                    {
                        var status = await Run(["jobs", "status", job], directory.FullName, config, profile);
                        Assert.Equal(0, status.Exit);
                        Assert.Empty(status.Stderr);
                        var state = JsonLine(status.Stdout).GetProperty("state").GetString();
                        if (state is "completed" or "failed")
                        {
                            Assert.Equal(strict ? "failed" : "completed", state);
                            break;
                        }
                        await Task.Delay(50, timeout.Token);
                    }
                    if (strict)
                    {
                        await Check(5, "mount_failed", "jobs", "result", job);
                        Assert.False(Directory.Exists(Path.Combine(directory.FullName, destination)));
                    }
                    else
                    {
                        var results = await Check(6, "partial", "jobs", "result", job);
                        Assert.True(File.Exists(results[0].GetProperty("path").GetString()));
                    }
                }
            }
            Assert.False(Directory.Exists(Path.Combine(directory.FullName, "strict")));
        }
        finally
        {
            if (!independent && OperatingSystem.IsWindows()) await Run(["daemon", "stop"], config: config);
            directory.Delete(true);
        }
    }
    [Theory]
    [InlineData("UE5_8", true)]
    [InlineData("UE6_0", false)]
    public async Task CompressedWaves(string version, bool independent)
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var profile = Path.Combine(directory.FullName, "demo.json");
            var config = directory.CreateSubdirectory("config").FullName;
            var root = directory.CreateSubdirectory("data");
            File.WriteAllText(profile, $$"""{"game":"GAME_{{version}}","root":"data"}""");
            var tagged = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,
                "../../../../../external/CUE4Parse/CUE4Parse.Tests/Fixtures", version, "IoStore", "Tagged"));
            foreach (var file in Directory.GetFiles(tagged, "global.u*").Concat(
                Directory.GetFiles(Path.Combine(tagged, "Uncompressed"), "*.u*")))
                File.Copy(file, Path.Combine(root.FullName, Path.GetFileName(file)));

            using var provider = new DefaultFileProvider(root, SearchOption.TopDirectoryOnly,
                new VersionContainer(Enum.Parse<EGame>("GAME_" + version)));
            provider.Initialize();
            provider.Mount();
            Task<(int Exit, string Stdout, string Stderr)> Invoke(params string[] args) =>
                Run(independent ? [.. args, "--no-daemon"] : args, directory.FullName, config, profile,
                    Path.Combine(config, "vgmstream-cli.exe"), Path.Combine(config, "radadec.exe"));

            async Task<JsonElement> Check(params string[] args)
            {
                var result = await Invoke(args);
                Assert.True(result.Exit == 0, result.Stderr);
                Assert.Empty(result.Stderr);
                return JsonLine(result.Stdout).GetProperty("items")[0];
            }
            foreach (var name in new[] { "ADPCM", "BinkAudio", "Opus", "PlatformSpecific", "ProjectDefined", "RADAudio" })
            {
                var asset = "SW_Format_" + name;
                var package = (await Check("search", asset)).GetProperty("id").GetString()!;
                var id = (await Check("inspect", package)).GetProperty("id").GetString()!;
                var wave = Assert.IsType<USoundWave>(provider.LoadPackage(provider.Files.Keys.Single(
                    path => path.EndsWith("/" + asset + ".uasset"))).GetExport(0));
                var codec = name switch
                {
                    "ADPCM" => "ADPCM",
                    "BinkAudio" => "BINKA",
                    "Opus" => "OPUS",
                    "RADAudio" => "RADA",
                    _ => "OGG"
                };
                Assert.Equal(codec, wave.RunningPlatformData!.AudioFormat.Text.Split('_')[0]);
                var expected = wave.RunningPlatformData.Chunks.SelectMany(chunk =>
                    chunk.BulkData.Data!.Take(chunk.AudioDataSize)).ToArray();
                var item = await Check("export", id, "--format", "audio", "--output", name);
                Assert.Equal(expected, File.ReadAllBytes(item.GetProperty("path").GetString()!));
                if (codec is "BINKA" or "OPUS" or "RADA")
                {
                    var error = codec == "RADA" ? "radadec_missing" : "vgmstream_missing";
                    var failed = await Invoke("preview", id, "--duration-ms", "25");
                    Assert.Equal(5, failed.Exit);
                    Assert.Empty(failed.Stdout);
                    Assert.Equal(error, JsonLine(failed.Stderr).GetProperty("code").GetString());
                    Assert.DoesNotContain(codec == "RADA" ? "vgmstream" : "radadec", failed.Stderr);
                    var batch = await Invoke("export", id, "--format", "wav", "--output", name + "Wave");
                    Assert.Equal(5, batch.Exit);
                    Assert.Empty(batch.Stdout);
                    Assert.Equal(error, JsonLine(batch.Stderr).GetProperty("code").GetString());
                }
                else
                {
                    Assert.True(expected.AsSpan().StartsWith(codec == "OGG" ? "OggS"u8 : "RIFF"u8));
                    var converted = await Check("export", id, "--format", "wav", "--output", name + "Wave");
                    var full = File.ReadAllBytes(converted.GetProperty("path").GetString()!);
                    var preview = await Invoke("preview", id, "--duration-ms", "25");
                    Assert.True(preview.Exit == 0, preview.Stderr);
                    Assert.Empty(preview.Stderr);
                    var clip = JsonLine(preview.Stdout);
                    var frames = BitConverter.ToInt32(full, 24) / 40;
                    Assert.Equal(frames, clip.GetProperty("frames").GetInt32());
                    var pcm = File.ReadAllBytes(clip.GetProperty("path").GetString()!)[44..];
                    Assert.Equal(frames * BitConverter.ToInt16(full, 32), pcm.Length);
                    if (codec == "ADPCM") Assert.Equal(expected, full);
                    var offset = full.AsSpan().IndexOf("data"u8) + 8;
                    Assert.Equal(full[offset..(offset + pcm.Length)], pcm);
                    Assert.Contains(pcm, sample => sample != 0);
                }
            }
        }
        finally
        {
            if (!independent && OperatingSystem.IsWindows()) await Run(["daemon", "stop"]);
            directory.Delete(true);
        }
    }
}
