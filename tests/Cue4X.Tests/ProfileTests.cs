using System.Text.Json;
using Cue4X.Core;
using Xunit;

namespace Cue4X.Tests;

public sealed class ProfileTests(CliHost host) : CliTestBase(host)
{
    [Fact]
    public async Task CheckResolvesFilesBesideProfileAndKeepsSecretsPrivate()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var folder = directory.CreateSubdirectory("inputs").FullName;
            var file = Path.Combine(folder, "demo.json");
            var secret = new string('A', 64);
            File.WriteAllText(Path.Combine(folder, "keys.json"), JsonSerializer.Serialize(
                new Dictionary<Guid, string> { [Guid.Empty] = secret }));
            File.WriteAllText(file, """
                {"root":".","game":"GAME_WutheringWaves","keysFile":"keys.json",
                 "versioning":{"options":{"Demo":true},"mapStructTypes":{"Demo":{"Key":"Guid","Value":"Name"}},
                 "customVersions":[{"Key":"00000000000000000000000000000001","Version":1}]}}
                """);
            var result = await Run(["profile", "check", "./demo.json"], folder);
            var profile = LocalProfile.Read(file);
            Assert.Equal("GAME_WutheringWaves", profile.Versions.Game.ToString());
            Assert.True(profile.Versions.Options["Demo"]);
            Assert.True(profile.Versions.Options.Count > 1);
            Assert.Equal("Name", profile.Versions.MapStructTypes["Demo"].Value);
            Assert.Equal(1, Assert.Single(profile.Versions.CustomVersions!.Versions).Version);
            Assert.Equal(0, result.Exit);
            Assert.Empty(result.Stderr);
            Assert.DoesNotContain(secret, result.Stdout);
            Assert.True(JsonLine(result.Stdout).GetProperty("keysFile").GetBoolean());
            Assert.Equal(result, await Run(["profile", "check", "inputs/demo.json"], directory.FullName));

            File.WriteAllText(Path.Combine(folder, "keys.json"), JsonSerializer.Serialize(new
            {
                mainKey = "0x" + secret, dynamicKeys = new[] { new { guid = Guid.NewGuid(), key = secret } }
            }));
            var mapping = Path.Combine(folder, "demo.usmap");
            File.WriteAllBytes(mapping, [0xc4, 0x30, 0, 0, 12, 0, 0, 0, 12, 0, 0, 0, ..new byte[12]]);
            File.WriteAllText(file, """
                {"root":".","game":"GAME_UE4_26","keysFile":"keys.json","mappings":"demo.usmap"}
                """);
            var valid = await Success("profile", "check", file);
            Assert.DoesNotContain(secret, valid);
            Assert.True(JsonLine(valid).GetProperty("mappings").GetBoolean());
            var configured = JsonLine(valid).GetProperty("keys");
            Assert.True(configured.GetProperty("main").GetBoolean());
            Assert.Equal(1, configured.GetProperty("dynamic").GetInt32());

            var archive = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Base.pak"));
            var magic = archive.AsSpan().LastIndexOf(new byte[] { 0xe1, 0x12, 0x6f, 0x5a });
            Assert.True(magic > 0);
            // Version 4 adds an encrypted-index flag immediately before the magic.
            archive[magic + 4] = 4;
            archive = [.. archive[..magic], 1, .. archive[magic..]];
            File.WriteAllBytes(Path.Combine(folder, "protected.pak"), archive);
            File.WriteAllBytes(Path.Combine(folder, "stub.uasset"), [0]);
            foreach (var supplied in new[] { true, false })
            {
                if (!supplied) File.WriteAllText(file, """{"root":".","game":"GAME_UE4_26"}""");
                var explain = await Run(["info", "--explain"], profile: file);
                Assert.Equal(6, explain.Exit);
                Assert.DoesNotContain(secret, explain.Stdout + explain.Stderr);
                var keys = JsonLine(explain.Stdout).GetProperty("keys");
                Assert.Equal(1, keys.GetProperty("required").GetInt32());
                Assert.Equal(supplied ? 1 : 0, keys.GetProperty("matched").GetInt32());
                Assert.Equal(supplied ? 0 : 1, keys.GetProperty("missing").GetInt32());
            }
            File.WriteAllText(file, """{"root":".","game":"GAME_UE4_26","keysFile":"keys.json","mappings":"demo.usmap"}""");
            foreach (var json in new[] { "{}", $$$"""{"mainKey":"{{{secret}}}","mainKey":"{{{secret}}}"}""" })
            {
                File.WriteAllText(Path.Combine(folder, "keys.json"), json);
                await Failure(5, "io_error", "profile", "check", file);
            }

