using CUE4Parse.FileProvider;
using CUE4Parse.UE4.Versions;
using Cue4X.Core;
using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using Xunit;

namespace Cue4X.Tests;

public sealed class DocumentTests(CliHost host) : CliTestBase(host)
{
    [Fact]
    public async Task DocumentDiscovery()
    {
        foreach (var command in new[] { "inspect", "export" })
        {
            var help = await Success("help", command);
            Assert.Contains("locres", help);
            Assert.Contains("AssetRegistry.bin", help);
            Assert.Contains("ushadercode", help);
            Assert.Contains("upipelinecache", help);
            Assert.Contains("GameFeatureVersePaths", help);
            Assert.Contains("udic", help);
            var schema = await Success("schema", command);
            Assert.Contains("BinaryConfig.ini", schema);
            Assert.Contains("locmeta", schema);
            Assert.Contains("GlobalShaderCache.bin", help);
            Assert.Contains("GlobalShaderCache.bin", schema);
            Assert.Contains("stinfo", schema);
            Assert.Contains("ushaderbytecode", schema);
            Assert.Contains("upipelinecache", schema);
            Assert.Contains("GameFeatureVersePaths", schema);
            Assert.Contains("udic", schema);
            if (command != "inspect") continue;
            Assert.Contains("lua, luac", help);
            Assert.Contains("lua, luac", schema);
            Assert.Contains("compiled Lua bytecode", schema);
            Assert.Contains("CUE4X_UNLUAC", schema);
            Assert.Contains("CUE4X_UNLUAC", help);
        }
    }

    [Fact]
    public void RegistryBounds()
    {
        using var provider = new DefaultFileProvider(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Registry", "UE5_8"),
            SearchOption.TopDirectoryOnly, new VersionContainer(EGame.GAME_UE5_8), StringComparer.OrdinalIgnoreCase);
        provider.Initialize();
        Assert.Equal(1, provider.Mount());
        var bytes = provider["CUE4ParseFixtures/AssetRegistry.bin"].Read();
        void Validate(byte[] data) => Standalone.Validate(data, "bin", EGame.GAME_UE5_8);
        var store = bytes.AsSpan().IndexOf(Convert.FromHexString("79563412"));
        var assets = bytes.AsSpan().IndexOf(Convert.FromHexString("21436587")) + 4;
        Assert.True(store > 24 && assets > store);
        foreach (var offset in new[] { 24, 28, store + 4, store + 64, assets, assets + 24 })
        {
            var corrupt = bytes.ToArray();
            BinaryPrimitives.WriteInt32LittleEndian(corrupt.AsSpan(offset), int.MaxValue);
            Assert.Throws<InvalidDataException>(() => Validate(corrupt));
        }
        Assert.Throws<EndOfStreamException>(() => Validate(bytes[..^1]));
        Assert.Throws<InvalidDataException>(() => Validate([.. bytes, 0]));
        bytes[16] = 25;
        Assert.Throws<SelectionError>(() => Validate(bytes));
    }

    [Fact]
    public void GlobalShaderCacheBounds()
    {
        using var provider = new DefaultFileProvider(Path.Combine(AppContext.BaseDirectory, "Fixtures", "documents"),
            SearchOption.TopDirectoryOnly, new VersionContainer(EGame.GAME_UE4_27), StringComparer.OrdinalIgnoreCase);
        provider.Initialize();
        provider.Mount();
        var empty = provider["Fixture/Content/EmptyGlobalShaderCache.bin"];
        Assert.Equal(0, JsonSerializer.Deserialize<JsonElement>(Standalone.Json(empty)).GetProperty("declaredResourceCount").GetInt32());
        foreach (var prefix in new[] { "Trailing", "Negative", "Huge", "Short", "Truncated" })
            Assert.Throws<InvalidDataException>(() => Standalone.Json(provider[$"Fixture/Content/{prefix}GlobalShaderCache.bin"]));
        foreach (var name in new[] { "OtherCache.bin", "GlobalShaderCache.datx" })
            Assert.Equal("unsupported", Assert.Throws<SelectionError>(() => Standalone.Json(provider[$"Fixture/Content/{name}"])).Message);
    }

    [Theory]
    [InlineData(true, "UE5_8", 306)]
    [InlineData(false, "UE6_0", 321)]
    public async Task ModernRegistry(bool independent, string engine, int expectedAssets)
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

