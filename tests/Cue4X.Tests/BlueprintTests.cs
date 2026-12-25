using CUE4Parse.FileProvider;
using CUE4Parse.UE4.Assets;
using CUE4Parse.UE4.Kismet;
using CUE4Parse.UE4.Objects.Engine;
using CUE4Parse.UE4.Objects.UObject;
using CUE4Parse.UE4.Objects.UObject.Editor;
using CUE4Parse.UE4.Versions;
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

    [Fact]
    public void SyntheticBlueprintReaderKeepsMetadataOwnershipAndFunctionData()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "blueprints", "Multi.pak"),
                Path.Combine(directory.FullName, "Multi.pak"));
            using var provider = new DefaultFileProvider(directory, SearchOption.TopDirectoryOnly,
                new VersionContainer(EGame.GAME_UE4_27), StringComparer.OrdinalIgnoreCase);
            provider.ReadScriptData = true;
            provider.Initialize();
            provider.Mount();

            var package = provider.LoadPackage("Fixture/Content/MultiClass.uasset");
            Assert.Equal(10, package.ExportMapLength);
            var first = Assert.IsType<UBlueprintGeneratedClass>(package.GetExport(0));
            var second = Assert.IsType<UBlueprintGeneratedClass>(package.GetExport(1));
            var third = Assert.IsType<UBlueprintGeneratedClass>(package.GetExport(2));
            Assert.Equal(new[] { "BP_First_C", "BP_Second_C", "BP_Third_C" },
                new[] { first.Name, second.Name, third.Name });
            Assert.Equal(new[] { "Reset", "Run" }, first.FuncMap.Keys.Select(key => key.Text).Order().ToArray());
            Assert.Equal(new[] { "OnlySecond", "Run" }, second.FuncMap.Keys.Select(key => key.Text).Order().ToArray());
            Assert.Equal(new[] { "Run" }, third.FuncMap.Keys.Select(key => key.Text).Order().ToArray());
            Assert.Equal(111, ReturnedValue(Function(first, "Run")));
            Assert.Equal(122, ReturnedValue(Function(first, "Reset")));
            Assert.Equal(211, ReturnedValue(Function(second, "Run")));
            Assert.Equal(222, ReturnedValue(Function(second, "OnlySecond")));
            Assert.Equal(333, ReturnedValue(Function(third, "Run")));

            var metadata = package.GetExports(0, package.ExportMapLength).OfType<UClassCookedMetaData>().ToArray();
            Assert.Equal(2, metadata.Length);
            var firstMeta = Assert.Single(metadata, item => ReferenceEquals(item.Outer?.Object?.Value, first));
            var secondMeta = Assert.Single(metadata, item => ReferenceEquals(item.Outer?.Object?.Value, second));
            Assert.DoesNotContain(metadata, item => ReferenceEquals(item.Outer?.Object?.Value, third));
            Assert.Equal("CookedClassMetaData", firstMeta.Name);
            Assert.Equal("CookedClassMetaData", secondMeta.Name);
            Assert.Equal(new[] { "Reset", "Run" }, firstMeta.FunctionsMetaData.Keys.Order().ToArray());
            Assert.Equal(new[] { "OnlySecond", "Run" }, secondMeta.FunctionsMetaData.Keys.Order().ToArray());
            Assert.Equal("FirstCategory", ObjectMeta(firstMeta, "Run")["Category"]);
            Assert.Equal("First tooltip line 1\nFirst tooltip line 2", ObjectMeta(firstMeta, "Run")["ToolTip"]);
            Assert.Equal("Private/First.cpp", ObjectMeta(firstMeta, "Run")["ModuleRelativePath"]);
            Assert.Equal("FirstResetCategory", ObjectMeta(firstMeta, "Reset")["Category"]);
            Assert.Equal("Reset tooltip", ObjectMeta(firstMeta, "Reset")["ToolTip"]);
            Assert.Equal("SecondCategory", ObjectMeta(secondMeta, "Run")["Category"]);
            Assert.Equal("Second tooltip", ObjectMeta(secondMeta, "Run")["ToolTip"]);
            Assert.Equal("Private/Second.cpp", ObjectMeta(secondMeta, "Run")["ModuleRelativePath"]);
            Assert.Equal("SecondOnlyCategory", ObjectMeta(secondMeta, "OnlySecond")["Category"]);
            Assert.Equal("First Display Class", firstMeta.ClassMetaData.ObjectMetaData.ObjectMetaData["DisplayName"]);
            Assert.Equal("First class tooltip", firstMeta.ClassMetaData.ObjectMetaData.ObjectMetaData["ToolTip"]);
            Assert.Equal("Second Display Class", secondMeta.ClassMetaData.ObjectMetaData.ObjectMetaData["DisplayName"]);

            // A single name lookup returns only the first same-named metadata export.
            var named = Assert.IsType<UClassCookedMetaData>(
                package.GetExportOrNull<UClassCookedMetaData>("CookedClassMetaData"));
            Assert.Same(firstMeta, named);
            Assert.Same(first, named.Outer!.Object!.Value);
            Assert.NotSame(secondMeta, named);
            Assert.Equal("FirstCategory", ObjectMeta(named, "Run")["Category"]);
            Assert.NotEqual(ObjectMeta(named, "Run")["Category"], ObjectMeta(secondMeta, "Run")["Category"]);

            static UFunction Function(UClass type, string name) =>
                Assert.IsType<UFunction>(Assert.Single(type.FuncMap, pair => pair.Key.Text == name).Value.Load<UFunction>());

            static int ReturnedValue(UFunction function)
            {
                Assert.True(function.FunctionFlags.HasFlag(EFunctionFlags.FUNC_Public));
                var parameter = Assert.IsAssignableFrom<FProperty>(Assert.Single(function.ChildProperties!));
                Assert.True(parameter.PropertyFlags.HasFlag(EPropertyFlags.Parm));
                Assert.True(parameter.PropertyFlags.HasFlag(EPropertyFlags.ReturnParm));
                var ret = Assert.IsType<EX_Return>(Assert.Single(function.ScriptBytecode!));
                return Assert.IsType<EX_IntConst>(ret.ReturnExpression).Value;
            }

            static Dictionary<string, string?> ObjectMeta(UClassCookedMetaData data, string function) =>
                data.FunctionsMetaData[function]!.Value.ObjectMetaData.ObjectMetaData;
        }
        finally
        {
            directory.Delete(true);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SyntheticMultiClassPackageAndExactSelection(bool independent)
    {
        var directory = Directory.CreateTempSubdirectory();
        var profile = Path.Combine(directory.FullName, "demo.json");
        var config = directory.CreateSubdirectory("config").FullName;
        var root = directory.CreateSubdirectory("data");
        try
        {
            File.WriteAllText(profile, """{"game":"GAME_UE4_27","root":"data"}""");
            File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "blueprints", "Multi.pak"),
                Path.Combine(root.FullName, "Multi.pak"));

            async Task<JsonElement> Check(int exit, string? code, params string[] args)
            {
                var result = await Run(independent ? [.. args, "--no-daemon"] : args,
                    directory.FullName, config, profile);
                Assert.True(result.Exit == exit, result.Stderr + result.Stdout);
                if (code == null)
                {
                    Assert.Empty(result.Stderr);
                    return JsonLine(result.Stdout);
                }
                Assert.Empty(result.Stdout);
                var diagnostic = JsonLine(result.Stderr);
                Assert.Equal(code, diagnostic.GetProperty("code").GetString());
                Assert.NotEmpty(diagnostic.GetProperty("hint").GetString()!);
                return default;
            }

            var package = (await Check(0, null, "search", "MultiClass")).GetProperty("items")[0]
                .GetProperty("id").GetString()!;
            var slots = (await Check(0, null, "inspect", package)).GetProperty("items");
            Assert.Equal(10, slots.GetArrayLength());
            Assert.Equal(new[] { "BP_First_C", "BP_Second_C", "BP_Third_C" },
                slots.EnumerateArray().Take(3).Select(slot => slot.GetProperty("name").GetString()!));
            Assert.Equal(new[] { "ClassCookedMetaData", "ClassCookedMetaData" },
                slots.EnumerateArray().Skip(3).Take(2).Select(slot => slot.GetProperty("type").GetString()!));
            var metadata = slots[3].GetProperty("id").GetString()!;

            const string header = "// Blueprint pseudocode\n\n";
            var output = Path.Combine(directory.FullName, "code");
            var packageReceipt = (await Check(0, null, "export", package, "--format", "cpp", "--output", output))
                .GetProperty("items")[0];
            var packagePath = packageReceipt.GetProperty("path").GetString()!;
            Assert.Equal("MultiClass.cpp", Path.GetFileName(packagePath));
            Assert.Equal(packageReceipt.GetProperty("bytes").GetInt64(), new FileInfo(packagePath).Length);
            Assert.True(packageReceipt.GetProperty("bytes").GetInt64() > header.Length);
            var source = await File.ReadAllTextAsync(packagePath);
            Assert.StartsWith(header, source);
            Assert.EndsWith("\n", source);
            Assert.Equal(3, Occurrences(source, "class ABP_"));
            var firstStart = source.IndexOf("class ABP_First_C : public AActor", StringComparison.Ordinal);
            var secondStart = source.IndexOf("class ABP_Second_C : public AActor", StringComparison.Ordinal);
            var thirdStart = source.IndexOf("class ABP_Third_C : public AActor", StringComparison.Ordinal);
            Assert.True(firstStart >= 0 && secondStart > firstStart && thirdStart > secondStart, source);
            var firstText = source[firstStart..secondStart];
            var secondText = source[secondStart..thirdStart];
            var thirdText = source[thirdStart..];

            Assert.Contains("// Category: FirstCategory", firstText);
            Assert.Contains("// First tooltip line 1", firstText);
            Assert.Contains("// First tooltip line 2", firstText);
            Assert.Contains("// ModuleRelativePath: Private/First.cpp", firstText);
            Assert.Contains("// Category: FirstResetCategory", firstText);
            Assert.Contains("// Reset tooltip", firstText);
            Assert.Contains("public int Run()", firstText);
            Assert.Contains("return 111;", firstText);
            Assert.Contains("public int Reset()", firstText);
            Assert.Contains("return 122;", firstText);
            Assert.True(firstText.IndexOf("// Category: FirstCategory", StringComparison.Ordinal) <
                firstText.IndexOf("public int Run()", StringComparison.Ordinal));
            Assert.True(firstText.IndexOf("return 111;", StringComparison.Ordinal) <
                firstText.IndexOf("// Category: FirstResetCategory", StringComparison.Ordinal));
            Assert.True(firstText.IndexOf("// Category: FirstResetCategory", StringComparison.Ordinal) <
                firstText.IndexOf("public int Reset()", StringComparison.Ordinal));
            Assert.DoesNotContain("SecondCategory", firstText);
            Assert.DoesNotContain("Second tooltip", firstText);
            Assert.DoesNotContain("SecondOnlyCategory", firstText);
            Assert.DoesNotContain("return 211;", firstText);
            Assert.DoesNotContain("return 222;", firstText);
            Assert.DoesNotContain("return 333;", firstText);

            Assert.Contains("// Category: SecondCategory", secondText);
            Assert.Contains("// Second tooltip", secondText);
            Assert.Contains("// ModuleRelativePath: Private/Second.cpp", secondText);
            Assert.Contains("// Category: SecondOnlyCategory", secondText);
            Assert.Contains("public int Run()", secondText);
            Assert.Contains("return 211;", secondText);
            Assert.Contains("public int OnlySecond()", secondText);
            Assert.Contains("return 222;", secondText);
            Assert.True(secondText.IndexOf("// Category: SecondCategory", StringComparison.Ordinal) <
                secondText.IndexOf("public int Run()", StringComparison.Ordinal));
            Assert.True(secondText.IndexOf("return 211;", StringComparison.Ordinal) <
                secondText.IndexOf("// Category: SecondOnlyCategory", StringComparison.Ordinal));
            Assert.True(secondText.IndexOf("// Category: SecondOnlyCategory", StringComparison.Ordinal) <
                secondText.IndexOf("public int OnlySecond()", StringComparison.Ordinal));
            Assert.DoesNotContain("FirstCategory", secondText);
            Assert.DoesNotContain("First tooltip", secondText);
            Assert.DoesNotContain("FirstResetCategory", secondText);
            Assert.DoesNotContain("public int Reset()", secondText);
            Assert.DoesNotContain("return 111;", secondText);
            Assert.DoesNotContain("return 122;", secondText);
            Assert.DoesNotContain("return 333;", secondText);

            Assert.Contains("public int Run()", thirdText);
            Assert.Contains("return 333;", thirdText);
            Assert.DoesNotContain("// Category:", thirdText);
            Assert.DoesNotContain("// ModuleRelativePath:", thirdText);
            Assert.DoesNotContain("FirstCategory", thirdText);
            Assert.DoesNotContain("SecondCategory", thirdText);
            Assert.DoesNotContain("return 111;", thirdText);
            Assert.DoesNotContain("return 211;", thirdText);
            Assert.DoesNotContain("return 222;", thirdText);

            Assert.Equal(1, Occurrences(source, "// Category: FirstCategory"));
            Assert.Equal(1, Occurrences(source, "// Category: FirstResetCategory"));
            Assert.Equal(1, Occurrences(source, "// Category: SecondCategory"));
            Assert.Equal(1, Occurrences(source, "// Category: SecondOnlyCategory"));
            Assert.DoesNotContain("First Display Class", source);
            Assert.DoesNotContain("Second Display Class", source);

            var exactDir = Path.Combine(directory.FullName, "exact");
            var exactBodies = new List<string>();
            var classNames = new[] { "ABP_First_C", "ABP_Second_C", "ABP_Third_C" };
            for (var slot = 0; slot < classNames.Length; slot++)
            {
                var receipt = (await Check(0, null, "export", slots[slot].GetProperty("id").GetString()!,
                    "--format", "cpp", "--output", exactDir)).GetProperty("items")[0];
                var path = receipt.GetProperty("path").GetString()!;
                Assert.Equal($"MultiClass.{slot}.cpp", Path.GetFileName(path));
                Assert.Equal(receipt.GetProperty("bytes").GetInt64(), new FileInfo(path).Length);
                var text = await File.ReadAllTextAsync(path);
                Assert.StartsWith(header, text);
                Assert.EndsWith("\n", text);
                Assert.Equal(1, Occurrences(text, "class ABP_"));
                Assert.Contains("class " + classNames[slot], text);
                exactBodies.Add(text[header.Length..^1]);
            }
            Assert.Equal(source, header + string.Join("\n\n", exactBodies) + "\n");
            Assert.Contains("// Category: FirstCategory", exactBodies[0]);
            Assert.DoesNotContain("SecondCategory", exactBodies[0]);
            Assert.Contains("return 333;", exactBodies[2]);
            Assert.DoesNotContain("// Category:", exactBodies[2]);

            await Check(5, "unsupported", "export", metadata, "--format", "cpp", "--output", exactDir);

            static int Occurrences(string text, string value)
            {
                var count = 0;
                for (var index = 0; (index = text.IndexOf(value, index, StringComparison.Ordinal)) >= 0; index += value.Length)
                    count++;
                return count;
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