            File.WriteAllText(mapping, "bad");
            File.WriteAllText(Path.Combine(folder, "keys.json"), secret);
            var failed = await Run(["profile", "check", file]);
            Assert.Equal(5, failed.Exit);
            Assert.Empty(failed.Stdout);
            Assert.DoesNotContain(secret, failed.Stderr);
            Assert.False(JsonLine(failed.Stderr).GetProperty("keysFile").GetBoolean());
            Assert.False(JsonLine(failed.Stderr).GetProperty("mappings").GetBoolean());
        }
        finally
        {
            directory.Delete(true);
        }
    }

    [Fact]
    public async Task ProfileSchemaDistinguishesDirectAndNamedInputs()
    {
        foreach (var verb in new[] { "check", "create", "update" })
        {
            var input = JsonLine(await Success("schema", "profile", verb)).GetProperty("profileInput");
            var fields = input.GetProperty("fields");
            Assert.True(fields.TryGetProperty("root", out _));
            Assert.Equal(verb != "check", fields.TryGetProperty("mappingsEndpoint", out _));
            Assert.Equal(verb != "check", fields.TryGetProperty("keysEndpoint", out _));
            if (verb != "check")
            {
                var path = input.GetProperty("endpoints").GetProperty("keysEndpointPath");
                Assert.Equal("$", path.GetProperty("root").GetString());
                Assert.Equal("$.inputs[0]", path.GetProperty("nested").GetString());
            }
            Assert.Contains("mappingsEndpoint", await Success("help", "profile", verb));
        }
    }

    [Fact]
    public async Task EndpointSourceIsOfflineAndFailuresPreserveSavedSettings()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var config = Path.Combine(folder.FullName, "config");
            folder.CreateSubdirectory("data");
            var file = Path.Combine(folder.FullName, "source.json");
            var saved = Path.Combine(config, "Cue4X", "profiles", "demo.json");
            const string json = """
                {"root":"data","game":"GAME_UE4_26","mappingsEndpoint":{"url":"https://private.invalid/source","path":"$[0]['url','name']"}}
                """;
            async Task Check(string input, string field, string hint, params string[] args)
            {
                File.WriteAllText(file, input);
                var result = await Run(["profile", ..args], folder.FullName, config);
                Assert.Equal(2, result.Exit);
                Assert.Empty(result.Stdout);
                Assert.DoesNotContain("private", result.Stderr);
                Assert.DoesNotContain(folder.FullName, result.Stderr);
                var error = JsonLine(result.Stderr);
                Assert.Equal(field, error.GetProperty("field").GetString());
                Assert.Contains(hint, error.GetProperty("hint").GetString());
            }

            await Check(json, "mappingsEndpoint", "--from", "check", "./source.json");
            await Check(json.Replace("\"data\"", "null"), "root", "string", "create", "demo", "--from", "./source.json");
            Assert.False(File.Exists(saved));
            File.WriteAllText(file, json);
            var created = await Run(["profile", "create", "demo", "--from", "./source.json"], folder.FullName, config);
            Assert.Equal(0, created.Exit);
            Assert.Empty(created.Stderr);
            Assert.Equal("demo", JsonLine(created.Stdout).GetProperty("name").GetString());
            var original = File.ReadAllText(saved);
            await Check(json.Replace("{\"root\"", "{\"mappings\":null,\"root\""), "mappingsEndpoint", "either", "update", "demo", "--from", "./source.json");
            await Check(json.Replace("\"root\"", "\"unexpected\""), "unexpected", "unknown", "update", "demo", "--from", "./source.json");
            await Check(json.Replace("\"root\"", "\"game\":null,\"root\""), "profile", "duplicate", "update", "demo", "--from", "./source.json");
            Assert.Equal(original, File.ReadAllText(saved));
        }
        finally
        {
            folder.Delete(true);
        }
    }

    [Theory]
    [InlineData("root", "//example.invalid/share")]
    [InlineData("game", "1")]
    [InlineData("game", "game_ue4_26")]
    [InlineData("texturePlatform", "0")]
    [InlineData("keysEndpoint", "private")]
    [InlineData("versioning", "bad")]
    public async Task InvalidSettingsPrecedeInputChecks(string field, string value)
    {
        var file = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid()}.json");
        try
        {
            var data = new Dictionary<string, string> { ["root"] = "./missing", ["game"] = "GAME_UE4_26" };
            data[field] = value;
            File.WriteAllText(file, JsonSerializer.Serialize(data));
            var result = await Run(["profile", "check", file]);
            Assert.Equal(2, result.Exit);
            Assert.Empty(result.Stdout);
            Assert.Equal(field, JsonLine(result.Stderr).GetProperty("field").GetString());
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public async Task SavedProfilesAreIndependentAndInventoryChangesExpireCursors()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var config = Path.Combine(folder.FullName, "config");
            var source = folder.CreateSubdirectory("source");
            var data = source.CreateSubdirectory("data");
            var file = Path.Combine(source.FullName, "demo.json");
            File.WriteAllText(file, """{"root":"data","game":"GAME_UE4_26"}""");

            async Task<JsonElement> Invoke(int exit, params string[] args)
            {
                var result = await Run(["profile", ..args], source.FullName, config);
                Assert.Equal(exit, result.Exit);
                Assert.Empty(exit == 0 ? result.Stderr : result.Stdout);
                return JsonLine(exit == 0 ? result.Stdout : result.Stderr);
            }

            await Invoke(0, "check", "./demo.json");
            await Invoke(0, "list");
            await Invoke(2, "list", "--limit", "0");
            await Invoke(5, "update", "missing", "--from", "./demo.json");
            var unsafeSave = await Run(["profile", "create", "unsafe", "--from", "./demo.json"],
                source.FullName, data.FullName);
            Assert.Equal(2, unsafeSave.Exit);
            Assert.Empty(unsafeSave.Stdout);
            Assert.Equal("root", JsonLine(unsafeSave.Stderr).GetProperty("field").GetString());
            await Invoke(0, "create", "demo", "--from", "./demo.json");
            await Invoke(4, "create", "demo", "--from", "./demo.json");
            foreach (var name in new[] { "../escape", "..", @"x\y", "demo.JSON", "CON", "a:b" })
                await Invoke(2, "create", name, "--from", "./demo.json");
            await Invoke(0, "create", "alpha", "--from", "./demo.json");
            var page = await Invoke(0, "list", "--limit", "1");
            Assert.Equal("""{"name":"alpha","game":"GAME_UE4_26"}""", page.GetProperty("items")[0].GetRawText());
            var token = page.GetProperty("next").GetString()!;
            var last = await Invoke(0, "list", "--cursor", token);
            Assert.Equal("demo", last.GetProperty("items")[0].GetProperty("name").GetString());
            Assert.Equal(JsonValueKind.Null, last.GetProperty("next").ValueKind);
            await Invoke(2, "list", "--cursor", "bad");
            File.WriteAllText(file, """{"root":"private-missing","game":"GAME_UE4_27"}""");
            await Invoke(5, "update", "demo", "--from", "./demo.json");
            var saved = await Run(["profile", "check", "demo"], folder.FullName, config);
            Assert.Equal(0, saved.Exit);
            Assert.Empty(saved.Stderr);
            Assert.Equal("GAME_UE4_26", JsonLine(saved.Stdout).GetProperty("game").GetString());
            File.WriteAllText(file, """{"root":"data","game":"GAME_UE4_27"}""");
            await Invoke(0, "update", "demo", "--from", "./demo.json");
            Assert.Equal("GAME_UE4_27", (await Invoke(0, "check", "demo")).GetProperty("game").GetString());
            await Invoke(4, "list", "--cursor", token);
            Assert.Empty(data.GetFileSystemInfos());
        }
        finally
        {
            folder.Delete(true);
        }
    }
}
