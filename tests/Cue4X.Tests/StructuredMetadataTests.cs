using System.Text;
using System.Text.Json;
using CUE4Parse.FileProvider.Objects;
using CUE4Parse.UE4.Versions;
using Cue4X.Core;
using Xunit;

namespace Cue4X.Tests;

public sealed class StructuredMetadataTests(CliHost host) : CliTestBase(host)
{
    private sealed class Bin
    {
        private readonly MemoryStream stream = new();
        private readonly BinaryWriter writer;

        public Bin() => writer = new BinaryWriter(stream);

        public Bin I32(int value)
        {
            writer.Write(value);
            return this;
        }

        public Bin U32(uint value)
        {
            writer.Write(value);
            return this;
        }

        public Bin Bytes(byte[] value)
        {
            writer.Write(value);
            return this;
        }

        public Bin Str(string value)
        {
            if (value.All(char.IsAscii))
            {
                var bytes = Encoding.ASCII.GetBytes(value);
                writer.Write(bytes.Length + 1);
                writer.Write(bytes);
                writer.Write((byte)0);
            }
            else
            {
                var bytes = Encoding.Unicode.GetBytes(value);
                writer.Write(-(bytes.Length / 2 + 1));
                writer.Write(bytes);
                writer.Write((ushort)0);
            }
            return this;
        }

        public byte[] ToArray()
        {
            writer.Flush();
            return stream.ToArray();
        }
    }

    private static byte[] FString(string value) => new Bin().Str(value).ToArray();

    private static byte[] Pack(params int[] values)
    {
        var bin = new Bin();
        foreach (var value in values) bin.I32(value);
        return bin.ToArray();
    }

    private static void AddNewTag(Bin bin, string name, (string Type, int Inner)[] nodes, byte[] value)
    {
        bin.Str(name);
        foreach (var (type, inner) in nodes) bin.Str(type).I32(inner);
        bin.I32(value.Length).Bytes(new byte[] { 0 }).Bytes(value);
    }

    private static void AddOldTag(Bin bin, string name, string type, byte[] value, string? inner = null)
    {
        bin.Str(name).Str(type).I32(value.Length).I32(0);
        if (type == "ArrayProperty") bin.Str(inner!);
        bin.Bytes(new byte[] { 0 }).Bytes(value);
    }

    private static byte[] Names(params string[] names)
    {
        var bin = new Bin().I32(names.Length);
        foreach (var name in names) bin.Str(name);
        return bin.ToArray();
    }

    private static byte[] NewGfp(string uri, string[] dependencies, string[] implicitDependencies)
    {
        var bin = new Bin();
        AddNewTag(bin, "GfpUri", new[] { ("StrProperty", 0) }, FString(uri));
        AddNewTag(bin, "Dependencies", new[] { ("ArrayProperty", 1), ("NameProperty", 0) }, Names(dependencies));
        AddNewTag(bin, "ImplicitDependencies", new[] { ("ArrayProperty", 1), ("NameProperty", 0) }, Names(implicitDependencies));
        bin.Str("None");
        return bin.ToArray();
    }

    private static byte[] OldGfp(string uri, string[] dependencies, string[] implicitDependencies)
    {
        var bin = new Bin();
        AddOldTag(bin, "GfpUri", "StrProperty", FString(uri));
        AddOldTag(bin, "Dependencies", "ArrayProperty", Names(dependencies), "NameProperty");
        AddOldTag(bin, "ImplicitDependencies", "ArrayProperty", Names(implicitDependencies), "NameProperty");
        bin.Str("None");
        return bin.ToArray();
    }

    private static byte[] Verse(
        (string Path, string Gfp)[] paths,
        (string Name, byte[] Info)[] gfps,
        uint version = 1,
        uint magic = 0x50564647)
    {
        var bin = new Bin().U32(magic).U32(version).I32(paths.Length);
        foreach (var (path, gfp) in paths) bin.Str(path).Str(gfp);
        bin.I32(gfps.Length);
        foreach (var (name, info) in gfps) bin.Str(name).Bytes(info);
        return bin.ToArray();
    }

