using System.Text;
using System.Text.Json;
using Xunit;

namespace Cue4X.Tests;

public sealed class EmbeddedTests(CliHost host) : CliTestBase(host)
{
    [Fact]
    public async Task EmbeddedScriptDiscovery()
    {
        var help = await Success("help", "export");
        Assert.Contains("LuaScript Code", help);
        Assert.Contains("VerseDigest ReadableCode", help);
        var schema = await Success("schema", "export");
        Assert.Contains("LuaScript Code", schema);
        Assert.Contains("VerseDigest ReadableCode", schema);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task EmbeddedScripts(bool independent)
    {
        var directory = Directory.CreateTempSubdirectory();
        var profile = Path.Combine(directory.FullName, "demo.json");
        var config = directory.CreateSubdirectory("config").FullName;
        var root = directory.CreateSubdirectory("data");
        async Task<JsonElement> Check(int exit, string? code, params string[] args)
        {
            var result = await Run(independent ? [.. args, "--no-daemon"] : args, directory.FullName, config, profile);
            Assert.True(result.Exit == exit, result.Stderr + result.Stdout);
            if (code == null) Assert.Empty(result.Stderr);
            else Assert.Equal(code, JsonLine(result.Stderr).GetProperty("code").GetString());
            if (exit is 0 or 6) return JsonLine(result.Stdout).GetProperty("items");
            Assert.Empty(result.Stdout);
            return default;
        }
        async Task<string> Find(string name) =>
            (await Check(0, null, "search", name))[0].GetProperty("id").GetString()!;
        async Task<JsonElement[]> Slots(string package) =>
            (await Check(0, null, "inspect", package)).EnumerateArray().ToArray();

        try
        {
            File.WriteAllText(profile, """{"game":"GAME_UE4_27","root":"data"}""");
            File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "embedded", "Scripts.pak"), Path.Combine(root.FullName, "Scripts.pak"));
            string[] options = ["--format", "embedded", "--output", "out"];
            string[] badOptions = ["--format", "embedded", "--output", "bad"];

            var lua = await Find("LuaSource");
            var luaSlots = await Slots(lua);
            Assert.Equal(2, luaSlots.Length);
            Assert.Equal("LuaScript", luaSlots[0].GetProperty("type").GetString());
            var luaFiles = (await Check(0, null, ["export", lua, .. options]))[0].GetProperty("artifacts");
            Assert.Equal(2, luaFiles.GetArrayLength());
            byte[][] luaExpected =
            [
                Encoding.UTF8.GetBytes("return \"界🚀\"\r\n"),
                Encoding.UTF8.GetBytes("print(\"second\")\n")
            ];
            for (var i = 0; i < 2; i++)
            {
                var artifact = luaFiles[i];
                Assert.Equal(luaSlots[i].GetProperty("id").GetString(), artifact.GetProperty("owner").GetString());
                Assert.Equal(0, artifact.GetProperty("index").GetInt32());
                Assert.Equal(i == 0 ? "primary" : "embedded", artifact.GetProperty("role").GetString());
                Assert.Equal(i == 0 ? "LuaSource.lua" : "LuaSource_2.lua", Path.GetFileName(artifact.GetProperty("path").GetString()));
                Assert.Equal(luaExpected[i].LongLength, artifact.GetProperty("bytes").GetInt64());
                Assert.Equal(luaExpected[i], File.ReadAllBytes(artifact.GetProperty("path").GetString()!));
            }
            await Check(4, "output_exists", ["export", lua, .. options]);
            var exactLua = await Check(0, null, ["export", luaSlots[1].GetProperty("id").GetString()!, "--format", "embedded", "--output", "lua-exact"]);
            var exactLuaArtifact = exactLua[0].GetProperty("artifacts")[0];
            Assert.Equal("LuaSource.lua", Path.GetFileName(exactLuaArtifact.GetProperty("path").GetString()));
            Assert.Equal(luaExpected[1], File.ReadAllBytes(exactLuaArtifact.GetProperty("path").GetString()!));

            var verse = await Find("VerseSource");
            var verseSlots = await Slots(verse);
            Assert.Equal(2, verseSlots.Length);
            Assert.Equal("VerseDigest", verseSlots[0].GetProperty("type").GetString());
            var verseFiles = (await Check(0, null, ["export", verse, .. options]))[0].GetProperty("artifacts");
            Assert.Equal(2, verseFiles.GetArrayLength());
            byte[][] verseExpected =
            [
                [0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes("option { Message := \"界🚀\" }\r\n")],
                Encoding.UTF8.GetBytes("second := 2\n")
            ];
            for (var i = 0; i < 2; i++)
            {
                var artifact = verseFiles[i];
                Assert.Equal(verseSlots[i].GetProperty("id").GetString(), artifact.GetProperty("owner").GetString());
                Assert.Equal(0, artifact.GetProperty("index").GetInt32());
                Assert.Equal(i == 0 ? "primary" : "embedded", artifact.GetProperty("role").GetString());
                Assert.Equal(i == 0 ? "VerseSource.verse" : "VerseSource_2.verse", Path.GetFileName(artifact.GetProperty("path").GetString()));
                Assert.Equal(verseExpected[i].LongLength, artifact.GetProperty("bytes").GetInt64());
                Assert.Equal(verseExpected[i], File.ReadAllBytes(artifact.GetProperty("path").GetString()!));
            }

            var luaFailure = await Find("LuaFailure");
            var luaFailureSlots = await Slots(luaFailure);
            Assert.Equal(4, luaFailureSlots.Length);
            await Check(5, "unsupported", ["export", luaFailureSlots[0].GetProperty("id").GetString()!, .. badOptions]);
            await Check(5, "decode_failed", ["export", luaFailureSlots[1].GetProperty("id").GetString()!, .. badOptions]);
            await Check(5, "unsupported", ["export", luaFailureSlots[2].GetProperty("id").GetString()!, .. badOptions]);
            await Check(5, "unsupported", ["export", luaFailureSlots[3].GetProperty("id").GetString()!, .. badOptions]);
            await Check(5, "unsupported", ["export", luaFailure, .. badOptions]);
            var verseFailure = await Find("VerseFailure");
            var verseFailureSlots = await Slots(verseFailure);
            Assert.Equal(4, verseFailureSlots.Length);
            await Check(5, "decode_failed", ["export", verseFailureSlots[0].GetProperty("id").GetString()!, .. badOptions]);
            await Check(5, "decode_failed", ["export", verseFailureSlots[1].GetProperty("id").GetString()!, .. badOptions]);
            await Check(5, "unsupported", ["export", verseFailureSlots[2].GetProperty("id").GetString()!, .. badOptions]);
            await Check(5, "unsupported", ["export", verseFailureSlots[3].GetProperty("id").GetString()!, .. badOptions]);
            await Check(5, "unsupported", ["export", await Find("FakeSource"), .. badOptions]);
            Assert.False(Directory.Exists(Path.Combine(directory.FullName, "bad")));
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
    public async Task EmbeddedFiles(bool independent)
    {
        var directory = Directory.CreateTempSubdirectory();
        var profile = Path.Combine(directory.FullName, "demo.json");
        var config = directory.CreateSubdirectory("config").FullName;
        var root = directory.CreateSubdirectory("data");
        async Task<JsonElement> Check(int exit, string? code, params string[] args)
        {
            var result = await Run(independent ? [.. args, "--no-daemon"] : args, directory.FullName, config, profile);
            Assert.True(result.Exit == exit, result.Stderr + result.Stdout);
            if (code == null) Assert.Empty(result.Stderr);
            else Assert.Equal(code, JsonLine(result.Stderr).GetProperty("code").GetString());
            if (exit is 0 or 6) return JsonLine(result.Stdout).GetProperty("items");
            Assert.Empty(result.Stdout);
            return default;
        }
        async Task<string> Find(string name) =>
            (await Check(0, null, "search", name))[0].GetProperty("id").GetString()!;

        try
        {
            File.WriteAllText(profile, """{"game":"GAME_UE4_27","root":"data"}""");
            File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "embedded", "Inside.pak"), Path.Combine(root.FullName, "Inside.pak"));
            File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "embedded", "Vector.pak"), Path.Combine(root.FullName, "Vector.pak"));
            Assert.Contains("embedded", await Success("help", "export"));
            Assert.Contains("embedded", await Success("schema", "export"));
            var package = await Find("Toolbox");
            var slots = await Check(0, null, "inspect", package);
            var second = slots[1].GetProperty("id").GetString()!;
            string[] options = ["--format", "embedded", "--output", "out"];
            var vector = await Find("Vector");
            var icons = (await Check(0, null, ["export", vector, .. options]))[0].GetProperty("artifacts");
            Assert.Equal(2, icons.GetArrayLength());
            Assert.Equal("Icon_2.svg", Path.GetFileName(icons[1].GetProperty("path").GetString()));
            Assert.Equal("""<svg xmlns="http://www.w3.org/2000/svg"/>"""u8.ToArray(),
                File.ReadAllBytes(icons[0].GetProperty("path").GetString()!));
            await Check(5, "decode_failed", ["export", await Find("MissingSource"), .. options]);
            var files = (await Check(0, null, ["export", package, .. options]))[0].GetProperty("artifacts");
            Assert.Equal(2, files.GetArrayLength());
            for (var i = 0; i < 2; i++)
            {
                Assert.Equal(slots[i].GetProperty("id").GetString(), files[i].GetProperty("owner").GetString());
                Assert.Equal(0, files[i].GetProperty("index").GetInt32());
                var size = 3 + i * 2;
                Assert.Equal(Enumerable.Repeat((byte)size, size), File.ReadAllBytes(files[i].GetProperty("path").GetString()!));
            }
            await Check(4, "output_exists", ["export", package, .. options]);
            await Check(5, "unsupported", ["export", slots[2].GetProperty("id").GetString()!, .. options]);
            await Check(5, "unsupported", ["export", await Find("Other"), .. options]);
            var exact = await Check(0, null, "export", second, "--format", "embedded", "--output", "exact");
            Assert.Equal(new byte[] { 5, 5, 5, 5, 5 }, File.ReadAllBytes(exact[0].GetProperty("path").GetString()!));
            var library = await Find("Library");
            var bank = (await Check(0, null, ["export", library, .. options]))[0].GetProperty("artifacts");
            Assert.Equal(3, bank.GetArrayLength());
            Assert.Equal("BKHD\x10\0\0\0H\0\0\0e\0\0\0\0\0\0\0\0\0\0\0"u8.ToArray(),
                File.ReadAllBytes(bank[0].GetProperty("path").GetString()!));
            Assert.Equal("RIFF\x04\0\0\0WAVE"u8.ToArray(), File.ReadAllBytes(bank[1].GetProperty("path").GetString()!));
            Assert.Equal("RIFF\x04\0\0\0WAVEJUNK\0\0\0\0"u8.ToArray(), File.ReadAllBytes(bank[2].GetProperty("path").GetString()!));
            await Check(2, "invalid_argument", "export", package, await Find("Unsafe"), "--format", "embedded", "--output", "unsafe", "--overwrite");
            Assert.False(Directory.Exists(Path.Combine(directory.FullName, "unsafe")));
            await Check(5, "decode_failed", "export", await Find("Broken"), "--format", "embedded", "--output", "broken");
            Assert.False(Directory.Exists(Path.Combine(directory.FullName, "broken")));
            await Check(2, "invalid_argument", "export", package, second, "--format", "embedded", "--output", "duplicate", "--overwrite");
            Assert.False(Directory.Exists(Path.Combine(directory.FullName, "duplicate")));
            await Check(2, "invalid_argument", "export", package, "--format", "embedded", "--output", "data");
            var blocked = Path.Combine(directory.FullName, "blocked");
            Directory.CreateDirectory(blocked);
            var existing = Path.Combine(blocked, Path.GetFileName(files[1].GetProperty("path").GetString()!));
            File.WriteAllText(existing, "keep");
            await Check(4, "output_exists", "export", package, "--format", "embedded", "--output", "blocked");
            Assert.Equal("keep", File.ReadAllText(existing));
            Assert.Single(Directory.GetFiles(blocked));
            await Check(0, null, "export", package, "--format", "embedded", "--output", "blocked", "--overwrite");
            Assert.Equal(new byte[] { 5, 5, 5, 5, 5 }, File.ReadAllBytes(existing));
            File.WriteAllLines(Path.Combine(directory.FullName, "ids.txt"), [package, second]);
            var batch = await Check(0, null, "export", "--ids-file", "ids.txt", "--format", "embedded", "--output", "many");
            Assert.Equal(2, batch.GetArrayLength());
            Assert.Equal(second, batch[1].GetProperty("artifacts")[0].GetProperty("owner").GetString());
            File.WriteAllLines(Path.Combine(directory.FullName, "ids.txt"), [second, package]);
            var reverse = await Check(0, null, "export", "--ids-file", "ids.txt", "--format", "embedded", "--output", "reverse");
            Assert.Equal(second, reverse[0].GetProperty("artifacts")[0].GetProperty("owner").GetString());
            Assert.Equal(2, reverse[1].GetProperty("artifacts").GetArrayLength());
            var occupied = Path.Combine(directory.FullName, "occupied", Path.GetRelativePath(
                Path.Combine(directory.FullName, "many"), Path.GetDirectoryName(batch[1].GetProperty("path").GetString()!)!));
            Directory.CreateDirectory(Path.GetDirectoryName(occupied)!);
            File.WriteAllText(occupied, "keep");
            await Check(2, "invalid_argument", "export", "--ids-file", "ids.txt", "--format", "embedded", "--output", "occupied", "--overwrite");
            Assert.Equal("keep", File.ReadAllText(occupied));
            Assert.Single(Directory.GetFileSystemEntries(Path.GetDirectoryName(occupied)!));
            var mixed = await Check(6, "partial", ["export", await Find("Movie"), await Find("Chunks"), await Find("Empty"), .. options]);
            Assert.Equal(Enumerable.Repeat((byte)7, 7), File.ReadAllBytes(mixed[0].GetProperty("path").GetString()!));
            Assert.Equal("abc\0xyz"u8.ToArray(), File.ReadAllBytes(mixed[1].GetProperty("path").GetString()!));
        }
        finally
        {
            if (!independent && OperatingSystem.IsWindows()) await Run(["daemon", "stop"], config: config);
            directory.Delete(true);
        }
    }
}
