using Cue4X.Core;
using CUE4Parse.UE4.Versions;
using System.Text;
using System.Text.Json;
using Xunit;

namespace Cue4X.Tests;

public sealed class RefsTests(CliHost host, Xunit.Abstractions.ITestOutputHelper log) : CliTestBase(host)
{
    private static void WritePackage(DirectoryInfo root, string name, string dependency, string? archive = null, bool ue5 = false)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        stream.Position = 256;
        foreach (var text in new[] { "None", "/Script/CoreUObject", "Package", dependency })
        {
            writer.Write(text.Length + 1);
            writer.Write(Encoding.ASCII.GetBytes(text + "\0"));
            writer.Write(0);
        }
        var offset = (int)stream.Position;
        for (var i = 0; i < 2; i++)
        {
            writer.Write(1L);
            writer.Write(2L);
            writer.Write(0);
            writer.Write(3L);
            if (ue5) writer.Write(0);
        }
        var end = (int)stream.Position;
        stream.Position = 0;
        writer.Write(0x9E2A83C1u);
        writer.Write(ue5 ? -8 : -7);
        if (ue5) writer.Write(0);
        foreach (var number in new[] { 0, 0, 0, 0, end, 5 }) writer.Write(number);
        writer.Write("None"u8);
        writer.Write((byte)0);
        writer.Write(0x80000200u);
        foreach (var number in new[] { 4, 256, 0, 0, 0, 0, 2, offset }) writer.Write(number);
        stream.Position += 104;
        writer.Write(-1);
        writer.Write(end);
        TitleMediaTests.Pak(Path.Combine(root.FullName, archive ?? name.Replace('/', '_') + ".pak"), name + ".uasset", stream.ToArray());
    }

    [Fact]
    public void IndexStorageChecksEveryRootAndExistingFiles()
    {
        var temp = Directory.CreateTempSubdirectory();
        try
        {
            var profile = Path.Combine(temp.FullName, "demo.json");
            var settings = LocalProfile.Parse(profile, """{"game":"GAME_UE4_27","roots":["one","two"]}""");
            var config = Path.Combine(temp.FullName, "private");
            string? Locate(string home) => Cue4X.Cli.IndexBuild.Location(profile, settings, home);
            Assert.Null(Locate(Path.Combine(temp.FullName, "two", "nested")));
            var file = Assert.IsType<string>(Locate(config));
            Assert.False(Directory.Exists(config));
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            Directory.CreateDirectory(file);
            Assert.Null(Locate(config));
            var occupied = Path.Combine(temp.FullName, "occupied");
            File.WriteAllText(occupied, "keep");
            Assert.Null(Locate(occupied));
            Assert.Equal("keep", File.ReadAllText(occupied));
        }
        finally
        {
            temp.Delete(true);
        }
    }

    [Fact]
    public void IncomingPakHonorsCancellationAndExactContentFolders()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            WritePackage(root, "From", "/Game/Content/To");
            WritePackage(root, "To", "/Game/Missing");
            WritePackage(root, "Content/To", "/Game/Missing");
            var game = EGame.GAME_UE4_27;
            using var mount = GameMount.Open(new LocalProfile(root.FullName, game.ToString(), new VersionContainer(game), null, null));
            var index = new ResourceIndex(mount);
            string Id(string name) => index.Entries.Single(entry => entry.Id.Path == $"Fixture/Content/{name}.uasset").Id.ToString();
            Assert.Empty(PackageImports.Incoming(index, Id("To"), mount, default).Matches);
            Assert.Equal(Id("From"), Assert.Single(PackageImports.Incoming(index, Id("Content/To"), mount, default).Matches).ToString());
            var file = Path.Combine(root.Parent!.FullName, root.Name + ".refs");
            try
            {
                PakIndex.Build(mount, file, default);
                var original = File.ReadAllBytes(file);
                Assert.Throws<OperationCanceledException>(() => PakIndex.Build(mount, file, new CancellationToken(true)));
                Assert.Equal(original, File.ReadAllBytes(file));
                var content = Id("Content/To");
                var from = Id("From");
                mount.Dispose();
                var cached = PackageImports.Incoming(index, content, mount, default, file);
                Assert.Equal("index", cached.Source);
                Assert.Equal(from, Assert.Single(cached.Matches).ToString());
                Assert.True(PackageImports.Incoming(index, content, mount, default).Failed > 0);
            }
            finally
            {
                File.Delete(file);
            }
            var target = Id("To");
            Assert.Throws<OperationCanceledException>(() => PackageImports.Incoming(index, target, mount, new CancellationToken(true)));
        }
        finally
        {
            root.Delete(true);
        }
    }

    [Fact]
    public async Task IncomingPakImportsUseFullPackagePaths()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var profile = Path.Combine(directory.FullName, "demo.json");
            File.WriteAllText(profile, """{"game":"GAME_UE4_27","root":"data"}""");
            var root = directory.CreateSubdirectory("data");
            WritePackage(root, "A", "/Game/B");
            WritePackage(root, "B", "/Game/Missing");
            WritePackage(root, "Other/B", "/Game/Missing");
            WritePackage(root, "C", "/Game/B");

            string config;
            long lastIndependent = 0;
            async Task<JsonElement> Query(string path, int exit, params string[] options)
            {
                var search = await Run(["search", path], profile: profile, config: config);
                var id = JsonLine(search.Stdout).GetProperty("items").EnumerateArray()
                    .Single(row => row.GetProperty("id").GetString()!.EndsWith("/Content/" + path)).GetProperty("id").GetString()!;
                string[] args = ["refs", id, ..options];
                var result = await Run(args, profile: profile, config: config);
                Assert.True(result.Exit == exit, result.Stderr + result.Stdout);
                var independent = System.Diagnostics.Stopwatch.StartNew();
                Assert.Equal(result, await Run([..args, "--no-daemon"], profile: profile, config: config));
                lastIndependent = independent.ElapsedMilliseconds;
                if (exit == 0) Assert.Empty(result.Stderr);
                else Assert.Equal("partial", JsonLine(result.Stderr).GetProperty("code").GetString());
                return JsonLine(result.Stdout);
            }

            config = Path.Combine(root.FullName, "unsafe");
            var blocked = await Run(["index", "build"], profile: profile, config: config);
            Assert.Equal(5, blocked.Exit);
            Assert.Empty(blocked.Stdout);
            Assert.Equal("index_unavailable", JsonLine(blocked.Stderr).GetProperty("code").GetString());
            Assert.Equal("live", (await Query("B.uasset", 0)).GetProperty("source").GetString());
            Assert.False(Directory.Exists(config));
            config = Path.Combine(directory.FullName, "private");
            var indexes = Path.Combine(config, "Cue4X", "cache", "indexes");
            var legacy = profile + ".refs";
            File.WriteAllText(legacy, "keep");
            async Task Build(int exit)
            {
                var result = await Run(["index", "build"], profile: profile, config: config);
                Assert.True(result.Exit == exit, result.Stderr + result.Stdout);
                Assert.Equal(exit != 0, JsonLine(result.Stdout).GetProperty("partial").GetBoolean());
                if (exit == 0) Assert.Empty(result.Stderr);
                else Assert.Equal("partial", JsonLine(result.Stderr).GetProperty("code").GetString());
            }

            var live = await Query("B.uasset", 0, "--limit", "1");
            var elapsed = lastIndependent;
            Assert.Equal("live", live.GetProperty("source").GetString());
            Assert.False(Directory.Exists(config));
            var timer = System.Diagnostics.Stopwatch.StartNew();
            await Build(0);
            var buildTime = timer.ElapsedMilliseconds;
            var cache = Assert.Single(Directory.GetFiles(indexes));
            Assert.Equal("keep", File.ReadAllText(legacy));
            var first = await Query("B.uasset", 0, "--limit", "1");
            log.WriteLine($"live={elapsed} build={buildTime} reuse={lastIndependent} bytes={new FileInfo(cache).Length}");
            Assert.Equal("index", first.GetProperty("source").GetString());
            Assert.Equal(live.GetProperty("items").GetRawText(), first.GetProperty("items").GetRawText());
            Assert.Equal("pak-imports", first.GetProperty("scope").GetString());
            Assert.Equal(4, first.GetProperty("coverage").GetProperty("scanned").GetInt32());
            Assert.EndsWith("/A.uasset", first.GetProperty("items")[0].GetProperty("path").GetString());
            var last = await Query("B.uasset", 0, "--cursor", first.GetProperty("next").GetString()!);
            Assert.EndsWith("/C.uasset", Assert.Single(last.GetProperty("items").EnumerateArray()).GetProperty("id").GetString());
            Assert.Empty((await Query("Other/B.uasset", 0)).GetProperty("items").EnumerateArray());
            var settings = File.ReadAllText(profile);
            File.WriteAllText(profile, """{"game":"GAME_UE4_27","root":"data","excludeDirectories":["Absent"]}""");
            Assert.Equal("live", (await Query("B.uasset", 0)).GetProperty("source").GetString());
            File.WriteAllText(profile, settings);
            File.Copy(cache, legacy, true);
            File.Delete(cache);
            Assert.Equal("live", (await Query("B.uasset", 0)).GetProperty("source").GetString());
            var original = profile;
            profile = Path.Combine(directory.CreateSubdirectory("other").FullName, "demo.json");
            File.WriteAllText(profile, """{"game":"GAME_UE4_27","root":"../data"}""");
            await Build(0);
            Assert.False(File.Exists(cache));
            Assert.Equal("index", (await Query("B.uasset", 0)).GetProperty("source").GetString());
            var saved = Directory.CreateDirectory(Path.Combine(config, "Cue4X", "profiles"));
            File.WriteAllText(Path.Combine(saved.FullName, "demo.json"),
                JsonSerializer.Serialize(new { game = "GAME_UE4_27", root = root.FullName }));
            profile = "demo";
            await Build(0);
            Assert.Equal("index", (await Query("B.uasset", 0)).GetProperty("source").GetString());
            Assert.Equal(2, Directory.GetFiles(indexes, "*.refs").Length);
            profile = original;
            Assert.Equal("live", (await Query("B.uasset", 0)).GetProperty("source").GetString());
            File.WriteAllBytes(cache, [1, 2]);
            Assert.Equal("live", (await Query("B.uasset", 0)).GetProperty("source").GetString());
            await Build(0);
            WritePackage(root, "A", "/Game/Missing", "A_1_P.pak");
            var patched = await Query("B.uasset", 0, "--fields", "path");
            Assert.Equal("live", patched.GetProperty("source").GetString());
            Assert.EndsWith("/C.uasset", Assert.Single(patched.GetProperty("items").EnumerateArray()).GetProperty("id").GetString());
            WritePackage(root, "A", "/Game/B", "Other_1_P.pak");
            await Build(6);
            var conflict = await Query("B.uasset", 6);
            Assert.Single(conflict.GetProperty("items").EnumerateArray());
            Assert.Equal(3, conflict.GetProperty("coverage").GetProperty("scanned").GetInt32());
            TitleMediaTests.Pak(Path.Combine(root.FullName, "Broken.pak"), "Broken.uasset", [1, 2]);
            await Build(6);
            var empty = await Query("C.uasset", 6);
            Assert.Equal("index", empty.GetProperty("source").GetString());
            Assert.Empty(empty.GetProperty("items").EnumerateArray());
            Assert.Equal(1, empty.GetProperty("coverage").GetProperty("failed").GetInt32());
            directory.CreateSubdirectory("extra");
            File.WriteAllText(profile, """{"game":"GAME_UE4_27","roots":["data","extra"]}""");
            await Build(6);
            Assert.Equal("index", (await Query("B.uasset", 6)).GetProperty("source").GetString());
            File.WriteAllText(profile, """{"game":"GAME_UE4_27","roots":["extra","data"]}""");
            Assert.Equal("live", (await Query("B.uasset", 6)).GetProperty("source").GetString());
        }
        finally
        {
            await Run(["daemon", "stop"]);
            directory.Delete(true);
        }
    }

    [Fact]
    public async Task IncomingImportsUseEffectiveIoStoreHeaders()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var config = Path.Combine(directory.FullName, "private");
            var profile = Path.Combine(directory.FullName, "demo.json");
            File.WriteAllText(profile, """{"game":"GAME_UE5_0","root":"data"}""");
            var root = directory.CreateSubdirectory("data");
            WriteStore(root, "Base", 100, ["Target", "Alpha", "Beta"]);

            async Task<JsonElement> Check(int exit, string? code, params string[] args)
            {
                var result = await Run(args, profile: profile, config: config);
                Assert.True(result.Exit == exit, result.Stderr + result.Stdout);
                Assert.Equal(result, await Run([..args, "--no-daemon"], profile: profile, config: config));
                if (code == null) Assert.Empty(result.Stderr);
                else Assert.Equal(code, JsonLine(result.Stderr).GetProperty("code").GetString());
                if (exit is 0 or 6) return JsonLine(result.Stdout);
                Assert.Empty(result.Stdout);
                return default;
            }

            async Task<string> Find(string name) =>
                (await Check(0, null, "search", name)).GetProperty("items")[0].GetProperty("id").GetString()!;
            var target = await Find("Target");
            var alpha = await Find("Alpha");
            var first = await Check(0, null, "refs", target, "--limit", "1");
            var schema = JsonLine(await Success("schema", "refs")).GetProperty("result");
            AssertRequired(schema, first);
            AssertRequired(schema.GetProperty("modes").GetProperty("iostore"), first.GetProperty("items")[0], "itemRequired");
            Assert.Equal(schema.GetProperty("scope").GetString(), first.GetProperty("scope").GetString());
            Assert.Equal(3, first.GetProperty("coverage").GetProperty("scanned").GetInt32());
            Assert.Equal(alpha, first.GetProperty("items")[0].GetProperty("id").GetString());
            var cursor = first.GetProperty("next").GetString()!;
            var last = await Check(0, null, "refs", target, "--cursor", cursor);
            Assert.EndsWith("Beta.uasset", last.GetProperty("items")[0].GetProperty("id").GetString());
            Assert.Equal(JsonValueKind.Null, last.GetProperty("next").ValueKind);
            var empty = await Check(0, null, "refs", alpha);
            Assert.Empty(empty.GetProperty("items").EnumerateArray());
            Assert.False(empty.GetProperty("partial").GetBoolean());
            await Check(2, "invalid_cursor", "refs", alpha, "--cursor", cursor);
            await Check(2, "invalid_cursor", "refs", target, "--cursor", cursor, "--fields", "id");
            await Check(2, "invalid_field", "refs", target, "--fields", "value");
            await Check(3, "not_found", "refs", target.Replace("Target", "Missing"));
            WriteStore(root, "Missing", 200, ["Other"], false);
            await Check(4, "stale_cursor", "refs", target, "--cursor", cursor);
            await Check(4, "stale_id", "refs", target);
            await Check(5, "unsupported", "refs", await Find("Other"));
            var partial = await Check(6, "partial", "refs", await Find("Target"), "--fields", "id");
            Assert.Equal(1, partial.GetProperty("coverage").GetProperty("skipped").GetInt32());
            Assert.Single(partial.GetProperty("items")[0].EnumerateObject());

            WritePackage(root, "Legacy", "/Game/Missing", ue5: true);
            TitleMediaTests.Pak(Path.Combine(root.FullName, "Bad.pak"), "Bad.uasset", [1]);
            var built = await Run(["index", "build"], profile: profile, config: config);
            Assert.Equal(6, built.Exit);
            Assert.Equal("partial", JsonLine(built.Stderr).GetProperty("code").GetString());
            Assert.Equal(4, JsonLine(built.Stdout).GetProperty("coverage").GetProperty("outside").GetInt32());
            var store = await Check(6, "partial", "refs", await Find("Target"));
            Assert.Equal("live", store.GetProperty("source").GetString());
            Assert.Equal(2, store.GetProperty("coverage").GetProperty("outside").GetInt32());
            Assert.Equal(1, store.GetProperty("coverage").GetProperty("failed").GetInt32());
            Assert.Equal(2, store.GetProperty("items").GetArrayLength());
            var pak = await Check(6, "partial", "refs", await Find("Legacy"));
            Assert.Equal("index", pak.GetProperty("source").GetString());
            Assert.Equal("pak-imports", pak.GetProperty("scope").GetString());
            Assert.Equal(4, pak.GetProperty("coverage").GetProperty("outside").GetInt32());
            Assert.Equal(1, pak.GetProperty("coverage").GetProperty("scanned").GetInt32());
            Assert.Equal(1, pak.GetProperty("coverage").GetProperty("failed").GetInt32());
        }
        finally
        {
            await Run(["daemon", "stop"]);
            directory.Delete(true);
        }
    }

    // UE5.0 directory and package store. Dummy export chunks deliberately carry no properties.
    internal static void WriteStore(DirectoryInfo root, string name, ulong container, string[] packages, bool indexed = true, bool optionalSegment = false)
    {
        static void Text(BinaryWriter writer, string value)
        {
            writer.Write(value.Length + 1);
            writer.Write(Encoding.ASCII.GetBytes(value + "\0"));
        }

        var count = packages.Length;
        var fileCount = count + (optionalSegment ? 1 : 0);
        using var directory = new MemoryStream();
        using var index = new BinaryWriter(directory);
        Text(index, "../../../Fixture/Content/");
        index.Write(1); // One root directory with a linked file list.
        index.Write(-1);
        index.Write(-1);
        index.Write(-1);
        index.Write(0);
        index.Write(fileCount);
        for (var i = 0; i < fileCount; i++)
        {
            index.Write(i);
            index.Write(i + 1 < fileCount ? i + 1 : -1);
            index.Write(i + 1);
        }
        index.Write(fileCount);
        foreach (var package in packages) Text(index, package + ".uasset");
        if (optionalSegment) Text(index, packages[0] + ".o.uasset");

        using var data = File.Create(Path.Combine(root.FullName, name + ".ucas"));
        using var header = new BinaryWriter(data);
        header.Write(0x496f436e);
        header.Write(0);
        header.Write(container);
        header.Write(count);
        header.Write(indexed ? count : 0);
        if (indexed)
            for (var i = 0; i < count; i++) header.Write(container + (ulong)i + 1);
        header.Write(indexed ? count * 24 + (count - 1) * 8 : 0);
        if (indexed)
        {
            for (var i = 0; i < count; i++)
            {
                header.Write(0L);
                header.Write(i == 0 ? 0 : 1);
                header.Write((count - i) * 24 - 8 + (i - 1) * 8);
                header.Write(0L);
            }
            for (var i = 1; i < count; i++) header.Write(container + 1);
        }
        header.Write(0L);
        var length = (int)data.Length;
        if (optionalSegment)
        {
            header.Write((byte)'P');
            header.Write((byte)'O');
        }
        data.SetLength(4096);

        using var toc = new BinaryWriter(File.Create(Path.Combine(root.FullName, name + ".utoc")));
        toc.Write("-==--==--==--==-"u8);
        toc.Write(3);
        foreach (var number in new[] { 144, fileCount + 1, 1, 12, 0, 32, 4096, (int)directory.Length, 1 }) toc.Write(number);
        toc.Write(container);
        toc.Write(new byte[16]);
        toc.Write(8);
        toc.Write(0);
        toc.Write(ulong.MaxValue);
        toc.Write(new byte[48]);
        for (var i = 0; i <= fileCount; i++)
        {
            var segment = optionalSegment && i == fileCount;
            toc.Write(container + (segment ? 1UL : (ulong)i));
            toc.Write(i == 0 ? 6 << 24 : (1 << 24) | (segment ? 1 << 8 : 0));
        }
        for (var i = 0; i <= fileCount; i++)
        {
            var offset = optionalSegment && i > 0 ? length + (i == fileCount ? 1 : 0) : 0;
            toc.Write(BitConverter.GetBytes(offset).Reverse().Prepend((byte)0).ToArray());
            toc.Write(BitConverter.GetBytes(i == 0 ? length : 1).Reverse().Prepend((byte)0).ToArray());
        }
        toc.Write(4096UL << 40);
        toc.Write(4096);
        toc.Write(directory.ToArray());
    }
}