    private static byte[] Oodle(
        uint magic = 0x1B1BACD4,
        uint version = 1,
        uint major = 9,
        int hashTableSize = 19,
        (uint Offset, uint Compressed, uint Decompressed)? dictionary = null,
        (uint Offset, uint Compressed, uint Decompressed)? compressor = null,
        byte[]? dictionaryBytes = null,
        byte[]? compressorBytes = null)
    {
        dictionaryBytes ??= new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12 };
        compressorBytes ??= new byte[] { 0xA1, 0xB2, 0xC3, 0xD4 };
        var dictionaryData = dictionary ?? (Offset: 40u, Compressed: (uint)dictionaryBytes.Length, Decompressed: 24u);
        var compressorData = compressor ?? (Offset: (uint)(40 + dictionaryBytes.Length), Compressed: (uint)compressorBytes.Length, Decompressed: 8u);
        var bin = new Bin().U32(magic).U32(version).U32(major).I32(hashTableSize);
        bin.U32(dictionaryData.Offset).U32(dictionaryData.Compressed).U32(dictionaryData.Decompressed);
        bin.U32(compressorData.Offset).U32(compressorData.Compressed).U32(compressorData.Decompressed);
        return bin.Bytes(dictionaryBytes).Bytes(compressorBytes).ToArray();
    }

    private static byte[] Parse(byte[] data, string name, EGame game = EGame.GAME_UE5_8)
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(directory.FullName, name);
            File.WriteAllBytes(path, data);
            return Standalone.Json(new OsGameFile(new FileInfo(path), new VersionContainer(game)));
        }
        finally
        {
            directory.Delete(true);
        }
    }

    private static void DecodeFailed(byte[] data, string name = "Test.bin", EGame game = EGame.GAME_UE5_8) =>
        Assert.Throws<InvalidDataException>(() => Parse(data, name, game));

    private static void Unsupported(byte[] data, string name = "Test.bin", EGame game = EGame.GAME_UE5_8) =>
        Assert.Equal("unsupported", Assert.Throws<SelectionError>(() => Parse(data, name, game)).Code);

    private static byte[] With(byte[] data, Action<byte[]> change)
    {
        var copy = (byte[])data.Clone();
        change(copy);
        return copy;
    }

    [Fact]
    public void VerseLookupLayoutsAndBoundaries()
    {
        var paths = new[] { ("/Verse/Fixture/Alpha", "GfpAlpha"), ("/Verse/Fixture/界", "Gfp界") };
        var gfps = new[]
        {
            ("GfpAlpha", NewGfp("/Verse/Fixture/Alpha", new[] { "Dep.One", "Dep.Two" }, Array.Empty<string>())),
            ("Gfp界", NewGfp("/Verse/Fixture/界", Array.Empty<string>(), new[] { "Imp.One" }))
        };
        var modern = Verse(paths, gfps);
        using (var document = JsonDocument.Parse(Parse(modern, "GameFeatureVersePaths.bin")))
        {
            var root = document.RootElement;
            Assert.Equal(1, root.GetProperty("version").GetInt32());
            var map = root.GetProperty("versePathToGfpMap");
            Assert.Equal("GfpAlpha", map.GetProperty("/Verse/Fixture/Alpha").GetString());
            Assert.Equal("Gfp界", map.GetProperty("/Verse/Fixture/界").GetString());
            var alpha = root.GetProperty("gfpInfoMap").GetProperty("GfpAlpha");
            Assert.Equal("/Verse/Fixture/Alpha", alpha.GetProperty("GfpUri").GetString());
            Assert.Equal(new[] { "Dep.One", "Dep.Two" },
                alpha.GetProperty("Dependencies").EnumerateArray().Select(value => value.GetString()!).ToArray());
            Assert.Equal(0, alpha.GetProperty("ImplicitDependencies").GetArrayLength());
            var beta = root.GetProperty("gfpInfoMap").GetProperty("Gfp界");
            Assert.Equal("/Verse/Fixture/界", beta.GetProperty("GfpUri").GetString());
            Assert.Equal(0, beta.GetProperty("Dependencies").GetArrayLength());
            Assert.Equal("Imp.One", beta.GetProperty("ImplicitDependencies")[0].GetString());
        }

        var legacy = Verse(new[] { ("/Verse/Legacy/One", "LegacyGfp") },
            new[] { ("LegacyGfp", OldGfp("/Verse/Legacy/One", new[] { "Dep.Legacy" }, Array.Empty<string>())) });
        using (var document = JsonDocument.Parse(Parse(legacy, "GameFeatureVersePaths.bin", EGame.GAME_UE4_27)))
        {
            var root = document.RootElement;
            Assert.Equal("LegacyGfp", root.GetProperty("versePathToGfpMap").GetProperty("/Verse/Legacy/One").GetString());
            var info = root.GetProperty("gfpInfoMap").GetProperty("LegacyGfp");
            Assert.Equal("/Verse/Legacy/One", info.GetProperty("GfpUri").GetString());
            Assert.Equal("Dep.Legacy", info.GetProperty("Dependencies")[0].GetString());
            Assert.Equal(0, info.GetProperty("ImplicitDependencies").GetArrayLength());
        }

        using (var document = JsonDocument.Parse(Parse(Verse(Array.Empty<(string, string)>(), Array.Empty<(string, byte[])>()), "GameFeatureVersePaths.bin")))
        {
            Assert.Empty(document.RootElement.GetProperty("versePathToGfpMap").EnumerateObject());
            Assert.Empty(document.RootElement.GetProperty("gfpInfoMap").EnumerateObject());
        }

        DecodeFailed(modern, "GameFeatureVersePaths.bin", EGame.GAME_UE4_27);
        DecodeFailed(legacy, "GameFeatureVersePaths.bin", EGame.GAME_UE5_8);
        DecodeFailed(Array.Empty<byte>(), "GameFeatureVersePaths.bin");
        DecodeFailed(modern[..7], "GameFeatureVersePaths.bin");
        DecodeFailed(modern[..^1], "GameFeatureVersePaths.bin");
        DecodeFailed([.. modern, 0], "GameFeatureVersePaths.bin");
        DecodeFailed(With(modern, data => data[0] ^= 1), "GameFeatureVersePaths.bin");
        Unsupported(Verse(Array.Empty<(string, string)>(), Array.Empty<(string, byte[])>(), version: 2), "GameFeatureVersePaths.bin");
        DecodeFailed(new Bin().U32(0x50564647).U32(1).I32(-1).ToArray(), "GameFeatureVersePaths.bin");
        DecodeFailed(new Bin().U32(0x50564647).U32(1).I32(100001).ToArray(), "GameFeatureVersePaths.bin");
        DecodeFailed(new Bin().U32(0x50564647).U32(1).I32(1).Str("/Verse/Path").Str("Gfp").I32(1).Str("Gfp").ToArray(),
            "GameFeatureVersePaths.bin");
        DecodeFailed(Verse(new[] { ("/Verse/Dup", "GfpA"), ("/Verse/Dup", "GfpB") },
            new[] { ("GfpA", NewGfp("/Verse/Dup", Array.Empty<string>(), Array.Empty<string>())) }), "GameFeatureVersePaths.bin");
        DecodeFailed(Verse(Array.Empty<(string, string)>(),
            new[]
            {
                ("GfpAlpha", NewGfp("/Verse/A", Array.Empty<string>(), Array.Empty<string>())),
                ("gfpAlpha", NewGfp("/Verse/B", Array.Empty<string>(), Array.Empty<string>()))
            }), "GameFeatureVersePaths.bin");
        DecodeFailed(Verse(Array.Empty<(string, string)>(),
            new[]
            {
                ("GfpDup", new Bin().Bytes(NewTagBytes("GfpUri", new[] { ("StrProperty", 0) }, FString("/Verse/A")))
                    .Bytes(NewTagBytes("GfpUri", new[] { ("StrProperty", 0) }, FString("/Verse/B"))).Str("None").ToArray())
            }), "GameFeatureVersePaths.bin");
        Unsupported(Verse(Array.Empty<(string, string)>(),
            new[]
            {
                ("GfpBad", new Bin().Bytes(NewTagBytes("Count", new[] { ("IntProperty", 0) }, Pack(7))).Str("None").ToArray())
            }), "GameFeatureVersePaths.bin");
        DecodeFailed(Verse(Array.Empty<(string, string)>(),
            new[]
            {
                ("GfpBad", new Bin().Bytes(NewTagBytes("Dependencies", new[] { ("ArrayProperty", 1), ("NameProperty", 0) },
                    Pack(-1))).Str("None").ToArray())
            }), "GameFeatureVersePaths.bin");
        DecodeFailed(Verse(Array.Empty<(string, string)>(),
            new[]
            {
                ("GfpBad", new Bin().Bytes(NewTagBytes("Dependencies", new[] { ("ArrayProperty", 1), ("NameProperty", 0) },
                    Pack(100001))).Str("None").ToArray())
            }), "GameFeatureVersePaths.bin");
        Unsupported(modern, "Other.bin");
    }

    private static byte[] NewTagBytes(string name, (string Type, int Inner)[] nodes, byte[] value)
    {
        var bin = new Bin();
        AddNewTag(bin, name, nodes, value);
        return bin.ToArray();
    }

    [Fact]
    public void OodleDictionaryHeaderAndBoundaries()
    {
        var dictionaryBytes = Encoding.ASCII.GetBytes("SECRETDICT");
        var compressorBytes = Encoding.ASCII.GetBytes("SECRETCOMP");
        var valid = Oodle(dictionaryBytes: dictionaryBytes, compressorBytes: compressorBytes);
        var text = Encoding.UTF8.GetString(Parse(valid, "Dictionary.udic"));
        using (var document = JsonDocument.Parse(text))
        {
            var root = document.RootElement;
            Assert.Equal(0x1B1BACD4u, root.GetProperty("magic").GetUInt32());
            Assert.Equal(1u, root.GetProperty("dictionaryVersion").GetUInt32());
            Assert.Equal(9u, root.GetProperty("oodleMajorHeaderVersion").GetUInt32());
            Assert.Equal(19, root.GetProperty("hashTableSize").GetInt32());
            var dictionary = root.GetProperty("dictionaryData");
            Assert.Equal(40u, dictionary.GetProperty("offset").GetUInt32());
            Assert.Equal(10u, dictionary.GetProperty("compressedLength").GetUInt32());
            Assert.Equal(24u, dictionary.GetProperty("decompressedLength").GetUInt32());
            var compressor = root.GetProperty("compressorData");
            Assert.Equal(50u, compressor.GetProperty("offset").GetUInt32());
            Assert.Equal(10u, compressor.GetProperty("compressedLength").GetUInt32());
            Assert.Equal(8u, compressor.GetProperty("decompressedLength").GetUInt32());
        }
        Assert.DoesNotContain("SECRET", text);
        Assert.DoesNotContain("U0VDUkVU", text);
        using (var document = JsonDocument.Parse(Parse(Oodle(version: 0), "Old.udic", EGame.GAME_UE4_27)))
            Assert.Equal(0u, document.RootElement.GetProperty("dictionaryVersion").GetUInt32());

        DecodeFailed(Array.Empty<byte>(), "Dictionary.udic");
        DecodeFailed(valid[..39], "Dictionary.udic");
        DecodeFailed(valid[..40], "Dictionary.udic");
        DecodeFailed(valid[..^1], "Dictionary.udic");
        DecodeFailed(With(valid, data => data[0] ^= 1), "Dictionary.udic");
        Unsupported(Oodle(version: 2), "Dictionary.udic");
        DecodeFailed(Oodle(dictionary: (0, 0, 0), compressor: (0, 0, 0), dictionaryBytes: Array.Empty<byte>(), compressorBytes: Array.Empty<byte>()), "Dictionary.udic");
        DecodeFailed(Oodle(dictionary: (40, 100, 200)), "Dictionary.udic");
        DecodeFailed(Oodle(dictionary: (40, 12, 24), compressor: (44, 4, 8)), "Dictionary.udic");
        DecodeFailed(Oodle(dictionary: (36, 4, 8), compressor: (52, 4, 8)), "Dictionary.udic");
        DecodeFailed(Oodle(dictionary: (40, 12, 0)), "Dictionary.udic");
        DecodeFailed(Oodle(dictionary: (40, 12, 0xFFFFFFFF)), "Dictionary.udic");
        Unsupported(valid, "Dictionary.bin");
        DecodeFailed(Verse(Array.Empty<(string, string)>(), Array.Empty<(string, byte[])>()), "Verse.udic");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task StructuredMetadataCli(bool independent)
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
            if (exit is 0 or 6)
            {
                var response = JsonLine(result.Stdout);
                return response.TryGetProperty("selected", out var selected) ? selected : response.GetProperty("items");
            }
            Assert.Empty(result.Stdout);
            return default;
        }

        static JsonElement Read(JsonElement item) =>
            JsonSerializer.Deserialize<JsonElement>(File.ReadAllBytes(item.GetProperty("path").GetString()!));

        static void Receipt(JsonElement item, string id)
        {
            Assert.Equal(id, item.GetProperty("id").GetString());
            Assert.True(item.GetProperty("written").GetBoolean());
            var path = item.GetProperty("path").GetString()!;
            Assert.True(File.Exists(path));
            Assert.Equal(new FileInfo(path).Length, item.GetProperty("bytes").GetInt64());
        }

        async Task<Dictionary<string, string>> Files() =>
            (await Check(0, null, "search", "--kind", "file", "--limit", "100")).EnumerateArray()
                .ToDictionary(item => Path.GetFileName(item.GetProperty("path").GetString()!), item => item.GetProperty("id").GetString()!);

        async Task Use(string game)
        {
            if (!independent && OperatingSystem.IsWindows()) await Run(["daemon", "stop"], config: config);
            File.WriteAllText(profile, $$"""{"game":"{{game}}","root":"data"}""");
        }

        try
        {
            File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "documents/Metadata.pak"), Path.Combine(root.FullName, "Metadata.pak"));
            await Use("GAME_UE5_8");
            var files = await Files();

            var lookup = files["GameFeatureVersePaths.bin"];
            var page = await Check(0, null, "inspect", lookup, "--limit", "1");
            Assert.Equal("version", page[0].GetProperty("name").GetString());
            Assert.Equal(1, page[0].GetProperty("value").GetInt32());
            var firstPath = await Check(0, null, "inspect", lookup, "--at", "/1/0");
            Assert.Equal("/Verse/Fixture/Alpha", firstPath.GetProperty("name").GetString());
            Assert.Equal("GfpAlpha", firstPath.GetProperty("value").GetString());
            var widePath = await Check(0, null, "inspect", lookup, "--at", "/1/1");
            Assert.Equal("/Verse/Fixture/界", widePath.GetProperty("name").GetString());
            Assert.Equal("Gfp界", widePath.GetProperty("value").GetString());
            var lookupReceipt = (await Check(0, null, "export", lookup, "--format", "json", "--output", "verse"))[0];
            Receipt(lookupReceipt, lookup);
            var lookupDoc = Read(lookupReceipt);
            Assert.Equal(1, lookupDoc.GetProperty("version").GetInt32());
            Assert.Equal("GfpAlpha", lookupDoc.GetProperty("versePathToGfpMap").GetProperty("/Verse/Fixture/Alpha").GetString());
            var alpha = lookupDoc.GetProperty("gfpInfoMap").GetProperty("GfpAlpha");
            Assert.Equal("/Verse/Fixture/Alpha", alpha.GetProperty("GfpUri").GetString());
            Assert.Equal("Dep.One", alpha.GetProperty("Dependencies")[0].GetString());
            Assert.Equal("Dep.Two", alpha.GetProperty("Dependencies")[1].GetString());
            Assert.Equal(0, alpha.GetProperty("ImplicitDependencies").GetArrayLength());
            var beta = lookupDoc.GetProperty("gfpInfoMap").GetProperty("Gfp界");
            Assert.Equal("Imp.One", beta.GetProperty("ImplicitDependencies")[0].GetString());

            var dictionary = files["Dictionary.udic"];
            var dictionaryPage = await Check(0, null, "inspect", dictionary, "--limit", "1");
            Assert.Equal("magic", dictionaryPage[0].GetProperty("name").GetString());
            Assert.Equal(0x1B1BACD4u, dictionaryPage[0].GetProperty("value").GetUInt32());
            var offset = await Check(0, null, "inspect", dictionary, "--at", "/4/0");
            Assert.Equal("offset", offset.GetProperty("name").GetString());
            Assert.Equal(40u, offset.GetProperty("value").GetUInt32());
            var dictionaryReceipt = (await Check(0, null, "export", dictionary, "--format", "json", "--output", "oodic"))[0];
            Receipt(dictionaryReceipt, dictionary);
            var dictionaryDoc = Read(dictionaryReceipt);
            Assert.Equal(0x1B1BACD4u, dictionaryDoc.GetProperty("magic").GetUInt32());
            Assert.Equal(1u, dictionaryDoc.GetProperty("dictionaryVersion").GetUInt32());
            Assert.Equal(9u, dictionaryDoc.GetProperty("oodleMajorHeaderVersion").GetUInt32());
            Assert.Equal(19, dictionaryDoc.GetProperty("hashTableSize").GetInt32());
            var dictionaryData = dictionaryDoc.GetProperty("dictionaryData");
            Assert.Equal(40u, dictionaryData.GetProperty("offset").GetUInt32());
            Assert.Equal(12u, dictionaryData.GetProperty("compressedLength").GetUInt32());
            Assert.Equal(24u, dictionaryData.GetProperty("decompressedLength").GetUInt32());
            var compressorData = dictionaryDoc.GetProperty("compressorData");
            Assert.Equal(52u, compressorData.GetProperty("offset").GetUInt32());
            Assert.Equal(4u, compressorData.GetProperty("compressedLength").GetUInt32());
            Assert.Equal(8u, compressorData.GetProperty("decompressedLength").GetUInt32());

            foreach (var name in new[]
            {
                "EmptyGameFeatureVersePaths.bin", "BadMagicGameFeatureVersePaths.bin", "TruncatedGameFeatureVersePaths.bin",
                "TrailingGameFeatureVersePaths.bin", "HugeGameFeatureVersePaths.bin", "DuplicateGameFeatureVersePaths.bin"
            })
                await Check(5, "decode_failed", "inspect", files[name]);
            foreach (var name in new[] { "FutureGameFeatureVersePaths.bin", "UnsupportedGameFeatureVersePaths.bin", "NoTarget.bin" })
                await Check(5, "unsupported", "inspect", files[name]);
            await Check(5, "decode_failed", "export", files["TruncatedGameFeatureVersePaths.bin"], "--format", "json", "--output", "bad-verse");
            await Check(5, "unsupported", "export", files["FutureGameFeatureVersePaths.bin"], "--format", "json", "--output", "bad-verse");
            var rawVerse = (await Check(0, null, "export", files["FutureGameFeatureVersePaths.bin"], "--format", "raw", "--output", "raw-verse"))[0];
            Receipt(rawVerse, files["FutureGameFeatureVersePaths.bin"]);
            Assert.Equal(new byte[] { 0x47, 0x46, 0x56, 0x50, 2, 0, 0, 0 }, File.ReadAllBytes(rawVerse.GetProperty("path").GetString()!));

            foreach (var name in new[]
            {
                "Empty.udic", "Short.udic", "Truncated.udic", "BadMagic.udic", "ZeroPayload.udic", "Range.udic",
                "Overlap.udic", "HeaderOffset.udic", "Mismatch.udic", "Huge.udic", "Verse.udic"
            })
                await Check(5, "decode_failed", "inspect", files[name]);
            foreach (var name in new[] { "Future.udic", "OodleHeader.bin" })
                await Check(5, "unsupported", "inspect", files[name]);
            await Check(5, "decode_failed", "export", files["Truncated.udic"], "--format", "json", "--output", "bad-oodic");
            await Check(5, "unsupported", "export", files["Future.udic"], "--format", "json", "--output", "bad-oodic");
            var rawDict = (await Check(0, null, "export", dictionary, "--format", "raw", "--output", "raw-oodic"))[0];
            Receipt(rawDict, dictionary);
            var rawDictBytes = File.ReadAllBytes(rawDict.GetProperty("path").GetString()!);
            Assert.Equal(56, rawDictBytes.Length);
            Assert.Equal(0xD4, rawDictBytes[0]);
            Assert.Equal(0x1B, rawDictBytes[3]);

            await Use("GAME_UE4_27");
            files = await Files();
            var legacy = files["LegacyGameFeatureVersePaths.bin"];
            await Check(0, null, "inspect", legacy);
            var legacyReceipt = (await Check(0, null, "export", legacy, "--format", "json", "--output", "legacy"))[0];
            Receipt(legacyReceipt, legacy);
            var legacyDoc = Read(legacyReceipt);
            Assert.Equal("LegacyGfp", legacyDoc.GetProperty("versePathToGfpMap").GetProperty("/Verse/Legacy/One").GetString());
            var legacyInfo = legacyDoc.GetProperty("gfpInfoMap").GetProperty("LegacyGfp");
            Assert.Equal("Dep.Legacy", legacyInfo.GetProperty("Dependencies")[0].GetString());
            Assert.Equal(0, legacyInfo.GetProperty("ImplicitDependencies").GetArrayLength());
            await Check(5, "decode_failed", "inspect", files["GameFeatureVersePaths.bin"]);
        }
        finally
        {
            if (!independent && OperatingSystem.IsWindows()) await Run(["daemon", "stop"], config: config);
            directory.Delete(true);
        }
    }
}
