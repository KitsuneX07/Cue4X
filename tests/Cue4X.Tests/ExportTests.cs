using System.Text.Json;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Xunit;

namespace Cue4X.Tests;

public sealed class ExportTests(CliHost host) : CliTestBase(host)
{
    [Fact]
    public void PartialMountPreflightUsesCurrentSelections()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var root = directory.CreateSubdirectory("data");
            var output = Path.Combine(directory.FullName, "published");
            File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Base.pak"), Path.Combine(root.FullName, "Base.pak"));
            File.WriteAllText(Path.Combine(root.FullName, "Broken.pak"), "broken");
            var profile = new Cue4X.Core.LocalProfile(root.FullName, "GAME_UE4_27",
                new CUE4Parse.UE4.Versions.VersionContainer(CUE4Parse.UE4.Versions.EGame.GAME_UE4_27), null, null);
            using var mount = Cue4X.Core.GameMount.Open(profile);
            var index = new Cue4X.Core.ResourceIndex(mount);
            var id = index.Entries.First(entry => entry.Id.IsPackage).Id.ToString();
            var query = new Cue4X.Cli.Export.Query([id], output, false, "raw", null);
            Assert.Equal("mount_failed", (query with { Strict = true }).Run(profile, mount, () => index).Error);
            Assert.False(Directory.Exists(output));
            var manifest = query with { Batch = true };
            using var stop = new CancellationTokenSource();
            stop.Cancel();
            var canceled = manifest.Run(profile, mount, () => index, stop.Token);
            Assert.Equal("canceled", canceled.Error);
            Assert.Null(canceled.Items);
            Assert.False(Directory.Exists(output));
            var collision = (query with { Ids = [id, id] }).Run(profile, mount, () => index);
            Assert.Equal("invalid_argument", collision.Error);
            Assert.False(Directory.Exists(output));
            var stale = id[..4] + new string('0', 64) + id[68..];
            var result = (query with { Ids = [stale, id] }).Run(profile, mount, () => index);
            Assert.Equal(1, result.Unavailable);
            Assert.Equal("stale_id", result.Items![0].Code);
            Assert.Equal(index.Version, result.Items[0].MountChange!.CurrentVersion);
            var receipt = result.Items[1];
            Assert.True(receipt.Written);
            Assert.True(File.Exists(receipt.Path));

