using System.Text;
using System.Text.Json;
using CUE4Parse.Compression;
using CUE4Parse.FileProvider.Objects;
using CUE4Parse.UE4.Assets.Objects;
using CUE4Parse.UE4.Readers;
using CUE4Parse.UE4.Versions;
using Cue4X.Core;
using Xunit;

namespace Cue4X.Tests;

public sealed class PlainTextTests(CliHost host) : CliTestBase(host)
{
    public static TheoryData<string> TextExtensions => new()
    {
        "apx", "archive", "bat", "bf", "bl", "bm", "br", "cfg", "code-workspace", "cpp", "cptake",
        "crn", "cs", "css", "csv", "cube", "dat", "ddr", "dnearchive", "doc", "gitattributes",
        "gitignore", "glslfx", "h", "html", "ide", "ini", "ipl", "js", "json5", "license", "log",
        "lsd", "lua", "luac", "manifest", "md", "ocio", "pem", "playstats", "po", "projectstore",
        "py", "scss", "spi1d", "sql", "stumeta", "template", "tgc", "tps", "tsv", "txt", "udn",
        "uefnproject", "uparam", "uplugin", "upluginmanifest", "uproject", "uref", "usda", "uwt",
        "vdf", "verse", "vmodule", "wvh", "xml", "yaml", "yml", "zon"
    };

    private sealed class MemoryFile(string path, byte[] data, long? size = null) : GameFile(path, size ?? data.Length)
    {
        private static readonly VersionContainer Versions = new(EGame.GAME_UE4_27);

        public override bool IsEncrypted => false;
        public override CompressionMethod CompressionMethod => CompressionMethod.None;
        public override byte[] Read(FByteBulkDataHeader? header = null) => data;
        public override FArchive CreateReader(FByteBulkDataHeader? header = null) => new FByteArchive(Path, data, Versions);
    }

    [Theory]
    [MemberData(nameof(TextExtensions))]
    public void PinnedFModelTextExtensionIsInertText(string extension)
    {
        var content = $"# {extension} 界🚀\r\n";
        foreach (var name in new[] { $"Sample.{extension}", $"SAMPLE.{extension.ToUpperInvariant()}" })
        {
            var preview = Standalone.Open(new MemoryFile($"Fixture/Content/{name}", Encoding.UTF8.GetBytes(content)));
            Assert.Equal("text", preview.Type);
            Assert.Equal(content, preview.Value);
            Assert.Equal("", preview.At);
            Assert.Null(preview.Name);
            Assert.Null(preview.Children);
        }
    }