        try
        {
            File.WriteAllText(profile, $$"""{"game":"GAME_{{engine}}","root":"data"}""");
            var fixtures = Path.Combine(AppContext.BaseDirectory, "Fixtures");
            File.Copy(Path.Combine(fixtures, "documents/Modern.pak"), Path.Combine(root.FullName, "Modern.pak"));
            File.Copy(Path.Combine(fixtures, "Registry", engine, "CUE4ParseFixtures-Minimal-Uncompressed.pak"),
                Path.Combine(root.FullName, "Registry.pak"));
            var files = (await Check(0, null, "search", "--kind", "file", "--limit", "100")).EnumerateArray()
                .Where(item => Path.GetFileName(item.GetProperty("path").GetString()) is
                    "AssetRegistry.bin" or "ModernBinaryConfig.ini" or "BrokenBinaryConfig.ini" or "ShortAssetRegistry.bin")
                .ToDictionary(item => Path.GetFileName(item.GetProperty("path").GetString()!), item => item.GetProperty("id").GetString()!);
            async Task<JsonElement> Save(string id) =>
                Read((await Check(0, null, "export", id, "--format", "json", "--output", "out"))[0]);

            var registry = files["AssetRegistry.bin"];
            await Check(0, null, "inspect", registry, "--at", "/1/0/4");
            var state = await Save(registry);
            Assert.Equal(24, state.GetProperty("version").GetInt32());
            var assets = state.GetProperty("assets");
            Assert.Equal(expectedAssets, assets.GetArrayLength());
            var primary = assets.EnumerateArray().Single(asset =>
                asset.GetProperty("packageName").GetString() == "/Game/Fixtures/Properties/DA_PrimaryAsset");
            Assert.Equal("Primary_Registry_0x13579BDF", primary.GetProperty("tags").GetProperty("RegistryMarker").GetString());
            Assert.NotEmpty(state.GetProperty("dependencies").EnumerateArray());
            Assert.NotEmpty(state.GetProperty("packages").EnumerateArray());
            var binary = files["ModernBinaryConfig.ini"];
            await Check(0, null, "inspect", binary);
            var branches = (await Save(binary)).GetProperty("KnownFiles").GetProperty("Branches");
            Assert.Equal("Base.ini", branches[0].GetProperty("Hierarchy").GetProperty("ConfigFileHierarchyMap").GetProperty("7").GetString());
            var section = branches[0].GetProperty("InMemoryFile").GetProperty("ConfigFileMap").GetProperty("Display");
            Assert.Equal("Night", section.GetProperty("ConfigSectionMap").GetProperty("Mode")[0].GetProperty("SavedValue").GetString());
            foreach (var bad in new[] { files["BrokenBinaryConfig.ini"], files["ShortAssetRegistry.bin"] })
            {
                await Check(5, "decode_failed", "inspect", bad);
                await Check(5, "decode_failed", "export", bad, "--format", "json", "--output", "out");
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
    public async Task MountedDocuments(bool independent)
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

        try
        {
            File.WriteAllText(profile, """{"game":"GAME_UE4_27","root":"data"}""");
            var fixtures = Path.Combine(AppContext.BaseDirectory, "Fixtures");
            File.Copy(Path.Combine(fixtures, "documents/Pages.pak"), Path.Combine(root.FullName, "Pages.pak"));
            var files = (await Check(0, null, "search", "--kind", "file", "--limit", "100")).EnumerateArray()
                .ToDictionary(item => Path.GetFileName(item.GetProperty("path").GetString()!), item => item.GetProperty("id").GetString()!);
            async Task<JsonElement> Save(string id) =>
                Read((await Check(0, null, "export", id, "--format", "json", "--output", "out"))[0]);

            var registry = files["SampleAssetRegistry.bin"];
            await Check(0, null, "inspect", registry, "--at", "/1/0/4");
            var state = await Save(registry);
            Assert.Equal("/Game/Star", state.GetProperty("assets")[0].GetProperty("packageName").GetString());
            Assert.Equal("Blue", state.GetProperty("assets")[0].GetProperty("tags").GetProperty("Color").GetString());
            Assert.Equal(0, state.GetProperty("dependencies")[0].GetProperty("packages")[0].GetInt32());
            var binary = files["SampleBinaryConfig.ini"];
            await Check(0, null, "inspect", binary);
            var branches = (await Save(binary)).GetProperty("KnownFiles").GetProperty("Branches");
            var section = branches[0].GetProperty("InMemoryFile").GetProperty("ConfigFileMap").GetProperty("Display");
            Assert.Equal("Night", section.GetProperty("ConfigSectionMap").GetProperty("Mode")[0].GetProperty("SavedValue").GetString());
            foreach (var term in new[] { "Other.bin", "FutureAssetRegistry.bin", "ShortAssetRegistry.bin", "BrokenBinaryConfig.ini" })
            {
                var bad = files[term];
                var error = term is "Other.bin" or "FutureAssetRegistry.bin" ? "unsupported" : "decode_failed";
                await Check(5, error, "inspect", bad);
                await Check(0, null, "export", bad, "--format", "raw", "--output", "original");
                await Check(5, error, "export", bad, "--format", "json", "--output", "out");
            }

            var text = files["Guide.ini"];
            var preview = await Check(0, null, "inspect", text);
            Assert.Equal(new string('界', 256), preview.GetProperty("value").GetString());
            Assert.Equal(256, preview.GetProperty("nextOffset").GetInt32());
            var raw = await Check(0, null, "export", text, "--format", "raw", "--output", "original");
            Assert.Equal(new string('界', 300) + "🚀end", File.ReadAllText(raw[0].GetProperty("path").GetString()!));
            var slice = await Check(0, null, "inspect", text, "--offset", "300", "--length", "2");
            Assert.Equal("🚀e", slice.GetProperty("value").GetString());
            Assert.Equal(302, slice.GetProperty("nextOffset").GetInt32());
            await Check(5, "unsupported", "export", text, "--format", "json", "--output", "out");
            foreach (var (term, expected) in new[] { ("Sheet.csv", "a,b"), ("Plain.yaml", "a: null"), ("Layout.xml", "<root>&external;</root>") })
                Assert.Equal(expected, (await Check(0, null, "inspect", files[term])).GetProperty("value").GetString());

            var options = files["Options.json"];
            var page = await Check(0, null, "inspect", options, "--limit", "1");
            Assert.Equal("中文", page[0].GetProperty("value").GetString());
            var children = await Check(0, null, "inspect", options, "--at", "/1");
            Assert.Equal("null", children[0].GetProperty("type").GetString());
            var saved = await Save(options);
            Assert.Equal(JsonValueKind.Null, saved.GetProperty("values")[0].ValueKind);
            Assert.Equal(42, saved.GetProperty("values")[1].GetInt32());
            await Check(4, "output_exists", "export", options, "--format", "json", "--output", "out");

            var words = files["Words.locres"];
            await Check(0, null, "inspect", words);
            var ns = (await Save(words))[0];
            Assert.Equal("Menu", ns.GetProperty("namespace").GetString());
            var entry = ns.GetProperty("entries")[0];
            Assert.Equal("Play", entry.GetProperty("key").GetString());
            Assert.Equal("开始", entry.GetProperty("translation").GetString());
            Assert.Equal(73, entry.GetProperty("sourceStringHash").GetInt32());
            var meta = files["Target.locmeta"];
            await Check(0, null, "inspect", meta);
            Assert.Equal("zh", (await Save(meta)).GetProperty("compiledCultures")[1].GetString());
            foreach (var term in new[] { "Invalid.txt", "Bad.json", "Broken.locres" })
            {
                var id = files[term];
                await Check(5, "decode_failed", "inspect", id);
                if (term != "Invalid.txt") await Check(5, "decode_failed", "export", id, "--format", "json", "--output", "out");
            }
            await Check(2, "invalid_argument", "inspect", profile);
            await Check(2, "invalid_argument", "export", profile, "--format", "json", "--output", "out");
            var sidecar = options.Replace("Options.json", "Options.uexp");
            await Check(3, "not_found", "inspect", sidecar);
            await Check(3, "not_found", "export", sidecar, "--format", "json", "--output", "out");
            File.WriteAllLines(Path.Combine(directory.FullName, "documents.txt"), [options, words]);
            var batch = await Check(0, null, "export", "--ids-file", "documents.txt", "--format", "json", "--output", "many");
            Assert.Equal(2, batch.GetArrayLength());
            File.WriteAllText(Path.Combine(root.FullName, "Changed.ini"), "new");
            await Check(4, "stale_id", "inspect", options);
            await Check(4, "stale_id", "export", options, "--format", "json", "--output", "retry");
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
    public async Task ShaderDocuments(bool independent)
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
            File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "documents/Globals.pak"), Path.Combine(root.FullName, "Globals.pak"));
            File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "documents/Shaders.pak"), Path.Combine(root.FullName, "Shaders.pak"));
            await Use("GAME_UE4_27");
            var files = await Files();
            var global = files["DemoGLOBALShaderCache-PCD3D_SM5.BIN"];
            var header = await Check(0, null, "inspect", global);
            Assert.True(header[0].GetProperty("value").GetBoolean());
            Assert.Equal(1, header[1].GetProperty("value").GetInt32());
            var receipt = (await Check(0, null, "export", global, "--format", "json", "--output", "globals"))[0];
            Receipt(receipt, global);
            Assert.StartsWith(Path.Combine(directory.FullName, "globals") + Path.DirectorySeparatorChar, receipt.GetProperty("path").GetString());
            var cache = Read(receipt);
            Assert.True(cache.GetProperty("headerOnly").GetBoolean());
            Assert.Equal(1, cache.GetProperty("declaredResourceCount").GetInt32());
            await Check(5, "decode_failed", "inspect", files["ShortGlobalShaderCache.bin"]);
            await Check(5, "decode_failed", "export", files["TruncatedGlobalShaderCache.bin"], "--format", "json", "--output", "bad-global");

            var types = files["ShaderTypes.stinfo"];
            var page = await Check(0, null, "inspect", types);
            Assert.Equal("array", page[0].GetProperty("type").GetString());
            Assert.Equal(3, page[0].GetProperty("count").GetInt32());
            Assert.Equal("FEDCBA9876543210", (await Check(0, null, "inspect", types, "--at", "/0/0/1")).GetProperty("value").GetString());
            Assert.Equal("00000000000000A5", (await Check(0, null, "inspect", types, "--at", "/0/1/0")).GetProperty("value").GetString());
            var typesReceipt = (await Check(0, null, "export", types, "--format", "json", "--output", "types"))[0];
            Receipt(typesReceipt, types);
            var typesDocument = Read(typesReceipt);
            Assert.Equal("0123456789ABCDEF", typesDocument.GetProperty("data")[0][0].GetString());
            Assert.Equal("FEDCBA9876543210", typesDocument.GetProperty("data")[0][1].GetString());
            Assert.Equal("00000000000000A5", typesDocument.GetProperty("data")[1][0].GetString());
            Assert.Equal(0, typesDocument.GetProperty("data")[2].GetArrayLength());

            foreach (var name in new[] { "Empty.stinfo", "Truncated.stinfo", "NegativeCount.stinfo", "HugeCount.stinfo", "Trailing.stinfo" })
                await Check(5, "decode_failed", "inspect", files[name]);
            await Check(5, "decode_failed", "export", files["Empty.stinfo"], "--format", "json", "--output", "bad-types");
            await Check(5, "decode_failed", "export", files["HugeCount.stinfo"], "--format", "json", "--output", "bad-types");
            await Check(5, "decode_failed", "inspect", files["GlobalShaderCache-TEST.bin"]);
            await Check(5, "unsupported", "inspect", files["StoreArchive8.ushadercode"]);
            await Check(5, "decode_failed", "export", files["GlobalShaderCache-TEST.bin"], "--format", "json", "--output", "bad-types");

            var compute = files["Compute24.upipelinecache"];
            var computePage = await Check(0, null, "inspect", compute, "--limit", "1");
            Assert.Equal("header", computePage[0].GetProperty("name").GetString());
            var computeReceipt = (await Check(0, null, "export", compute, "--format", "json", "--output", "pso-compute"))[0];
            Receipt(computeReceipt, compute);
            var computeDoc = Read(computeReceipt);
            var computeHeader = computeDoc.GetProperty("header");
            Assert.Equal(24, computeHeader.GetProperty("version").GetInt32());
            Assert.Equal(0x01020304u, computeHeader.GetProperty("gameVersion").GetUInt32());
            Assert.Equal(7, computeHeader.GetProperty("platform").GetInt32());
            Assert.Equal("112233445566778899AABBCCDDEEFF00", computeHeader.GetProperty("guid").GetString());
            Assert.Equal(73UL, computeHeader.GetProperty("tableOffset").GetUInt64());
            Assert.Equal(0x1122334455667788UL, computeHeader.GetProperty("lastGCUnixTime").GetUInt64());
            var computeToc = computeDoc.GetProperty("toc");
            Assert.Equal(2, computeToc.GetProperty("sortedOrder").GetInt32());
            Assert.False(computeToc.TryGetProperty("sharedGuid", out _));
            var computeEntry = computeToc.GetProperty("entries")[0];
            Assert.Equal(0x01020304u, computeEntry.GetProperty("key").GetUInt32());
            Assert.Equal(49UL, computeEntry.GetProperty("fileOffset").GetUInt64());
            Assert.Equal(24UL, computeEntry.GetProperty("fileSize").GetUInt64());
            Assert.Equal("112233445566778899AABBCCDDEEFF00", computeEntry.GetProperty("fileGuid").GetString());
            var computeStats = computeEntry.GetProperty("stats");
            Assert.Equal(10, computeStats.GetProperty("firstFrameUsed").GetInt64());
            Assert.Equal(20, computeStats.GetProperty("lastFrameUsed").GetInt64());
            Assert.Equal(30UL, computeStats.GetProperty("createCount").GetUInt64());
            Assert.Equal(40, computeStats.GetProperty("totalBindCount").GetInt64());
            Assert.Equal(0xAABBCCDDu, computeStats.GetProperty("psoHash").GetUInt32());
            Assert.Equal("A0A1A2A3A4A5A6A7A8A9AAABACADAEAFB0B1B2B3", computeEntry.GetProperty("shaders")[0].GetString());
            Assert.Equal(0x1122334455667788UL, computeEntry.GetProperty("usageMask").GetUInt64());
            Assert.Equal(0, computeEntry.GetProperty("engineFlags").GetInt32());
            Assert.Equal(123456789L, computeEntry.GetProperty("lastUsedUnixTime").GetInt64());
            var computePso = computeDoc.GetProperty("psos")[0];
            Assert.Equal(0x01020304u, computePso.GetProperty("key").GetUInt32());
            Assert.Equal("compute", computePso.GetProperty("type").GetString());
            Assert.Equal("000102030405060708090A0B0C0D0E0F10111213",
                computePso.GetProperty("compute").GetProperty("shader").GetString());

            var graphics = files["Graphics28.upipelinecache"];
            var psoType = await Check(0, null, "inspect", graphics, "--at", "/2/0/1");
            Assert.Equal("graphics", psoType.GetProperty("value").GetString());
            var graphicsReceipt = (await Check(0, null, "export", graphics, "--format", "json", "--output", "pso-graphics"))[0];
            Receipt(graphicsReceipt, graphics);
            var graphicsDoc = Read(graphicsReceipt);
            Assert.Equal(28, graphicsDoc.GetProperty("header").GetProperty("version").GetInt32());
            var graphicsToc = graphicsDoc.GetProperty("toc");
            Assert.Equal(1, graphicsToc.GetProperty("sortedOrder").GetInt32());
            Assert.Equal("0A1B2C3D4E5F60718293A4B5C6D7E8F9", graphicsToc.GetProperty("sharedGuid").GetString());
            var graphicsEntry = graphicsToc.GetProperty("entries")[0];
            Assert.Equal("0A1B2C3D4E5F60718293A4B5C6D7E8F9", graphicsEntry.GetProperty("fileGuid").GetString());
            Assert.Equal(11, graphicsEntry.GetProperty("stats").GetProperty("firstFrameUsed").GetInt64());
            Assert.Equal(44, graphicsEntry.GetProperty("stats").GetProperty("totalBindCount").GetInt64());
            Assert.Equal(0x12345678u, graphicsEntry.GetProperty("stats").GetProperty("psoHash").GetUInt32());
            Assert.Equal("E0E1E2E3E4E5E6E7E8E9EAEBECEDEEEFF0F1F2F3", graphicsEntry.GetProperty("shaders")[0].GetString());
            Assert.Equal(0xF0E0D0C0B0A09080UL, graphicsEntry.GetProperty("usageMask").GetUInt64());
            Assert.Equal(0x0102, graphicsEntry.GetProperty("engineFlags").GetInt32());
            Assert.Equal(0x0102030405060708L, graphicsEntry.GetProperty("lastUsedUnixTime").GetInt64());
            var graphicsPso = graphicsDoc.GetProperty("psos")[0];
            Assert.Equal("graphics", graphicsPso.GetProperty("type").GetString());
            var graphicsDesc = graphicsPso.GetProperty("graphics");
            var graphicsShaders = graphicsDesc.GetProperty("shaders");
            Assert.Equal("101112131415161718191A1B1C1D1E1F20212223", graphicsShaders.GetProperty("vertex").GetString());
            Assert.Equal("303132333435363738393A3B3C3D3E3F40414243", graphicsShaders.GetProperty("fragment").GetString());
            Assert.Equal("505152535455565758595A5B5C5D5E5F60616263", graphicsShaders.GetProperty("geometry").GetString());
            Assert.False(graphicsShaders.TryGetProperty("hull", out _));
            Assert.Equal("B0B1B2B3B4B5B6B7B8B9BABBBCBDBEBFC0C1C2C3", graphicsShaders.GetProperty("mesh").GetString());
            Assert.Equal("D0D1D2D3D4D5D6D7D8D9DADBDCDDDEDFE0E1E2E3", graphicsShaders.GetProperty("amplification").GetString());
            var vertex = graphicsDesc.GetProperty("vertexDescriptor")[0];
            Assert.Equal(1, vertex.GetProperty("streamIndex").GetInt32());
            Assert.Equal(2, vertex.GetProperty("offset").GetInt32());
            Assert.Equal(3, vertex.GetProperty("type").GetInt32());
            Assert.Equal(4, vertex.GetProperty("attributeIndex").GetInt32());
            Assert.Equal(5, vertex.GetProperty("stride").GetInt32());
            Assert.Equal(6, vertex.GetProperty("useInstanceIndex").GetInt32());
            var blend = graphicsDesc.GetProperty("blendState");
            Assert.Equal(8, blend.GetProperty("renderTargets").GetArrayLength());
            var target = blend.GetProperty("renderTargets")[0];
            Assert.Equal(1, target.GetProperty("colorBlendOp").GetInt32());
            Assert.Equal(6, target.GetProperty("alphaDestBlend").GetInt32());
            Assert.Equal(7, target.GetProperty("colorWriteMask").GetInt32());
            Assert.True(blend.GetProperty("independentRenderTargetBlendStates").GetBoolean());
            Assert.True(blend.GetProperty("alphaToCoverage").GetBoolean());
            var rasterizer = graphicsDesc.GetProperty("rasterizerState");
            Assert.Equal(1.5, rasterizer.GetProperty("depthBias").GetDouble());
            Assert.Equal(-2.5, rasterizer.GetProperty("slopeScaleDepthBias").GetDouble());
            Assert.Equal(2, rasterizer.GetProperty("fillMode").GetInt32());
            Assert.Equal(1, rasterizer.GetProperty("cullMode").GetInt32());
            Assert.Equal(1, rasterizer.GetProperty("depthClipMode").GetInt32());
            Assert.True(rasterizer.GetProperty("allowMSAA").GetBoolean());
            Assert.False(rasterizer.TryGetProperty("enableLineAA", out _));
            var depthStencil = graphicsDesc.GetProperty("depthStencilState");
            Assert.True(depthStencil.GetProperty("enableDepthWrite").GetBoolean());
            Assert.Equal(2, depthStencil.GetProperty("depthTest").GetInt32());
            Assert.Equal(5, depthStencil.GetProperty("backFacePassStencilOp").GetInt32());
            Assert.Equal(15, depthStencil.GetProperty("stencilReadMask").GetInt32());
            Assert.Equal(240, depthStencil.GetProperty("stencilWriteMask").GetInt32());
            Assert.Equal(1, graphicsDesc.GetProperty("renderTargetsActive").GetInt32());
            Assert.Equal(4, graphicsDesc.GetProperty("msaaSamples").GetInt32());
            Assert.Equal(1, graphicsDesc.GetProperty("primitiveType").GetInt32());
            Assert.Equal(2, graphicsDesc.GetProperty("depthStencilFormat").GetInt32());
            Assert.Equal(5UL, graphicsDesc.GetProperty("depthStencilFlags").GetUInt64());
            Assert.Equal(1, graphicsDesc.GetProperty("renderTargetFormats")[0].GetInt32());
            Assert.Equal(33554432UL, graphicsDesc.GetProperty("renderTargetFlags")[0].GetUInt64());
            Assert.Equal(1, graphicsDesc.GetProperty("depthLoad").GetInt32());
            Assert.Equal(2, graphicsDesc.GetProperty("stencilLoad").GetInt32());
            Assert.Equal(1, graphicsDesc.GetProperty("depthStore").GetInt32());
            Assert.Equal(2, graphicsDesc.GetProperty("stencilStore").GetInt32());
            Assert.Equal(1, graphicsDesc.GetProperty("subpassHint").GetInt32());
            Assert.Equal(2, graphicsDesc.GetProperty("subpassIndex").GetInt32());
            Assert.Equal(3, graphicsDesc.GetProperty("multiViewCount").GetInt32());
            Assert.True(graphicsDesc.GetProperty("hasFragmentDensityAttachment").GetBoolean());
            Assert.True(graphicsDesc.GetProperty("depthBounds").GetBoolean());

            var emptyCache = files["EmptyCache.upipelinecache"];
            var emptyReceipt = (await Check(0, null, "export", emptyCache, "--format", "json", "--output", "pso-empty"))[0];
            Receipt(emptyReceipt, emptyCache);
            var emptyDoc = Read(emptyReceipt);
            Assert.Equal(0, emptyDoc.GetProperty("toc").GetProperty("entries").GetArrayLength());
            Assert.Equal(0, emptyDoc.GetProperty("psos").GetArrayLength());
            await Check(5, "decode_failed", "inspect", files["Shader.upipelinecache"]);
            await Check(5, "decode_failed", "export", files["Shader.upipelinecache"], "--format", "json", "--output", "bad-pso");
            foreach (var name in new[] { "Old19.upipelinecache", "Future29.upipelinecache", "RayTrace28.upipelinecache" })
                await Check(5, "unsupported", "inspect", files[name]);
            await Check(5, "unsupported", "export", files["Future29.upipelinecache"], "--format", "json", "--output", "bad-pso");
            await Check(5, "unsupported", "export", files["RayTrace28.upipelinecache"], "--format", "json", "--output", "bad-pso");

            var pakOld = files["PakArchive.ushaderbytecode"];
            var pakPage = await Check(0, null, "inspect", pakOld, "--limit", "1");
            Assert.Equal("archiveVersion", pakPage[0].GetProperty("name").GetString());
            Assert.Equal(2, pakPage[0].GetProperty("value").GetInt32());
            Assert.Equal("0102030405060708090A0B0C0D0E0F1011121314",
                (await Check(0, null, "inspect", pakOld, "--at", "/1/0/0")).GetProperty("value").GetString());
            var pakReceipt = (await Check(0, null, "export", pakOld, "--format", "json", "--output", "pak-old"))[0];
            Receipt(pakReceipt, pakOld);
            var pakDocument = Read(pakReceipt);
            Assert.Equal(2, pakDocument.GetProperty("archiveVersion").GetInt32());
            var pakShaders = pakDocument.GetProperty("serializedShaders");
            Assert.Equal("0102030405060708090A0B0C0D0E0F1011121314", pakShaders.GetProperty("shaderMapHashes")[0].GetString());
            Assert.Equal("A0A1A2A3A4A5A6A7A8A9AAABACADAEAFB0B1B2B3", pakShaders.GetProperty("shaderHashes")[0].GetString());
            Assert.Equal("C0C1C2C3C4C5C6C7C8C9CACBCCCDCECFD0D1D2D3", pakShaders.GetProperty("shaderHashes")[1].GetString());
            var pakMap = pakShaders.GetProperty("shaderMapEntries")[1];
            Assert.Equal(2, pakMap.GetProperty("shaderIndicesOffset").GetInt32());
            Assert.Equal(1, pakMap.GetProperty("numShaders").GetInt32());
            Assert.Equal(1, pakMap.GetProperty("firstPreloadIndex").GetInt32());
            Assert.Equal(1, pakMap.GetProperty("numPreloadEntries").GetInt32());
            var pakCode = pakShaders.GetProperty("shaderEntries")[1];
            Assert.Equal(4, pakCode.GetProperty("offset").GetInt32());
            Assert.Equal(5, pakCode.GetProperty("size").GetInt32());
            Assert.Equal(5, pakCode.GetProperty("uncompressedSize").GetInt32());
            Assert.Equal(3, pakCode.GetProperty("frequency").GetInt32());
            Assert.Equal(5, pakShaders.GetProperty("preloadEntries")[1].GetProperty("size").GetInt64());
            Assert.Equal(new[] { 0, 1, 0 }, pakShaders.GetProperty("shaderIndices").EnumerateArray().Select(value => value.GetInt32()).ToArray());
            var pakText = File.ReadAllText(pakReceipt.GetProperty("path").GetString()!);
            Assert.DoesNotContain("DEADBEEF", pakText);
            Assert.DoesNotContain("shaderCode", pakText);
            foreach (var name in new[] { "EmptyShaderArchive.ushaderbytecode", "PakTruncated.ushaderbytecode", "PakHugeCount.ushaderbytecode" })
                await Check(5, "decode_failed", "inspect", files[name]);
            await Check(5, "unsupported", "inspect", files["PakVersion.ushaderbytecode"]);
            await Check(5, "decode_failed", "export", files["PakTruncated.ushaderbytecode"], "--format", "json", "--output", "bad-pak");
            await Check(5, "unsupported", "export", files["PakVersion.ushaderbytecode"], "--format", "json", "--output", "bad-pak");

            var rawIds = new[] { global, types, files["Truncated.stinfo"], pakOld, files["StoreArchive.ushaderbytecode"], compute, files["Shader.upipelinecache"], files["Future29.upipelinecache"] };
            var raw = (await Check(0, null, ["export", .. rawIds, "--format", "raw", "--output", "raw-shaders"])).EnumerateArray()
                .ToDictionary(item => Path.GetFileName(item.GetProperty("path").GetString()!), item => item);
            Receipt(raw["DemoGLOBALShaderCache-PCD3D_SM5.BIN"], global);
            Assert.Equal(160, raw["DemoGLOBALShaderCache-PCD3D_SM5.BIN"].GetProperty("bytes").GetInt64());
            Receipt(raw["ShaderTypes.stinfo"], types);
            Receipt(raw["Truncated.stinfo"], files["Truncated.stinfo"]);
            Receipt(raw["PakArchive.ushaderbytecode"], pakOld);
            Receipt(raw["StoreArchive.ushaderbytecode"], files["StoreArchive.ushaderbytecode"]);
            Receipt(raw["Compute24.upipelinecache"], compute);
            Receipt(raw["Shader.upipelinecache"], files["Shader.upipelinecache"]);
            Receipt(raw["Future29.upipelinecache"], files["Future29.upipelinecache"]);
            Assert.Equal(12, raw["Future29.upipelinecache"].GetProperty("bytes").GetInt64());
            Assert.Equal(Convert.FromHexString("0300000002000000EFCDAB89674523011032547698BADCFE01000000A50000000000000000000000"),
                File.ReadAllBytes(raw["ShaderTypes.stinfo"].GetProperty("path").GetString()!));
            Assert.Equal(Convert.FromHexString("0300000002000000EFCDAB89674523011032547698BADCFE01000000A50000000000000000000000"),
                File.ReadAllBytes(raw["Shader.upipelinecache"].GetProperty("path").GetString()!));
            var rawCompute = File.ReadAllBytes(raw["Compute24.upipelinecache"].GetProperty("path").GetString()!);
            Assert.Equal("4843414345504950", Convert.ToHexString(rawCompute.AsSpan(0, 8)));
            Assert.Equal(24u, BinaryPrimitives.ReadUInt32LittleEndian(rawCompute.AsSpan(8, 4)));
            Assert.Equal(16, raw["Truncated.stinfo"].GetProperty("bytes").GetInt64());
            Assert.Equal(207, raw["PakArchive.ushaderbytecode"].GetProperty("bytes").GetInt64());
            Assert.Equal(72, raw["StoreArchive.ushaderbytecode"].GetProperty("bytes").GetInt64());

            await Use("GAME_UE5_0");
            files = await Files();
            var storeOld = files["StoreArchive.ushaderbytecode"];
            var storeOldReceipt = (await Check(0, null, "export", storeOld, "--format", "json", "--output", "store-old"))[0];
            Receipt(storeOldReceipt, storeOld);
            var storeOldDocument = Read(storeOldReceipt);
            Assert.Equal(1, storeOldDocument.GetProperty("archiveVersion").GetInt32());
            var oldShaders = storeOldDocument.GetProperty("serializedShaders");
            Assert.Equal("00112233445566778899AABBCCDDEEFF01234567", oldShaders.GetProperty("shaderMapHashes")[0].GetString());
            Assert.Equal("89ABCDEF0123456789ABCDEF0123456789ABCDEF", oldShaders.GetProperty("shaderHashes")[0].GetString());
            Assert.Equal(0, oldShaders.GetProperty("shaderGroupIoHashes").GetArrayLength());
            Assert.Equal(0, oldShaders.GetProperty("shaderEntries").GetArrayLength());
            Assert.Equal("89ABCDEF0123456789ABCDEF0123456789ABCDEF",
                (await Check(0, null, "inspect", storeOld, "--at", "/1/1/0")).GetProperty("value").GetString());

            await Use("GAME_UE5_8");
            files = await Files();
            var pakNew = files["PakArchive8.ushadercode"];
            var pakNewReceipt = (await Check(0, null, "export", pakNew, "--format", "json", "--output", "pak-new"))[0];
            Receipt(pakNewReceipt, pakNew);
            var pakNewDocument = Read(pakNewReceipt);
            Assert.Equal(2, pakNewDocument.GetProperty("archiveVersion").GetInt32());
            var newShaders = pakNewDocument.GetProperty("serializedShaders");
            Assert.Equal("1122334455667788", newShaders.GetProperty("shaderMapHashes")[0].GetString());
            Assert.Equal("99AABBCCDDEEFF00", newShaders.GetProperty("shaderHashes")[0].GetString());
            Assert.Equal(1, newShaders.GetProperty("shaderMapEntries")[0].GetProperty("numShaders").GetInt32());
            Assert.Equal(4, newShaders.GetProperty("shaderEntries")[0].GetProperty("size").GetInt32());
            Assert.Equal(1, newShaders.GetProperty("shaderEntries")[0].GetProperty("frequency").GetInt32());
            Assert.Equal(0, newShaders.GetProperty("preloadEntries").GetArrayLength());
            Assert.Equal(0, newShaders.GetProperty("shaderIndices")[0].GetInt32());

            var psoNew = files["Graphics28.upipelinecache"];
            var psoNewReceipt = (await Check(0, null, "export", psoNew, "--format", "json", "--output", "pso-new"))[0];
            Receipt(psoNewReceipt, psoNew);
            var psoNewDocument = Read(psoNewReceipt);
            Assert.Equal(28, psoNewDocument.GetProperty("header").GetProperty("version").GetInt32());
            Assert.Equal("101112131415161718191A1B1C1D1E1F20212223",
                psoNewDocument.GetProperty("psos")[0].GetProperty("graphics").GetProperty("shaders").GetProperty("vertex").GetString());

            var storeNew = files["StoreArchive8.ushadercode"];
            var storePage = await Check(0, null, "inspect", storeNew, "--limit", "1");
            Assert.Equal("archiveVersion", storePage[0].GetProperty("name").GetString());
            Assert.Equal("0102030405060708090A0B08",
                (await Check(0, null, "inspect", storeNew, "--at", "/1/2/0")).GetProperty("value").GetString());
            var storeNewReceipt = (await Check(0, null, "export", storeNew, "--format", "json", "--output", "store-new"))[0];
            Receipt(storeNewReceipt, storeNew);
            var storeNewDocument = Read(storeNewReceipt);
            Assert.Equal(1, storeNewDocument.GetProperty("archiveVersion").GetInt32());
            var ioShaders = storeNewDocument.GetProperty("serializedShaders");
            Assert.Equal("0F1E2D3C4B5A6978", ioShaders.GetProperty("shaderMapHashes")[0].GetString());
            Assert.Equal("1020304050607080", ioShaders.GetProperty("shaderHashes")[0].GetString());
            Assert.Equal("90A0B0C0D0E0F001", ioShaders.GetProperty("shaderHashes")[1].GetString());
            Assert.Equal("0102030405060708090A0B08", ioShaders.GetProperty("shaderGroupIoHashes")[0].GetString());
            var ioMap = ioShaders.GetProperty("shaderMapEntries")[0];
            Assert.Equal(0, ioMap.GetProperty("shaderIndicesOffset").GetInt32());
            Assert.Equal(2, ioMap.GetProperty("numShaders").GetInt32());
            var ioCode = ioShaders.GetProperty("shaderEntries")[1];
            Assert.Equal(3, ioCode.GetProperty("frequency").GetInt32());
            Assert.Equal(5, ioCode.GetProperty("shaderGroupIndex").GetInt32());
            Assert.Equal(7, ioCode.GetProperty("uncompressedOffsetInGroup").GetInt32());
            var ioGroup = ioShaders.GetProperty("shaderGroupEntries")[0];
            Assert.Equal(16, ioGroup.GetProperty("uncompressedSize").GetInt32());
            Assert.Equal(12, ioGroup.GetProperty("compressedSize").GetInt32());
            Assert.Equal(new[] { 0, 1 }, ioShaders.GetProperty("shaderIndices").EnumerateArray().Select(value => value.GetInt32()).ToArray());
            foreach (var name in new[] { "PakTrailing.ushadercode", "StoreTruncated.ushadercode", "StoreHugeCount.ushadercode", "StoreTrailing.ushaderbytecode" })
                await Check(5, "decode_failed", "inspect", files[name]);
            await Check(5, "decode_failed", "export", files["StoreHugeCount.ushadercode"], "--format", "json", "--output", "bad-store");

            await Use("GAME_UE6_0");
            files = await Files();
            var store6 = files["StoreArchive8.ushadercode"];
            var store6Receipt = (await Check(0, null, "export", store6, "--format", "json", "--output", "store-ue6"))[0];
            Receipt(store6Receipt, store6);
            Assert.Equal("0F1E2D3C4B5A6978", Read(store6Receipt).GetProperty("serializedShaders").GetProperty("shaderMapHashes")[0].GetString());
            var pak6 = files["PakArchive8.ushadercode"];
            var pak6Receipt = (await Check(0, null, "export", pak6, "--format", "json", "--output", "pak-ue6"))[0];
            Receipt(pak6Receipt, pak6);
            Assert.Equal("1122334455667788", Read(pak6Receipt).GetProperty("serializedShaders").GetProperty("shaderMapHashes")[0].GetString());
            var pso6 = files["Compute24.upipelinecache"];
            var pso6Receipt = (await Check(0, null, "export", pso6, "--format", "json", "--output", "pso-ue6"))[0];
            Receipt(pso6Receipt, pso6);
            Assert.Equal("000102030405060708090A0B0C0D0E0F10111213",
                Read(pso6Receipt).GetProperty("psos")[0].GetProperty("compute").GetProperty("shader").GetString());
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
    public async Task PlainLuaAndTextVariants(bool independent)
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

        try
        {
            File.WriteAllText(profile, """{"game":"GAME_UE4_27","root":"data"}""");
            File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "documents/Pages.pak"), Path.Combine(root.FullName, "Pages.pak"));
            var files = (await Check(0, null, "search", "--kind", "file", "--limit", "100")).EnumerateArray()
                .ToDictionary(item => Path.GetFileName(item.GetProperty("path").GetString()!), item => item.GetProperty("id").GetString()!);

            var lua = new string('界', 254) + "\r\n🚀tail\nreturn 1\n";
            var preview = await Check(0, null, "inspect", files["Script.lua"]);
            Assert.Equal(new string('界', 254) + "\r\n", preview.GetProperty("value").GetString());
            Assert.Equal(256, preview.GetProperty("nextOffset").GetInt32());
            var boundary = await Check(0, null, "inspect", files["Script.lua"], "--offset", "254", "--length", "4");
            Assert.Equal("\r\n🚀t", boundary.GetProperty("value").GetString());
            Assert.Equal(258, boundary.GetProperty("nextOffset").GetInt32());
            var tail = await Check(0, null, "inspect", files["Script.lua"], "--offset", "256", "--length", "4096");
            Assert.Equal("🚀tail\nreturn 1\n", tail.GetProperty("value").GetString());
            Assert.Equal(JsonValueKind.Null, tail.GetProperty("nextOffset").ValueKind);

            var notes = await Check(0, null, "inspect", files["Notes.txt"]);
            Assert.Equal("first\r\n界面🚀\nlast", notes.GetProperty("value").GetString());
            Assert.Equal(JsonValueKind.Null, notes.GetProperty("nextOffset").ValueKind);
            var notesSlice = await Check(0, null, "inspect", files["Notes.txt"], "--offset", "5", "--length", "6");
            Assert.Equal("\r\n界面🚀\n", notesSlice.GetProperty("value").GetString());
            Assert.Equal(11, notesSlice.GetProperty("nextOffset").GetInt32());
            var yml = await Check(0, null, "inspect", files["Settings.yml"]);
            Assert.Equal("mode: \"中文\"\r\nrocket: 🚀\n", yml.GetProperty("value").GetString());
            Assert.Equal(JsonValueKind.Null, yml.GetProperty("nextOffset").ValueKind);

            foreach (var name in new[] { "Compiled.lua", "Compiled.luac" })
            {
                await Check(5, "unsupported", "inspect", files[name]);
                await Check(5, "unsupported", "export", files[name], "--format", "json", "--output", "out");
            }
            await Check(5, "decode_failed", "inspect", files["Binary.lua"]);
            foreach (var name in new[] { "Script.lua", "Notes.txt", "Settings.yml", "Binary.lua" })
                await Check(5, "unsupported", "export", files[name], "--format", "json", "--output", "out");

            (string Name, byte[] Bytes)[] expected =
            [
                ("Script.lua", Encoding.UTF8.GetBytes(lua)),
                ("Notes.txt", [0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes("first\r\n界面🚀\nlast")]),
                ("Settings.yml", Encoding.UTF8.GetBytes("mode: \"中文\"\r\nrocket: 🚀\n")),
                ("Compiled.lua", [0x1B, (byte)'L', (byte)'u', (byte)'a', 0x54, 0x00, 0x19, 0x93, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x01, 0x02, 0xFF]),
                ("Compiled.luac", [0x1B, (byte)'L', (byte)'u', (byte)'a', 0x53, 0x00, 0x19, 0x93, 0x0D, 0x0A, 0x1A, 0x0A, 0x01, 0x02]),
                ("Binary.lua", [0xFF, 0x00, 0xFE]),
            ];
            string[] rawArgs = ["export", .. expected.Select(item => files[item.Name]), "--format", "raw", "--output", "original"];
            var raw = await Check(0, null, rawArgs);
            var receipts = raw.EnumerateArray().ToDictionary(item => Path.GetFileName(item.GetProperty("path").GetString()!), item => item);
            foreach (var (name, bytes) in expected)
            {
                var receipt = receipts[name];
                Assert.Equal(files[name], receipt.GetProperty("id").GetString());
                Assert.True(receipt.GetProperty("written").GetBoolean());
                Assert.Equal(bytes.LongLength, receipt.GetProperty("bytes").GetInt64());
                Assert.Equal(bytes, File.ReadAllBytes(receipt.GetProperty("path").GetString()!));
            }
        }
        finally
        {
            if (!independent && OperatingSystem.IsWindows()) await Run(["daemon", "stop"], config: config);
            directory.Delete(true);
        }
    }
}