            using var interrupt = new CancellationTokenSource();
            var report = Path.Combine(directory.FullName, "report.jsonl");
            var interrupted = (manifest with { Manifest = report, Directory = output + "-interrupted", Ids = [id, id] })
                .Run(profile, mount, () => index, interrupt.Token, _ => interrupt.Cancel());
            Assert.Single(interrupted.Items!);
            var lines = File.ReadAllLines(report);
            Assert.Equal(2, lines.Length);
            Assert.Equal("canceled", JsonSerializer.Deserialize<JsonElement>(lines[1]).GetProperty("code").GetString());
            var blocked = Path.Combine(directory.FullName, "blocked.jsonl");
            var lost = (manifest with { Manifest = blocked, Directory = output + "-lost" })
                .Run(profile, mount, () => index, default, _ => Directory.CreateDirectory(blocked));
            Assert.Equal("io_error", lost.Error);
            Assert.True(File.Exists(Assert.Single(lost.Items!).Path));

        }
        finally
        {
            directory.Delete(true);
        }
    }

    [Theory]
    [InlineData("unsupported", "material", "Texture2D")]
    [InlineData("stale_id", "png", "search")]
    [InlineData("not_found", null, "inspect")]
    [InlineData("decode_failed", "wav", "preset")]
    [InlineData("mount_failed", null, "info")]
    [InlineData("partial", "png", "code")]
    public void ConversionHintsFollowEvidence(string code, string? format, string expected)
    {
        var error = Cli.ConversionError.Describe(code, format);
        Assert.Contains(expected, error.Hint);
        Assert.DoesNotContain("vgmstream", error.Hint);
        Assert.DoesNotContain("radadec", error.Hint);
        Assert.DoesNotContain("mapping", error.Hint);
    }

    [Fact]
    public async Task TextureExportDiscovery()
    {
        var schema = JsonLine(await Success("schema", "export"));
        var conversions = schema.GetProperty("conversions").EnumerateArray().Select(item => item.GetString());
        var formats = schema.GetProperty("result").GetProperty("modes").GetProperty("object").GetProperty("formats");
        foreach (var type in formats.EnumerateObject())
            Assert.All(type.Value.EnumerateArray(), format => Assert.Contains(format.GetString(), conversions));
        Assert.Contains("wav", formats.GetProperty("SoundWave").EnumerateArray().Select(value => value.GetString()));
        Assert.DoesNotContain("hdr", formats.GetProperty("TextureCube").EnumerateArray().Select(value => value.GetString()));
        var help = await Success("help", "export");
        foreach (var format in new[] { "png", "jpeg", "webp", "tga" })
        {
            Assert.Contains(format, conversions);
            Assert.Contains(format, help);
        }
        var quality = schema.GetProperty("options").EnumerateArray().Single(o => o.GetProperty("name").GetString() == "--quality");
        Assert.Equal("integer", quality.GetProperty("type").GetString());
        Assert.Contains("--quality", help);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ExportJsonPreservesSlotsAndTables(bool independent)
    {
        var directory = Directory.CreateTempSubdirectory();
        var profile = Path.Combine(directory.FullName, "demo.json");
        var config = directory.CreateSubdirectory("config").FullName;
        var root = directory.CreateSubdirectory("data");
        var output = Path.Combine(directory.FullName, "out");
        async Task<JsonElement> Check(int exit, string? code, params string[] args)
        {
            var result = await Run(independent ? [.. args, "--no-daemon"] : args, directory.FullName, config, profile);
            Assert.True(result.Exit == exit, result.Stderr);
            if (code == null) Assert.Empty(result.Stderr);
            else Assert.Equal(code, JsonLine(result.Stderr).GetProperty("code").GetString());
            if (code == "stale_id")
            {
                var change = JsonLine(result.Stderr).GetProperty("mountChange");
                Assert.Equal(new string('0', 64), change.GetProperty("previousVersion").GetString());
                Assert.Equal((args[1] == "--strict" ? args[2] : args[1]).Split(':')[1], change.GetProperty("currentVersion").GetString());
            }
            if (exit is 0 or 6) return JsonLine(result.Stdout).GetProperty("items");
            Assert.Empty(result.Stdout);
            return default;
        }
        async Task<string> ObjectId(string name, int slot)
        {
            var package = (await Check(0, null, "search", name))[0].GetProperty("id").GetString()!;
            return (await Check(0, null, "inspect", package))[slot].GetProperty("id").GetString()!;
        }

        JsonElement Read(JsonElement item)
        {
            var bytes = File.ReadAllBytes(item.GetProperty("path").GetString()!);
            Assert.Equal(bytes.LongLength, item.GetProperty("bytes").GetInt64());
            Assert.False(item.TryGetProperty("objects", out _));
            return JsonSerializer.Deserialize<JsonElement>(bytes).GetProperty("objects");
        }

        try
        {
            File.WriteAllText(profile, """{"game":"GAME_UE4_27","root":"data"}""");
            var fixtures = Path.Combine(AppContext.BaseDirectory, "Fixtures");
            foreach (var file in new[] { "Base.pak", "Base_1_P.pak", "tables/Tables.pak" })
                File.Copy(Path.Combine(fixtures, file), Path.Combine(root.FullName, Path.GetFileName(file)));
            var package = (await Check(0, null, "search", "Shield"))[0].GetProperty("id").GetString()!;
            File.WriteAllLines(Path.Combine(directory.FullName, "ids.txt"), [package, .. Enumerable.Repeat(package, 20)]);
            var batch = await Check(6, "partial", "export", "--ids-file", "ids.txt", "--format", "json", "--output", "many");
            Assert.Equal(21, batch.GetArrayLength());
            Assert.True(batch[0].GetProperty("written").GetBoolean());
            Assert.All(batch.EnumerateArray().Skip(1), item => Assert.False(item.GetProperty("written").GetBoolean()));
            await Check(2, "invalid_argument", "export", "--strict", "--ids-file", "ids.txt", "--format", "json", "--output", "duplicates");
            Assert.False(Directory.Exists(Path.Combine(directory.FullName, "duplicates")));
            var folder = package.Split(':')[1] + ":Fixture/Content";
            var tree = await Check(0, null, "export", "--folder", folder, "--format", "raw", "--output", "tree");
            Assert.Contains(tree.EnumerateArray(), item => item.GetProperty("id").GetString() == package);
            if (!independent)
            {
                var submitted = await Run(["export", "--ids-file", "ids.txt", "--format", "json", "--output", "queued", "--async"], directory.FullName, config, profile);
                Assert.Equal(0, submitted.Exit);
                Assert.Empty(submitted.Stderr);
                var job = JsonLine(submitted.Stdout).GetProperty("id").GetString()!;
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                while (true)
                {
                    var status = await Run(["jobs", "status", job], directory.FullName, config, profile);
                    var state = JsonLine(status.Stdout).GetProperty("state").GetString();
                    if (state == "completed") break;
                    Assert.True(state is "queued" or "running", status.Stdout);
                    await Task.Delay(50, timeout.Token);
                }
                var page = await Run(["jobs", "result", job, "--limit", "1"], directory.FullName, config, profile);
                Assert.Equal(6, page.Exit);
                Assert.Equal("partial", JsonLine(page.Stderr).GetProperty("code").GetString());
                var first = JsonLine(page.Stdout);
                Assert.True(File.Exists(first.GetProperty("items")[0].GetProperty("path").GetString()));
                var rest = await Check(6, "partial", "jobs", "result", job, "--cursor", first.GetProperty("resultNext").GetString()!);
                Assert.Equal(20, rest.GetArrayLength());
                Assert.Equal("invalid_argument", rest[0].GetProperty("code").GetString());
                Assert.Contains("duplicate", rest[0].GetProperty("hint").GetString());
                var filtered = await Run(["jobs", "result", job, "--failed", "--limit", "7"], directory.FullName, config, profile);
                Assert.Equal(6, filtered.Exit);
                Assert.Equal("partial", JsonLine(filtered.Stderr).GetProperty("code").GetString());
                var failures = JsonLine(filtered.Stdout);
                Assert.True(failures.GetProperty("partial").GetBoolean());
                var next = failures.GetProperty("resultNext").GetString()!;
                await Check(2, "invalid_cursor", "jobs", "result", job, "--cursor", next);
                var tail = await Check(6, "partial", "jobs", "result", job, "--failed", "--cursor", next);
                Assert.Equal(rest.EnumerateArray().Select(item => item.GetRawText()),
                    failures.GetProperty("items").EnumerateArray().Concat(tail.EnumerateArray()).Select(item => item.GetRawText()));
            }
            var limit = Path.Combine(directory.FullName, "limit.txt");
            File.WriteAllLines(limit, Enumerable.Repeat(package, 100));
            var full = await Check(6, "partial", "export", "--ids-file", "limit.txt", "--format", "json", "--output", "full");
            Assert.Equal(100, full.GetArrayLength());
            Assert.True(full[0].GetProperty("written").GetBoolean());
            File.WriteAllLines(limit, Enumerable.Repeat(package, 431));
            var many = await Check(6, "partial", "export", "--ids-file", "limit.txt", "--format", "json", "--output", "bulk", "--manifest", "rows.jsonl");
            Assert.Equal(431, many.GetArrayLength());
            var manifestRows = File.ReadLines(Path.Combine(directory.FullName, "rows.jsonl")).Select(line => JsonSerializer.Deserialize<JsonElement>(line)).ToArray();
            Assert.Equal(431, manifestRows.Length);
            Assert.Equal(package, manifestRows[0].GetProperty("id").GetString());
            Assert.True(File.Exists(manifestRows[0].GetProperty("path").GetString()));
            Assert.Equal("invalid_argument", manifestRows[^1].GetProperty("code").GetString());
            string[] compactArgs = ["export", "--ids-file", "limit.txt", "--format", "json", "--output", "compact",
                "--manifest", "compact.jsonl", "--summary"];
            if (independent) compactArgs = [.. compactArgs, "--no-daemon"];
            var compact = await Run(compactArgs, directory.FullName, config, profile);
            Assert.Equal(6, compact.Exit);
            Assert.Equal("partial", JsonLine(compact.Stderr).GetProperty("code").GetString());
            var summary = JsonLine(compact.Stdout);
            Assert.Equal(1, summary.GetProperty("succeeded").GetInt32());
            Assert.Equal(430, summary.GetProperty("failed").GetInt32());
            Assert.Equal(430, summary.GetProperty("errors").GetProperty("invalid_argument").GetInt32());
            var compactRows = File.ReadAllLines(summary.GetProperty("manifest").GetString()!);
            Assert.Equal(431, compactRows.Length);
            Assert.Equal(new FileInfo(JsonSerializer.Deserialize<JsonElement>(compactRows[0]).GetProperty("path").GetString()!).Length, summary.GetProperty("bytes").GetInt64());
            var rejected = await Run(["export", "--ids-file", "limit.txt", "--format", "json", "--output", "bulk", "--manifest", "retry.jsonl",
                "--summary", "--no-daemon"], directory.FullName, config, profile);
            Assert.Equal(4, rejected.Exit);
            Assert.Equal("output_exists", JsonLine(rejected.Stderr).GetProperty("code").GetString());
            Assert.Equal(431, JsonLine(rejected.Stdout).GetProperty("failed").GetInt32());
            await Check(2, "invalid_argument", "export", package, "--format", "json", "--output", "blocked", "--summary");
            await Check(4, "output_exists", "export", package, "--format", "json", "--output", "blocked", "--manifest", "rows.jsonl");
            Assert.False(Directory.Exists(Path.Combine(directory.FullName, "blocked")));
            await Check(2, "invalid_argument", "export", package, "--format", "json", "--output", "blocked", "--manifest", "data/unsafe.jsonl");
            await Check(0, null, "export", package, "--format", "json", "--output", "allowed", "--manifest", "rows.jsonl", "--overwrite");
            Assert.Single(File.ReadLines(Path.Combine(directory.FullName, "rows.jsonl")));
            File.WriteAllLines(limit, Enumerable.Repeat(package, 10001));
            await Check(2, "invalid_argument", "export", "--ids-file", "limit.txt", "--format", "json", "--output", "oversized");
            Assert.False(Directory.Exists(Path.Combine(directory.FullName, "oversized")));

            var shield = await ObjectId("Shield", 1);
            File.WriteAllLines(Path.Combine(directory.FullName, "slots.txt"), [shield, shield[..^1] + "999"]);
            var slots = await Check(6, "partial", "export", "--ids-file", "slots.txt", "--format", "png", "--output", "slots");
            Assert.True(slots[0].GetProperty("written").GetBoolean());
            Assert.Equal("not_found", slots[1].GetProperty("code").GetString());
            Assert.Contains("inspect", slots[1].GetProperty("hint").GetString());
            Assert.DoesNotContain("vgmstream", slots.GetRawText());
            var records = await ObjectId("Records", 0);
            var labels = await ObjectId("Labels", 0);
            var damaged = await ObjectId("Damaged", 0);
            var corrupt = await ObjectId("Corrupt", 0);
            string[] options = ["--format", "json", "--output", "out"];
            await Check(3, "not_found", ["export", "--strict", package, shield[..^1] + "2", ..options]);
            await Check(2, "invalid_argument", ["export", package, package, ..options]);
            await Check(2, "invalid_argument", ["export", package, "--format", "json", "--output", "data"]);
            await Check(4, "stale_id", ["export", "--strict", package, shield[..4] + new string('0', 64) + shield[68..], ..options]);
            Assert.False(Directory.Exists(output));
            await Check(5, "decode_failed", ["export", damaged, ..options]);
            await Check(5, "decode_failed", ["export", corrupt, ..options]);
            var selectionBatch = await Check(6, "partial", ["export", shield[..^1] + "2", package, damaged, "--format", "json", "--output", "selectionBatch"]);
            Assert.Equal("not_found", selectionBatch[0].GetProperty("code").GetString());
            Assert.True(File.Exists(selectionBatch[1].GetProperty("path").GetString()));
            Assert.Equal("decode_failed", selectionBatch[2].GetProperty("code").GetString());
            var items = await Check(0, null, ["export", package, shield, records, labels, ..options]);
            var objects = Read(items[0]);
            Assert.Equal(2, objects.GetArrayLength());
            Assert.Equal(objects[0].GetProperty("name").GetString(), objects[1].GetProperty("name").GetString());
            var single = Assert.Single(Read(items[1]).EnumerateArray());
            Assert.Equal(objects[1].GetRawText(), single.GetRawText());
            Assert.Equal(shield, single.GetProperty("id").GetString());
            var tags = single.GetProperty("properties");
            Assert.Equal("Score", tags[0].GetProperty("name").GetString());
            Assert.Equal("Score", tags[1].GetProperty("name").GetString());
            Assert.Equal(51, tags[1].GetProperty("value").GetInt32());
            Assert.Equal(shield[..^1] + "0", tags[2].GetProperty("value").GetProperty("id").GetString());
            var rows = Read(items[2])[0].GetProperty("table").GetProperty("rows");
            Assert.Equal("Second", rows[1].GetProperty("name").GetString());
            Assert.Equal(72, rows[1].GetProperty("properties")[0].GetProperty("value").GetInt32());
            var strings = Read(items[3])[0];
            var links = strings.GetProperty("properties")[0].GetProperty("children");
            Assert.Equal(9, links[0].GetProperty("children")[0].GetProperty("value").GetInt32());
            Assert.Equal(JsonValueKind.Null, links[0].GetProperty("children")[1].GetProperty("value").ValueKind);
            Assert.Equal(3, links[1].GetProperty("children")[0].GetProperty("value").GetInt32());
            Assert.Equal(119, strings.GetProperty("properties")[1].GetProperty("children")[119].GetProperty("value").GetInt32());
            var table = strings.GetProperty("table");
            Assert.Equal("Demo", table.GetProperty("tableNamespace").GetString());
            Assert.Equal(new string('A', 5000), table.GetProperty("entries")[0].GetProperty("value").GetString());
            Assert.Equal("Menu", table.GetProperty("metadata")[0].GetProperty("values")[0].GetProperty("value").GetString());
            var mixed = await Check(6, "partial", ["export", shield, damaged, "--format", "json", "--output", "retry"]);
            Assert.True(mixed[0].GetProperty("written").GetBoolean());
            Assert.Equal("decode_failed", mixed[1].GetProperty("code").GetString());
            await Check(4, "output_exists", ["export", shield, ..options]);
            var retry = await Check(0, null, ["export", shield, ..options, "--overwrite"]);
            Assert.Equal(single.GetRawText(), Read(retry[0])[0].GetRawText());
        }
        finally
        {
            if (!independent && OperatingSystem.IsWindows()) await Run(["daemon", "stop"], config: config);
            directory.Delete(true);
        }
    }

    [Fact]
    public void FolderObjectsLimit()
    {
        Assert.Equal(100, Cli.Export.Bounded(Enumerable.Range(0, 100)).Length);
        var error = Assert.Throws<Core.SelectionError>(() => Cli.Export.Bounded(Enumerable.Range(0, 101)));
        Assert.Equal("invalid_argument", error.Code);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FolderObjects(bool independent)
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
            File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Base.pak"), Path.Combine(root.FullName, "Base.pak"));
            File.Copy(Path.Combine(AppContext.BaseDirectory, "Audio.pak"), Path.Combine(root.FullName, "Audio.pak"));
            var package = (await Check(0, null, "search", "Shield"))[0].GetProperty("id").GetString()!;
            var folder = package.Split(':')[1] + ":Fixture/Content";
            var shield = await Check(0, null, "inspect", package);
            string[] images = ["export", "--folder", folder, "--format", "png", "--output", "images"];
            await Check(4, "stale_id", "export", "--folder", new string('0', 64) + folder[64..], "--format", "png", "--output", "images");
            await Check(3, "not_found", "export", "--folder", folder[..^1], "--format", "png", "--output", "images");
            Assert.False(Directory.Exists(Path.Combine(directory.FullName, "images")));
            var rows = await Check(0, null, images);
            Assert.Equal(3, rows.GetArrayLength());
            for (var i = 0; i < 2; i++)
            {
                Assert.Equal(shield[i].GetProperty("id").GetString(), rows[i + 1].GetProperty("id").GetString());
                var path = rows[i + 1].GetProperty("path").GetString()!;
                Assert.Equal(i.ToString(), Path.GetFileName(Path.GetDirectoryName(path)));
                using var image = Image.Load<Rgba32>(path);
                Assert.Equal(10 + i * 10, image[0, 0].R);
            }
            File.Delete(rows[0].GetProperty("path").GetString()!);
            JsonElement retry;
            if (independent) retry = await Check(6, "partial", images);
            else
            {
                var submitted = await Run([.. images, "--async"], directory.FullName, config, profile);
                Assert.Equal(0, submitted.Exit);
                Assert.Empty(submitted.Stderr);
                var job = JsonLine(submitted.Stdout).GetProperty("id").GetString()!;
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                while (true)
                {
                    var status = await Run(["jobs", "status", job], directory.FullName, config, profile);
                    var state = JsonLine(status.Stdout).GetProperty("state").GetString();
                    if (state == "completed") break;
                    Assert.True(state is "queued" or "running", status.Stdout);
                    await Task.Delay(50, timeout.Token);
                }
                retry = await Check(6, "partial", "jobs", "result", job);
            }
            Assert.True(retry[0].GetProperty("written").GetBoolean());
            Assert.Equal("output_exists", retry[1].GetProperty("code").GetString());
            Assert.Contains("--output", retry[1].GetProperty("hint").GetString());
            var audio = await Check(0, null, "export", "--folder", folder, "--format", "wav", "--output", "tracks");
            Assert.Equal(1, audio.GetArrayLength());
            Assert.True(File.ReadAllBytes(audio[0].GetProperty("path").GetString()!).AsSpan().StartsWith("RIFF"u8));
            await Check(3, "not_found", "export", "--folder", folder, "--format", "glb", "--output", "empty");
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
    public async Task ExportPublishesOnlyValidatedObjects(bool independent)
    {
        var directory = Directory.CreateTempSubdirectory();
        var profile = Path.Combine(directory.FullName, "demo.json");
        var config = directory.CreateSubdirectory("config").FullName;
        var root = directory.CreateSubdirectory("data");
        var output = Path.Combine(directory.FullName, "out");
        async Task<JsonElement> Check(int exit, string? code, params string[] args)
        {
            var result = await Run(independent ? [.. args, "--no-daemon"] : args, directory.FullName, config, profile);
            Assert.True(result.Exit == exit, result.Stderr);
            if (code == null) Assert.Empty(result.Stderr);
            else Assert.Equal(code, JsonLine(result.Stderr).GetProperty("code").GetString());
            if (code == "unsupported" && args.Contains("material"))
            {
                Assert.DoesNotContain("vgmstream", result.Stderr);
                Assert.DoesNotContain("radadec", result.Stderr);
                Assert.Contains("material", JsonLine(result.Stderr).GetProperty("hint").GetString());
            }
            if (exit is 0 or 6) return JsonLine(result.Stdout).GetProperty("items");
            Assert.Empty(result.Stdout);
            return default;
        }
        async Task<string> ObjectId(string name, int slot)
        {
            var package = (await Check(0, null, "search", name))[0].GetProperty("id").GetString()!;
            return (await Check(0, null, "inspect", package))[slot].GetProperty("id").GetString()!;
        }
        void Pixel(JsonElement row, string name, byte red)
        {
            var path = Path.Combine(output, name + ".png");
            Assert.True(row.GetProperty("written").GetBoolean());
            Assert.Equal(path, row.GetProperty("path").GetString());
            Assert.Equal(new FileInfo(path).Length, row.GetProperty("bytes").GetInt64());
            using var image = Image.Load<Rgba32>(path);
            Assert.Equal((1, 1), (image.Width, image.Height));
            Assert.Equal(new Rgba32(red, 2, 3, 255), image[0, 0]);
        }

        try
        {
            File.WriteAllText(profile, """{"game":"GAME_UE4_27","root":"data"}""");
            foreach (var file in Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "Fixtures"), "*.pak"))
                File.Copy(file, Path.Combine(root.FullName, Path.GetFileName(file)));
            File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "images", "Gradient.pak"),
                Path.Combine(root.FullName, "Gradient.pak"));
            var gradient = await ObjectId("Gradient", 0);
            var shield = await ObjectId("Shield", 1);
            await Check(5, "unsupported", "export", shield, "--format", "material", "--output", "out");
            var badge = await ObjectId("Badge", 0);
            string[] options = ["--format", "png", "--output", "out"];
            await Check(2, "invalid_argument", ["export", ..Enumerable.Repeat(badge, 21), ..options]);
            await Check(2, "invalid_argument", ["export", shield, shield[..^1] + "0", ..options]);
            await Check(3, "not_found", ["export", "--strict", badge, shield[..^1] + "2", ..options]);
            await Check(2, "invalid_argument", "export", badge, "--format", "png", "--output", "data/out");
            await Check(2, "invalid_argument", ["export", badge, "bad", ..options]);
            var stale = shield[..4] + new string('0', 64) + shield[68..];
            await Check(4, "stale_id", ["export", "--strict", badge, stale, ..options]);
            await Check(2, "invalid_argument", "export", badge, "--format", "png", "--output", "out/../data");
            await Check(2, "invalid_argument", "export", badge, "--format", "png", "--output", "NUL");
            await Check(2, "invalid_argument", "export", badge, "--format", "jpg", "--output", "out");
            Assert.False(Directory.Exists(output));
            Assert.False(Directory.Exists(Path.Combine(root.FullName, "out")));
            if (OperatingSystem.IsWindows())
            {
                using var junction = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe")
                {
                    ArgumentList = { "/d", "/c", "mklink", "/J", "out", "data" },
                    WorkingDirectory = directory.FullName,
                    RedirectStandardOutput = true,
                    CreateNoWindow = true,
                    UseShellExecute = false
                })!;
                await junction.WaitForExitAsync();
                Assert.Equal(0, junction.ExitCode);
                await Check(2, "invalid_argument", ["export", badge, ..options, "--overwrite"]);
                Assert.False(File.Exists(Path.Combine(root.FullName, "Badge.png")));
                Directory.Delete(output);
            }
            Directory.CreateDirectory(output);
            var blocked = Directory.CreateDirectory(Path.Combine(output, "Shield.png"));
            await Check(5, "io_error", ["export", shield, ..options]);
            Assert.Empty(Directory.GetFiles(output));
            blocked.Delete();
            var filePath = Path.Combine(output, "Badge.png");
            File.WriteAllText(filePath, "old");
            var mixed = await Check(6, "partial", ["export", badge, shield, ..options]);
            Assert.Equal("output_exists", mixed[0].GetProperty("code").GetString());
            Assert.Equal("old", File.ReadAllText(filePath));
            Pixel(mixed[1], "Shield", 50);
            await Check(4, "output_exists", ["export", badge, ..options]);
            Pixel((await Check(0, null, ["export", mixed[0].GetProperty("id").GetString()!, ..options, "--overwrite"]))[0], "Badge", 30);
            var failed = await Run(["export", shield, badge, ..options, ..independent ? new[] { "--no-daemon" } : Array.Empty<string>()],
                directory.FullName, config, profile);
            Assert.Equal(4, failed.Exit);
            Assert.Empty(failed.Stdout);
            var diagnostics = failed.Stderr.Split('\n', StringSplitOptions.RemoveEmptyEntries);
            Assert.Equal(new[] { shield, badge }, diagnostics.Select(line => JsonSerializer.Deserialize<JsonElement>(line).GetProperty("id").GetString()));
            Assert.Equal(2, Directory.GetFiles(output).Length);
            foreach (var (format, level) in new[] { ("png", -1), ("jpeg", -1), ("webp", -1), ("tga", -1),
                         ("jpeg", 80), ("webp", 80), ("jpeg", 1), ("webp", 1) })
            {
                var folder = $"image-{format}-{level}";
                string[] args = ["export", gradient, "--format", format, "--output", folder];
                if (level >= 0) args = [.. args, "--quality", level.ToString()];
                var row = (await Check(0, null, args))[0];
                var path = Path.Combine(directory.FullName, folder, format == "jpeg" ? "Gradient.jpg" : $"Gradient.{format}");
                Assert.Equal(gradient, row.GetProperty("id").GetString());
                Assert.True(row.GetProperty("written").GetBoolean());
                Assert.Equal(path, row.GetProperty("path").GetString());
                var bytes = File.ReadAllBytes(path);
                Assert.Equal(bytes.LongLength, row.GetProperty("bytes").GetInt64());
                if (format == "tga") Assert.Equal((10, 32), ((int)bytes[2], (int)bytes[16]));
                else Assert.Equal(format, Image.DetectFormat(bytes).Name.ToLowerInvariant());
                if (format == "webp")
                    Assert.Equal(level == -1 ? "VP8L" : "VP8X", System.Text.Encoding.ASCII.GetString(bytes, 12, 4));
                using var image = Image.Load<Rgba32>(bytes);
                Assert.Equal((32, 16), (image.Width, image.Height));
                for (var y = 0; y < image.Height; y++)
                for (var x = 0; x < image.Width; x++)
                {
                    var pixel = image[x, y];
                    Assert.Equal(format == "jpeg" ? 255 : Math.Min(255, x * 12), pixel.A);
                    if (pixel.A == 0) continue;
                    int tolerance = level == 1 ? 80 : format == "jpeg" || level == 80 ? 15 : 0;
                    Assert.InRange(Math.Abs(pixel.R - (60 + x * 5)), 0, tolerance);
                    Assert.InRange(Math.Abs(pixel.G - (20 + y * 8)), 0, tolerance);
                    Assert.InRange(Math.Abs(pixel.B - 40), 0, tolerance);
                }
            }
            foreach (var format in new[] { "png", "tga", "audio", "wav", "raw", "json" })
                await Check(2, "invalid_argument", "export", gradient, "--format", format, "--quality", "80", "--output", "out");
            await Check(2, "invalid_argument", "export", gradient, "--format", "jpeg", "--quality", "0", "--output", "out");
            await Check(2, "invalid_argument", "export", gradient, "--format", "webp", "--quality", "101", "--output", "out");
            string[] webp = ["--format", "webp", "--output", "image-webp--1"];
            var partial = await Check(6, "partial", ["export", gradient, shield, ..webp]);
            Assert.Equal("output_exists", partial[0].GetProperty("code").GetString());
            Assert.True(partial[1].GetProperty("written").GetBoolean());
            await Check(0, null, ["export", partial[0].GetProperty("id").GetString()!, ..webp, "--overwrite", "--quality", "100"]);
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
    public async Task ExportSingleTracks(bool independent)
    {
        var directory = Directory.CreateTempSubdirectory();
        var profile = Path.Combine(directory.FullName, "demo.json");
        var config = directory.CreateSubdirectory("config").FullName;
        var root = directory.CreateSubdirectory("data");
        var output = Path.Combine(directory.FullName, "out");
        async Task<JsonElement> Check(int exit, string? code, params string[] args)
        {
            var result = await Run(independent ? [.. args, "--no-daemon"] : args, directory.FullName, config, profile);
            Assert.True(result.Exit == exit, result.Stderr);
            if (code == null) Assert.Empty(result.Stderr);
            else Assert.Equal(code, JsonLine(result.Stderr).GetProperty("code").GetString());
            if (exit == 0 && (args[0] == "preview" || args[0] == "inspect" && args[1].StartsWith("obj:")))
                return JsonLine(result.Stdout);
            if (exit is 0 or 6) return JsonLine(result.Stdout).GetProperty("items");
            Assert.Empty(result.Stdout);
            return default;
        }
        async Task<string> Track(string name)
        {
            return (await Check(0, null, "search", name, "--kind", "file"))[0].GetProperty("id").GetString()!;
        }
        try
        {
            File.WriteAllText(profile, """{"game":"GAME_UE4_27","root":"data"}""");
            var pak = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Audio.pak"));
            File.WriteAllBytes(Path.Combine(root.FullName, "Audio.pak"), pak);
            File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "PairWave.pak"), Path.Combine(root.FullName, "PairWave.pak"));
            var package = (await Check(0, null, "search", "Pulse"))[0].GetProperty("id").GetString()!;
            var sound = (await Check(0, null, "inspect", package))[0].GetProperty("id").GetString()!;
            var click = await Track("Click");
            var ogg = await Track("Impulse");
            var broken = await Track("Broken");
            var unsupported = await Track("Unsupported");
            string[] wav = ["--format", "wav", "--output", "out"];
            await Check(2, "invalid_argument", ["export", click, "--format", "wav", "--output", "data"]);
            await Check(4, "stale_id", ["export", "--strict", click, ogg[..5] + new string('0', 64) + ogg[69..], ..wav]);
            await Check(5, "decode_failed", ["export", broken, ..wav]);
            await Check(5, "unsupported", ["export", unsupported, ..wav]);
            var duetPackage = (await Check(0, null, "search", "Duet"))[0].GetProperty("id").GetString()!;
            var duet = (await Check(0, null, "inspect", duetPackage))[0].GetProperty("id").GetString()!;
            var keys = (await Check(0, null, "inspect", duet)).GetProperty("audioFormats");
            Assert.Equal(new[] { "OGG_Alt", "PCM_Main" }, keys.Deserialize<string[]>());
            await Check(4, "ambiguous_source", ["export", duet, ..wav]);
            await Check(3, "not_found", ["export", duet, "--audio-format", "PCM", ..wav]);
            await Check(4, "ambiguous_source", "preview", duet);
            await Check(3, "not_found", "preview", duet, "--audio-format", "missing");
            Assert.False(Directory.Exists(output));
            var receipt = (await Check(0, null, ["export", duet, "--audio-format", "PCM_Main", ..wav]))[0];
            var native = File.ReadAllBytes(receipt.GetProperty("path").GetString()!);
            Assert.Equal(native.Length, receipt.GetProperty("bytes").GetInt32());
            Assert.Equal(pak.AsSpan(pak.AsSpan().IndexOf("RIFF"u8), 1644).ToArray(), native);
            var clip = await Check(0, null, "preview", duet, "--audio-format", "PCM_Main", "--duration-ms", "25");
            Assert.Equal(200, clip.GetProperty("frames").GetInt32());
            Assert.Equal(native[44..444], File.ReadAllBytes(clip.GetProperty("path").GetString()!)[44..]);
            var originalOgg = (await Check(0, null, "export", duet, "--audio-format", "OGG_Alt", "--format", "audio", "--output", "out"))[0];
            var payload = File.ReadAllBytes(originalOgg.GetProperty("path").GetString()!);
            Assert.True(payload.AsSpan().StartsWith("OggS"u8));
            Assert.True(pak.AsSpan().IndexOf(payload) >= 0);
            var rows = await Check(0, null, ["export", sound, click, ogg, ..wav]);
            Assert.Equal(3, rows.GetArrayLength());
            foreach (var row in rows.EnumerateArray())
            {
                var bytes = File.ReadAllBytes(row.GetProperty("path").GetString()!);
                Assert.Equal(1644, bytes.Length);
                Assert.Equal("RIFF", System.Text.Encoding.ASCII.GetString(bytes, 0, 4));
                Assert.Equal("WAVE", System.Text.Encoding.ASCII.GetString(bytes, 8, 4));
                Assert.Equal(1, BitConverter.ToInt16(bytes, 20));
                Assert.Equal(1, BitConverter.ToInt16(bytes, 22));
                Assert.Equal(8000, BitConverter.ToInt32(bytes, 24));
                Assert.Equal(16, BitConverter.ToInt16(bytes, 34));
                Assert.Equal(1600, BitConverter.ToInt32(bytes, 40));
                Assert.True(BitConverter.ToInt16(bytes, 44) > 1000);
            }
            await Check(4, "output_exists", ["export", click, ..wav]);
            await Check(0, null, "export", sound, click, ogg, "--format", "audio", "--output", "out");
            var original = File.ReadAllBytes(Path.Combine(output, "Click.audio"));
            Assert.Equal(original, File.ReadAllBytes(Path.Combine(output, "Pulse.audio")));
            Assert.Equal(16000, BitConverter.ToInt16(original, 44));
            Assert.True(pak.AsSpan().IndexOf(original) >= 0);
            var compressed = File.ReadAllBytes(Path.Combine(output, "Impulse.audio"));
            Assert.True(compressed.AsSpan().StartsWith("OggS"u8));
            Assert.True(pak.AsSpan().IndexOf(compressed) >= 0);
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
    public async Task RawPreservesMountedMembers(bool independent)
    {
        var directory = Directory.CreateTempSubdirectory();
        var profile = Path.Combine(directory.FullName, "demo.json");
        var config = directory.CreateSubdirectory("config").FullName;
        var root = directory.CreateSubdirectory("data");
        var output = Path.Combine(directory.FullName, "out");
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
            foreach (var file in Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "Fixtures", "raw"), "Raw*.pak"))
                File.Copy(file, Path.Combine(root.FullName, Path.GetFileName(file)));
            var package = (await Check(0, null, "search", "Set"))[0].GetProperty("id").GetString()!;
            var text = (await Check(0, null, "search", "Read.me", "--kind", "file"))[0].GetProperty("id").GetString()!;
            var solo = (await Check(0, null, "search", "Solo"))[0].GetProperty("id").GetString()!;
            var opaque = (await Check(0, null, "search", "LICENSE", "--kind", "file"))[0].GetProperty("id").GetString()!;
            string[] options = ["--format", "raw", "--output", "out"];
            await Check(2, "invalid_argument", ["export", text, package, package, .. options]);
            await Check(2, "invalid_argument", "export", package, "--format", "raw", "--output", "data");
            await Check(2, "invalid_argument", ["export", "obj" + package[3..] + "#0", .. options]);
            await Check(2, "invalid_argument", ["export", @"C:\data\Set.uasset", .. options]);
            await Check(3, "not_found", ["export", "file" + package[3..^6] + "uexp", .. options]);
            await Check(4, "stale_id", ["export", "--strict", text, package[..4] + new string('0', 64) + package[68..], .. options]);
            Assert.False(Directory.Exists(output));
            var bulk = Path.Combine(output, "Set.ubulk");
            Directory.CreateDirectory(output);
            File.WriteAllText(bulk, "occupied");
            var mixed = await Check(6, "partial", ["export", package, text, .. options]);
            Assert.Equal("output_exists", mixed[0].GetProperty("code").GetString());
            Assert.Equal("occupied", File.ReadAllText(bulk));
            Assert.False(File.Exists(Path.Combine(output, "Set.uexp")));
            File.Delete(bulk);
            var rows = await Check(0, null, ["export", package, opaque, solo, .. options]);
            var group = rows[0].GetProperty("artifacts");
            Assert.Equal(4, group.GetArrayLength());
            void Verify(JsonElement row, string name, string content)
            {
                var path = Path.Combine(output, name);
                Assert.Equal(path, row.GetProperty("path").GetString());
                Assert.Equal(new FileInfo(path).Length, row.GetProperty("bytes").GetInt64());
                Assert.Equal(System.Text.Encoding.ASCII.GetBytes(content), File.ReadAllBytes(path));
            }
            Verify(group[0], "Set.uasset", "patch");
            Verify(group[1], "Set.uexp", "exports");
            Verify(group[2], "Set.ubulk", "bulk");
            Verify(group[3], "Set.uptnl", "optional");
            Verify(rows[0], "Set.uasset", "patch");
            Verify(rows[1], "LICENSE", "opaque");
            Verify(rows[2], "Solo.uasset", "only");
            Assert.False(rows[2].TryGetProperty("artifacts", out _));
            Assert.Equal("primary", group[0].GetProperty("role").GetString());
            Assert.All(group.EnumerateArray().Skip(1), member => Assert.Equal("companion", member.GetProperty("role").GetString()));
            Verify(mixed[1], "Read.me.txt", "text");
            await Check(0, null, ["export", package, .. options, "--overwrite"]);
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
    public async Task RawPreservesStandaloneFontAndExtensionlessBytes(bool independent)
    {
        var directory = Directory.CreateTempSubdirectory();
        var profile = Path.Combine(directory.FullName, "demo.json");
        var config = directory.CreateSubdirectory("config").FullName;
        var root = directory.CreateSubdirectory("data");
        var output = Path.Combine(directory.FullName, "out");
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
        async Task<(string Id, string Path)> Find(string name)
        {
            var item = Assert.Single((await Check(0, null, "search", name, "--kind", "file")).EnumerateArray());
            Assert.Equal("Fixture/Content/" + name, item.GetProperty("path").GetString());
            Assert.Equal("file", item.GetProperty("kind").GetString());
            var id = item.GetProperty("id").GetString()!;
            Assert.StartsWith("file:", id);
            Assert.EndsWith(":Fixture/Content/" + name, id);
            return (id, item.GetProperty("path").GetString()!);
        }
        void Verify(JsonElement row, string id, string name, byte[] expected)
        {
            var path = Path.Combine(output, name);
            Assert.True(row.GetProperty("written").GetBoolean());
            Assert.Equal(id, row.GetProperty("id").GetString());
            Assert.Equal(path, row.GetProperty("path").GetString());
            Assert.Equal(expected.LongLength, row.GetProperty("bytes").GetInt64());
            Assert.False(row.TryGetProperty("artifacts", out _));
            Assert.Equal(expected, File.ReadAllBytes(path));
        }

        try
        {
            File.WriteAllText(profile, """{"game":"GAME_UE4_27","root":"data"}""");
            foreach (var file in Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "Fixtures", "raw"), "Raw*.pak"))
                File.Copy(file, Path.Combine(root.FullName, Path.GetFileName(file)));
            (string Name, byte[] Bytes)[] entries =
            [
                ("Glyphs.ufont", [0x00, 0x55, 0x46, 0x4F, 0x4E, 0x54, 0xFF, 0x80, 0x7F, 0x0D, 0x0A, 0x00]),
                ("Face.otf", [0x4F, 0x54, 0x54, 0x4F, 0x00, 0x01, 0x02, 0xFE, 0xFF, 0x80]),
                ("Text.ttf", [0x00, 0x01, 0x00, 0x00, 0x00, 0x7F, 0x80, 0xFF, 0x0D, 0x0A]),
                ("Blob", [.. Enumerable.Range(0, 256).Select(value => (byte)value)]),
                ("Read.me.txt", "text"u8.ToArray()),
            ];
            var found = new List<(string Id, string Name, byte[] Bytes)>();
            foreach (var entry in entries)
            {
                var (id, path) = await Find(entry.Name);
                Assert.Equal("Fixture/Content/" + entry.Name, path);
                found.Add((id, entry.Name, entry.Bytes));
            }
            string[] options = ["--format", "raw", "--output", "out"];
            var font = found[0];
            var blob = found[3];
            await Check(2, "invalid_argument", ["export", font.Id, font.Id, .. options]);
            await Check(3, "not_found", ["export", "pkg" + font.Id[4..], .. options]);
            await Check(2, "invalid_argument", ["export", "obj" + font.Id[4..] + "#0", .. options]);
            await Check(3, "not_found", ["export", font.Id[..^"Glyphs.ufont".Length] + "Missing.ufont", .. options]);
            await Check(4, "stale_id", ["export", font.Id[..5] + new string('0', 64) + font.Id[69..], .. options]);
            Assert.False(Directory.Exists(output));
            var rows = await Check(0, null, ["export", .. found.Select(item => item.Id), .. options]);
            Assert.Equal(found.Count, rows.GetArrayLength());
            for (var i = 0; i < found.Count; i++) Verify(rows[i], found[i].Id, found[i].Name, found[i].Bytes);
            Directory.Delete(output, true);
            Directory.CreateDirectory(output);
            var occupied = Path.Combine(output, "Glyphs.ufont");
            File.WriteAllText(occupied, "occupied");
            var mixed = await Check(6, "partial", ["export", font.Id, blob.Id, .. options]);
            Assert.False(mixed[0].GetProperty("written").GetBoolean());
            Assert.Equal("output_exists", mixed[0].GetProperty("code").GetString());
            Verify(mixed[1], blob.Id, blob.Name, blob.Bytes);
            Assert.Equal("occupied", File.ReadAllText(occupied));
            var replaced = await Check(0, null, ["export", font.Id, .. options, "--overwrite"]);
            Verify(replaced[0], font.Id, font.Name, font.Bytes);
        }
        finally
        {
            if (!independent && OperatingSystem.IsWindows()) await Run(["daemon", "stop"], config: config);
            directory.Delete(true);
        }
    }

    [Fact]
    public async Task RawIncludesIoStoreOptionalSegment()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var profile = Path.Combine(directory.FullName, "demo.json");
            File.WriteAllText(profile, """{"game":"GAME_UE5_0","root":"data"}""");
            RefsTests.WriteStore(directory.CreateSubdirectory("data"), "Base", 100, ["Target"], optionalSegment: true);
            var search = await Run(["search", "Target", "--no-daemon"], directory.FullName, profile: profile);
            Assert.True(search.Exit == 0, search.Stderr);
            var id = Assert.Single(JsonLine(search.Stdout).GetProperty("items").EnumerateArray()).GetProperty("id").GetString()!;
            var export = await Run(["export", id, "--format", "raw", "--output", "out", "--no-daemon"], directory.FullName, profile: profile);
            Assert.True(export.Exit == 0, export.Stderr);
            Assert.Empty(export.Stderr);
            var artifacts = JsonLine(export.Stdout).GetProperty("items")[0].GetProperty("artifacts");
            Assert.Equal(2, artifacts.GetArrayLength());
            Assert.Equal(new byte[] { (byte)'P' }, File.ReadAllBytes(artifacts[0].GetProperty("path").GetString()!));
            Assert.Equal(new byte[] { (byte)'O' }, File.ReadAllBytes(artifacts[1].GetProperty("path").GetString()!));
        }
        finally { directory.Delete(true); }
    }
}
