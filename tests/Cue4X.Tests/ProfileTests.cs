using System.Text.Json;
using Cue4X.Core;
using Xunit;

namespace Cue4X.Tests;

public partial class CliTests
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
}
