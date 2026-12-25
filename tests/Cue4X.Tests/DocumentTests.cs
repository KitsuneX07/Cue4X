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
            var schema = await Success("schema", command);
            Assert.Contains("BinaryConfig.ini", schema);
            Assert.Contains("locmeta", schema);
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
}
