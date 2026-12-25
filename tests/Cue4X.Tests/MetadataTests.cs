using System.Text.Json;
using Xunit;

namespace Cue4X.Tests;

public partial class CliTests
{
    [Fact]
    public async Task MetadataDiscovery()
    {
        Assert.Contains("metadata", await Success("help", "export"));
        Assert.Contains("metadata", JsonLine(await Success("schema", "export"))
            .GetProperty("conversions").EnumerateArray().Select(value => value.GetString()));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PackageMetadataAndMappedProperties(bool independent)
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
            if (exit is 0 or 6) return JsonLine(result.Stdout).GetProperty("items");
            Assert.Empty(result.Stdout);
            return default;
        }

        static JsonElement Read(JsonElement item) =>
            JsonSerializer.Deserialize<JsonElement>(File.ReadAllBytes(item.GetProperty("path").GetString()!));

        try
        {
            File.WriteAllText(profile, """{"game":"GAME_UE4_27","root":"data"}""");
            var fixtures = Path.Combine(AppContext.BaseDirectory, "Fixtures");
            File.Copy(Path.Combine(fixtures, "Base_1_P.pak"), Path.Combine(root.FullName, "Base_1_P.pak"));
            File.Copy(Path.Combine(fixtures, "mapped/Probe.pak"), Path.Combine(root.FullName, "Probe.pak"));
            File.Copy(Path.Combine(fixtures, "raw/Raw.pak"), Path.Combine(root.FullName, "Raw.pak"));
            var package = (await Check(0, null, "search", "Shield"))[0].GetProperty("id").GetString()!;
            var obj = (await Check(0, null, "inspect", package))[1].GetProperty("id").GetString()!;
            string[] options = ["--format", "metadata", "--output", "meta"];
            await Check(2, "invalid_argument", ["export", obj, ..options]);
            var broken = (await Check(0, null, "search", "Solo"))[0].GetProperty("id").GetString()!;
            await Check(5, "decode_failed", ["export", broken, ..options]);
            var receipt = (await Check(0, null, ["export", package, ..options]))[0];
            Assert.EndsWith("Shield.metadata.json", receipt.GetProperty("path").GetString());
            var document = Read(receipt);
            Assert.Equal(package, document.GetProperty("id").GetString());
            var summary = document.GetProperty("summary");
            Assert.Equal(2, summary.GetProperty("importCount").GetInt32());
            Assert.Equal(2, summary.GetProperty("exportCount").GetInt32());
            var imports = document.GetProperty("imports");
            Assert.Equal("/Script/Engine", imports[0].GetProperty("name").GetString());
            Assert.Equal(-1, imports[1].GetProperty("outerIndex").GetInt32());
            Assert.Equal("Texture2D", imports[1].GetProperty("name").GetString());
            var exports = document.GetProperty("exports");
            Assert.Equal(obj, exports[1].GetProperty("id").GetString());
            Assert.Equal("Shield", exports[1].GetProperty("name").GetString());
            Assert.Equal(imports[1].GetProperty("index").GetInt32(), exports[0].GetProperty("classIndex").GetInt32());
            Assert.Equal(summary.GetProperty("totalHeaderSize").GetInt32(), exports[0].GetProperty("serialOffset").GetInt32());
            await Check(4, "output_exists", ["export", package, ..options]);

            var mapped = (await Check(0, null, "search", "Mapped"))[0].GetProperty("id").GetString()!;
            await Check(5, "mapping_required", ["export", mapped, ..options]);
            string[] properties = ["--format", "json", "--output", "out"];
            await Check(5, "mapping_required", ["export", mapped, ..properties]);
            File.Copy(Path.Combine(fixtures, "mapped/Probe.usmap"), Path.Combine(directory.FullName, "Probe.usmap"));
            File.WriteAllText(profile, """{"game":"GAME_UE4_27","root":"data","mappings":"Probe.usmap"}""");
            mapped = (await Check(0, null, "search", "Mapped"))[0].GetProperty("id").GetString()!;
            package = (await Check(0, null, "search", "Shield"))[0].GetProperty("id").GetString()!;
            File.WriteAllLines(Path.Combine(directory.FullName, "ids.txt"), [package, mapped]);
            var batch = await Check(0, null, "export", "--ids-file", "ids.txt", "--format", "metadata", "--output", "many");
            Assert.Equal(package, Read(batch[0]).GetProperty("id").GetString());
            Assert.Equal(mapped, Read(batch[1]).GetProperty("id").GetString());
            var result = await Check(0, null, ["export", mapped, ..properties]);
            var tag = Read(result[0]).GetProperty("objects")[0].GetProperty("properties")[0];
            Assert.Equal("Score", tag.GetProperty("name").GetString());
            Assert.Equal(73, tag.GetProperty("value").GetInt32());
        }
        finally
        {
            if (!independent && OperatingSystem.IsWindows()) await Run(["daemon", "stop"], config: config);
            directory.Delete(true);
        }
    }
}
