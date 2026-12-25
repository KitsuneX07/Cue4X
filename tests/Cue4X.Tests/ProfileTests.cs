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
