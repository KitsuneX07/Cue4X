using CUE4Parse.UE4.Assets;
using CUE4Parse.UE4.Objects.UObject;
using CUE4Parse.UE4.Objects.UObject.Editor;
using Cue4X.Core;
using System.Text.Json;
using Xunit;

namespace Cue4X.Tests;

public sealed class BlueprintTests(CliHost host) : CliTestBase(host)
{
    [Fact]
    public async Task CppDiscovery()
    {
        Assert.Contains("cpp", await Success("help", "export"));
        Assert.Contains("cpp", JsonLine(await Success("schema", "export"))
            .GetProperty("conversions").EnumerateArray().Select(value => value.GetString()));
    }

    [Fact]
    public void DeclarationOrderAndEmptyOutput()
    {
        Assert.Equal("// Blueprint pseudocode\n\nclass Z;\n\nclass A;\n",
            System.Text.Encoding.UTF8.GetString(BlueprintExport.Join(["class Z;", "class A;"])));
        Assert.Equal("unsupported", Assert.Throws<SelectionError>(() => BlueprintExport.Join([])).Code);
        Assert.Equal("decode_failed", Assert.Throws<SelectionError>(() => BlueprintExport.Join(["class Z;", " "])).Code);
    }

    [Fact]
    public void CookedMetadataRequiresClassOwnership()
    {
        var type = new UClass();
        var owned = new UClassCookedMetaData { Outer = new ResolvedLoadedObject(type) };
        var unrelated = new UClassCookedMetaData { Outer = new ResolvedLoadedObject(new UClass()) };
        Assert.Null(BlueprintExport.MetadataFor(type, [unrelated]));
        Assert.Same(owned, BlueprintExport.MetadataFor(type, [unrelated, owned]));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task BlueprintClasses(bool independent)
    {
        var directory = Directory.CreateTempSubdirectory();
        var profile = Path.Combine(directory.FullName, "demo.json");
        var config = directory.CreateSubdirectory("config").FullName;
        var root = directory.CreateSubdirectory("data");
        try
        {
            File.WriteAllText(profile, """{"game":"GAME_UE5_8","root":"data"}""");
            foreach (var file in Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "Fixtures", "IoStore")))
                File.Copy(file, Path.Combine(root.FullName, Path.GetFileName(file)));

            async Task<JsonElement> Check(int exit, string? code, params string[] args)
            {
                var result = await Run(independent ? [.. args, "--no-daemon"] : args, directory.FullName, config, profile);
                Assert.True(result.Exit == exit, result.Stderr + result.Stdout);
                if (code == null) Assert.Empty(result.Stderr);
                else
                {
                    Assert.Empty(result.Stdout);
                    Assert.Equal(code, JsonLine(result.Stderr).GetProperty("code").GetString());
                    return default;
                }
                return JsonLine(result.Stdout).GetProperty("items");
            }

            string[] options = ["--format", "cpp", "--output", "code"];
            foreach (var query in new[] { "BP_Components", "BP_Fixture" })
            {
                var id = (await Check(0, null, "search", query))[0].GetProperty("id").GetString()!;
                var item = (await Check(0, null, ["export", id, ..options]))[0];
                var path = item.GetProperty("path").GetString()!;
                Assert.Equal(query + ".cpp", Path.GetFileName(path));
                Assert.Equal(item.GetProperty("bytes").GetInt64(), new FileInfo(path).Length);
                var source = File.ReadAllText(path);
                Assert.Contains(query + "_C", source);
                if (query == "BP_Fixture") Assert.Contains("Integer", source);
                var slots = await Check(0, null, "inspect", id);
                Assert.DoesNotContain(slots.EnumerateArray(), slot => slot.GetProperty("type").GetString() == "ClassCookedMetaData");
                var exact = slots[0].GetProperty("id").GetString()!;
                var single = (await Check(0, null, ["export", exact, ..options]))[0];
                Assert.Equal(source, File.ReadAllText(single.GetProperty("path").GetString()!));
                await Check(4, "output_exists", ["export", id, ..options]);
                await Check(5, "unsupported", ["export", slots[1].GetProperty("id").GetString()!, ..options]);
            }
        }
        finally
        {
            if (!independent && OperatingSystem.IsWindows()) await Run(["daemon", "stop"], config: config);
            directory.Delete(true);
        }
    }
}