    [Fact]
    public void PlainTextKeepsEncodingLimitsSlicingAndPrecedence()
    {
        var markdown = new string('界', 255) + "🚀tail\n";
        var text = Assert.IsType<string>(
            Standalone.Open(new MemoryFile("Fixture/Content/Readme.md", Encoding.UTF8.GetBytes(markdown))).Value);
        Assert.Equal(new string('界', 255) + "🚀", Inspection.Slice(text, 0, 256).Text);
        Assert.Equal(256, Inspection.Slice(text, 0, 256).Next);
        Assert.Equal("界🚀ta", Inspection.Slice(text, 254, 4).Text);
        Assert.Equal(258, Inspection.Slice(text, 254, 4).Next);
        Assert.Equal("tail\n", Inspection.Slice(text, 256, 4096).Text);
        Assert.Null(Inspection.Slice(text, 256, 4096).Next);

        Assert.Equal("界🚀", Standalone.Open(new MemoryFile("Fixture/Content/Bom.md",
            [0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes("界🚀")])).Value);
        Assert.Equal("界🚀", Standalone.Open(new MemoryFile("Fixture/Content/Utf16.cfg",
            [0xFF, 0xFE, .. Encoding.Unicode.GetBytes("界🚀")])).Value);
        Assert.Equal("界🚀", Standalone.Open(new MemoryFile("Fixture/Content/Utf16.log",
            [0xFE, 0xFF, .. Encoding.BigEndianUnicode.GetBytes("界🚀")])).Value);

        Assert.Throws<InvalidDataException>(() =>
            Standalone.Open(new MemoryFile("Fixture/Content/Zero.log", [0x61, 0x00, 0x62])));
        Assert.Throws<DecoderFallbackException>(() =>
            Standalone.Open(new MemoryFile("Fixture/Content/Bad.py", [0xFF])));

        const int limit = 8 * 1024 * 1024;
        Assert.Equal("text", Standalone.Open(new MemoryFile("Fixture/Content/Limit.log", [], limit)).Type);
        Assert.Equal("unsupported", Assert.Throws<SelectionError>(() =>
            Standalone.Open(new MemoryFile("Fixture/Content/Large.log", [], limit + 1))).Code);

        byte[] bytecode = [0x1B, (byte)'L', (byte)'u', (byte)'a'];
        Assert.Equal("unsupported", Assert.Throws<SelectionError>(() =>
            Standalone.Open(new MemoryFile("Fixture/Content/Compiled.lua", bytecode))).Code);
        Assert.Equal("unsupported", Assert.Throws<SelectionError>(() =>
            Standalone.Open(new MemoryFile("Fixture/Content/Compiled.luac", bytecode))).Code);
        Assert.Equal("text", Standalone.Open(new MemoryFile("Fixture/Content/Bytes.md", bytecode)).Type);
        var preview = Standalone.Open(new MemoryFile("Fixture/Content/Compiled.luac", bytecode), input =>
        {
            Assert.Equal(bytecode, input);
            return "return 42";
        });
        Assert.Equal("text", preview.Type);
        Assert.Equal("return 42", preview.Value);

        Assert.Equal("object", Standalone.Open(new MemoryFile("Fixture/Content/Data.json", "{\"a\":1}"u8.ToArray())).Type);
        Assert.Equal("text", Standalone.Open(new MemoryFile("Fixture/Content/Data.json5", "{ // note\n a: 1 }"u8.ToArray())).Type);
        Assert.Throws<InvalidDataException>(() =>
            Standalone.Open(new MemoryFile("Fixture/Content/BrokenBinaryConfig.ini", "hello"u8.ToArray())));
        Assert.Equal("text", Standalone.Open(new MemoryFile("Fixture/Content/LICENSE", "opaque"u8.ToArray())).Type);
        Assert.Equal("unsupported", Assert.Throws<SelectionError>(() =>
            Standalone.Open(new MemoryFile("Fixture/Content/Blob", [.. Enumerable.Range(0, 256).Select(value => (byte)value)]))).Code);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PlainTextDocuments(bool independent)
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
            File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "documents/Text.pak"), Path.Combine(root.FullName, "Text.pak"));
            const string advertised = "txt, ini, csv, tsv, yaml, yml, xml, md, log, cfg, json5, verse, usda, uproject, uplugin, py, js, html, css, cs, sql";
            Assert.Contains(advertised, await Success("help", "inspect"));
            Assert.Contains(advertised, await Success("schema", "inspect"));

            var files = (await Check(0, null, "search", "--kind", "file", "--limit", "100")).EnumerateArray()
                .ToDictionary(item => Path.GetFileName(item.GetProperty("path").GetString()!), item => item.GetProperty("id").GetString()!);

            var readme = files["Readme.md"];
            var preview = await Check(0, null, "inspect", readme);
            Assert.Equal(new string('界', 255) + "🚀", preview.GetProperty("value").GetString());
            Assert.Equal(256, preview.GetProperty("nextOffset").GetInt32());
            var boundary = await Check(0, null, "inspect", readme, "--offset", "254", "--length", "4");
            Assert.Equal("界🚀ta", boundary.GetProperty("value").GetString());
            Assert.Equal(258, boundary.GetProperty("nextOffset").GetInt32());
            var tail = await Check(0, null, "inspect", readme, "--offset", "256", "--length", "4096");
            Assert.Equal("tail\n", tail.GetProperty("value").GetString());
            Assert.Equal(JsonValueKind.Null, tail.GetProperty("nextOffset").ValueKind);

            Assert.Equal("倍频=2\n", (await Check(0, null, "inspect", files["Engine.cfg"])).GetProperty("value").GetString());
            Assert.Equal("{ // note\n key: \"value\" }", (await Check(0, null, "inspect", files["Config.json5"])).GetProperty("value").GetString());
            Assert.Equal("<p>&external;</p>", (await Check(0, null, "inspect", files["Page.html"])).GetProperty("value").GetString());

            await Check(5, "decode_failed", "inspect", files["Zero.log"]);
            await Check(5, "decode_failed", "inspect", files["Broken.py"]);
            await Check(5, "unsupported", "export", readme, "--format", "json", "--output", "out");

            (string Name, byte[] Bytes)[] expected =
            [
                ("Readme.md", Encoding.UTF8.GetBytes(new string('界', 255) + "🚀tail\n")),
                ("Server.log", "log line\n"u8.ToArray()),
                ("Engine.cfg", [0xFF, 0xFE, .. Encoding.Unicode.GetBytes("倍频=2\n")]),
                ("Wide.log", [0xFE, 0xFF, .. Encoding.BigEndianUnicode.GetBytes("界\n")]),
                ("Config.json5", "{ // note\n key: \"value\" }"u8.ToArray()),
                ("Module.verse", Encoding.UTF8.GetBytes("option { Message := \"界🚀\" }\n")),
                ("Scene.usda", "#usda 1.0\n"u8.ToArray()),
                ("Project.uproject", "{\"FileVersion\":3}"u8.ToArray()),
                ("Plugin.uplugin", "{\"FileVersion\":3}"u8.ToArray()),
                ("Tool.py", "print(\"inert\")\n"u8.ToArray()),
                ("Page.html", "<p>&external;</p>"u8.ToArray()),
                ("Style.css", "body { color: red; }\n"u8.ToArray()),
                ("Program.cs", "class Demo {}\n"u8.ToArray()),
                ("Query.sql", "select * from rows;"u8.ToArray()),
                ("Sheet.tsv", "a\tb\n1\t2\n"u8.ToArray()),
                ("Zero.log", [0x61, 0x00, 0x62]),
                ("Broken.py", [0xFF, 0x00, 0xFE]),
            ];
            var raw = await Check(0, null, ["export", .. expected.Select(item => files[item.Name]), "--format", "raw", "--output", "original"]);
            var receipts = raw.EnumerateArray().ToDictionary(item => Path.GetFileName(item.GetProperty("path").GetString()!), item => item);
            Assert.Equal(expected.Length, receipts.Count);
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
