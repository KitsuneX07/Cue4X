using System.Text.Json;
using Xunit;

namespace Cue4X.Tests;

public sealed class GroomExportTests(CliHost host) : CliTestBase(host)
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ExportGroom(bool independent)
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
            if (exit == 0) return JsonLine(result.Stdout).GetProperty("items");
            Assert.Empty(result.Stdout);
            return default;
        }
        async Task<string> ObjectId(string name)
        {
            var package = (await Check(0, null, "search", name))[0].GetProperty("id").GetString()!;
            return (await Check(0, null, "inspect", package))[0].GetProperty("id").GetString()!;
        }

        try
        {
            File.WriteAllText(profile, """{"game":"GAME_UE5_3","root":"data"}""");
            File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "meshes", "Groom.pak"),
                Path.Combine(root.FullName, "Groom.pak"));
            var groom = await ObjectId("Lock");
            string[] options = ["--format", "abc", "--output", "out"];
            var rows = await Check(0, null, ["export", groom, ..options]);
            var path = rows[0].GetProperty("path").GetString()!;
            Assert.EndsWith(".abc", path);
            Assert.Equal("Ogawa"u8.ToArray(), File.ReadAllBytes(Path.Combine(directory.FullName, path))[..5]);
            await Check(4, "output_exists", ["export", groom, ..options]);
            await Check(5, "decode_failed", ["export", await ObjectId("Bald"), ..options]);
            await Check(5, "decode_failed", ["export", await ObjectId("Fault"), ..options]);
            Assert.Single(Directory.GetFiles(Path.Combine(directory.FullName, "out"), "*.abc"));
            await Check(2, "invalid_argument", ["export", groom, ..options, "--lod", "all"]);
        }
        finally
        {
            if (!independent && OperatingSystem.IsWindows()) await Run(["daemon", "stop"], config: config);
            directory.Delete(true);
        }
    }
}
