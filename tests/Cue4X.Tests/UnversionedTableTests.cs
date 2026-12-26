using System.Text.Json;
using System.Text.RegularExpressions;
using Xunit;

namespace Cue4X.Tests;

public sealed class UnversionedTableTests(CliHost host) : CliTestBase(host)
{
    [Theory]
    [InlineData("UE5_8", true)]
    [InlineData("UE5_8", false)]
    [InlineData("UE6_0", true)]
    [InlineData("UE6_0", false)]
    public async Task MappedUnversionedDataTableMatchesTaggedAndReportsMissingMappings(string engine, bool independent)
    {
        var directory = Directory.CreateTempSubdirectory();
        var profile = Path.Combine(directory.FullName, "profile.json");
        var noMapProfile = Path.Combine(directory.FullName, "no-map.json");
        var config = directory.CreateSubdirectory("config").FullName;
        var data = directory.CreateSubdirectory("data");
        var fixtures = Path.Combine(AppContext.BaseDirectory, "Fixtures", "Tables", engine);

        async Task<JsonElement> Check(string profileFile, int exit, string? code, params string[] args)
        {
            var result = await Run(independent ? [.. args, "--no-daemon"] : args, directory.FullName, config, profileFile);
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

        async Task<JsonElement> VerifyTable(string serialization, bool unversioned)
        {
            var profileFile = Path.Combine(directory.FullName, $"{serialization}.json");
            if (unversioned)
            {
                var info = await Check(profileFile, 0, null, "info");
                Assert.True(info.GetProperty("mappings").GetBoolean());
                Assert.Equal(2, info.GetProperty("mounted").GetInt32());
                Assert.Equal(0, info.GetProperty("unavailable").GetInt32());
                Assert.False(info.GetProperty("partial").GetBoolean());
            }

            var search = await Check(profileFile, 0, null, "search", "DT_AllProperties");
            var hit = Assert.Single(search.GetProperty("items").EnumerateArray());
            Assert.Equal("CUE4ParseFixtures/Content/Fixtures/DataTables/DT_AllProperties.uasset",
                hit.GetProperty("path").GetString());
            Assert.Equal("package", hit.GetProperty("kind").GetString());
            var package = hit.GetProperty("id").GetString()!;
            Assert.StartsWith("pkg:", package);

            var packagePage = await Check(profileFile, 0, null, "inspect", package);
            var slot = Assert.Single(packagePage.GetProperty("items").EnumerateArray());
            Assert.Equal(0, slot.GetProperty("slot").GetInt32());
            Assert.Equal("DT_AllProperties", slot.GetProperty("name").GetString());
            Assert.Equal("DataTable", slot.GetProperty("type").GetString());
            var objectId = slot.GetProperty("id").GetString()!;
            Assert.EndsWith("#0", objectId);

            var objectPage = await Check(profileFile, 0, null, "inspect", objectId);
            var rowStruct = Assert.Single(objectPage.GetProperty("items").EnumerateArray());
            Assert.Equal("/0", rowStruct.GetProperty("at").GetString());
            Assert.Equal("RowStruct", rowStruct.GetProperty("name").GetString());
            Assert.Equal("ObjectProperty", rowStruct.GetProperty("type").GetString());

            var output = unversioned ? "unversioned-json" : "tagged-json";
            var receiptPage = await Check(profileFile, 0, null,
                "export", objectId, "--format", "json", "--output", output);
            Assert.False(receiptPage.GetProperty("partial").GetBoolean());
            var receipt = Assert.Single(receiptPage.GetProperty("items").EnumerateArray());
            Assert.Equal(objectId, receipt.GetProperty("id").GetString());
            Assert.True(receipt.GetProperty("written").GetBoolean());
            var path = Path.Combine(directory.FullName, output, "DT_AllProperties.0.json");
            Assert.Equal(Path.GetFullPath(path), receipt.GetProperty("path").GetString());
            var bytes = File.ReadAllBytes(path);
            Assert.Equal(bytes.LongLength, receipt.GetProperty("bytes").GetInt64());

            var document = JsonSerializer.Deserialize<JsonElement>(bytes);
            Assert.Equal(objectId, document.GetProperty("id").GetString());
            var tableObject = Assert.Single(document.GetProperty("objects").EnumerateArray());
            Assert.Equal(objectId, tableObject.GetProperty("id").GetString());
            Assert.Equal(0, tableObject.GetProperty("slot").GetInt32());
            Assert.Equal("DT_AllProperties", tableObject.GetProperty("name").GetString());
            Assert.Equal("DataTable", tableObject.GetProperty("type").GetString());
            Assert.Equal("RowStruct", Assert.Single(tableObject.GetProperty("properties").EnumerateArray())
                .GetProperty("name").GetString());

            var table = tableObject.GetProperty("table");
            Assert.Equal("FixtureTableRow", table.GetProperty("rowStructName").GetString());
            var rows = table.GetProperty("rows").EnumerateArray()
                .ToDictionary(row => row.GetProperty("name").GetString()!);
            Assert.Equal(["Alpha", "Beta", "Defaults"], rows.Keys.OrderBy(name => name, StringComparer.Ordinal).ToArray());

            static Dictionary<string, JsonElement> Fields(JsonElement node, string field) =>
                node.GetProperty(field).EnumerateArray()
                    .ToDictionary(property => property.GetProperty("name").GetString()!);
            Dictionary<string, JsonElement> Properties(JsonElement row) => Fields(row, "properties");
            Dictionary<string, JsonElement> Children(JsonElement node) => Fields(node, "children");

            var alpha = Properties(rows["Alpha"]);
            Assert.Equal("IntProperty", alpha["Number"].GetProperty("type").GetString());
            Assert.Equal(0x12345678, alpha["Number"].GetProperty("value").GetInt32());
            Assert.Equal("Int64Property", alpha["LargeNumber"].GetProperty("type").GetString());
            Assert.Equal(0x1122334455667788, alpha["LargeNumber"].GetProperty("value").GetInt64());
            Assert.Equal("StrProperty", alpha["Message"].GetProperty("type").GetString());
            Assert.Equal("Alpha_CUE4Parse_日本語_äöü", alpha["Message"].GetProperty("value").GetString());
            Assert.Equal("EnumProperty", alpha["Kind"].GetProperty("type").GetString());
            Assert.Equal("EFixtureEnum::Alpha", alpha["Kind"].GetProperty("value").GetString());
            Assert.Equal("/4", alpha["Nested"].GetProperty("at").GetString());
            Assert.Equal("StructProperty", alpha["Nested"].GetProperty("type").GetString());
            Assert.Equal(JsonValueKind.Null, alpha["Nested"].GetProperty("value").ValueKind);
            var nested = Children(alpha["Nested"]);
            Assert.Equal(101, nested["Marker"].GetProperty("value").GetInt32());
            Assert.Equal("NestedAlpha", nested["Label"].GetProperty("value").GetString());
            Assert.Equal("/4/3", nested["Samples"].GetProperty("at").GetString());
            Assert.Equal("ArrayProperty", nested["Samples"].GetProperty("type").GetString());
            var samples = nested["Samples"].GetProperty("children").EnumerateArray().ToArray();
            Assert.Equal([0.125f, -2.5f, 99.75f], samples.Select(value => value.GetProperty("value").GetSingle()).ToArray());
            Assert.Equal("FloatProperty", samples[0].GetProperty("type").GetString());
            Assert.Equal("/4/3/0", samples[0].GetProperty("at").GetString());
            Assert.Equal("BoolProperty", nested["bEnabled"].GetProperty("type").GetString());
            Assert.True(nested["bEnabled"].GetProperty("value").GetBoolean());
            Assert.Equal("ArrayProperty", alpha["Values"].GetProperty("type").GetString());
            var alphaValues = alpha["Values"].GetProperty("children").EnumerateArray().ToArray();
            Assert.Equal([11, 22, 33, 44], alphaValues.Select(value => value.GetProperty("value").GetInt32()).ToArray());
            Assert.Equal("/5/3", alphaValues[3].GetProperty("at").GetString());

            var beta = Properties(rows["Beta"]);
            Assert.Equal(-202020, beta["Number"].GetProperty("value").GetInt32());
            Assert.Equal(-9007199254740991, beta["LargeNumber"].GetProperty("value").GetInt64());
            Assert.Equal("Beta_ß_水_🚀", beta["Message"].GetProperty("value").GetString());
            Assert.Equal("EFixtureEnum::Beta", beta["Kind"].GetProperty("value").GetString());
            var betaNested = Children(beta["Nested"]);
            Assert.Equal(-202, betaNested["Marker"].GetProperty("value").GetInt32());
            Assert.Equal("NestedBeta", betaNested["Label"].GetProperty("value").GetString());
            Assert.False(betaNested["bEnabled"].GetProperty("value").GetBoolean());
            Assert.Equal([-7, 0, 7, int.MaxValue],
                beta["Values"].GetProperty("children").EnumerateArray().Select(value => value.GetProperty("value").GetInt32()).ToArray());

            var defaults = Properties(rows["Defaults"]);
            Assert.Equal(0, defaults["Number"].GetProperty("value").GetInt32());
            Assert.Equal(0, defaults["LargeNumber"].GetProperty("value").GetInt64());
            Assert.Equal(string.Empty, defaults["Message"].GetProperty("value").GetString());
            Assert.Equal("EFixtureEnum::None", defaults["Kind"].GetProperty("value").GetString());
            var defaultNested = Children(defaults["Nested"]);
            Assert.Equal(0, defaultNested["Marker"].GetProperty("value").GetInt32());
            Assert.Equal(string.Empty, defaultNested["Label"].GetProperty("value").GetString());
            Assert.False(defaultNested["bEnabled"].GetProperty("value").GetBoolean());
            Assert.Empty(defaultNested["Samples"].GetProperty("children").EnumerateArray());
            Assert.Empty(defaults["Values"].GetProperty("children").EnumerateArray());
            return document;
        }

        try
        {
            File.Copy(Path.Combine(fixtures, "CUE4ParseFixtures-Uncompressed.usmap"),
                Path.Combine(directory.FullName, "CUE4ParseFixtures-Uncompressed.usmap"));
            foreach (var serialization in new[] { "Tagged", "Unversioned" })
            {
                var root = data.CreateSubdirectory(serialization).FullName;
                foreach (var file in Directory.GetFiles(fixtures, "global.u*")
                    .Concat(Directory.GetFiles(Path.Combine(fixtures, serialization), "*.u*")))
                {
                    File.Copy(file, Path.Combine(root, Path.GetFileName(file)));
                }
                var profileFile = Path.Combine(directory.FullName, $"{serialization}.json");
                File.WriteAllText(profileFile,
                    $$"""{"game":"GAME_{{engine}}","root":"data/{{serialization}}","mappings":"CUE4ParseFixtures-Uncompressed.usmap"}""");
            }
            File.WriteAllText(noMapProfile, $$"""{"game":"GAME_{{engine}}","root":"data/Unversioned"}""");

            var tagged = await VerifyTable("Tagged", false);
            var unversioned = await VerifyTable("Unversioned", true);
            static string Normalize(string json) =>
                Regex.Replace(json, "(pkg|obj):[0-9A-F]{64}:", "$1:<version>:");
            Assert.Equal(Normalize(tagged.GetRawText()), Normalize(unversioned.GetRawText()));

            var noMap = await Check(noMapProfile, 0, null, "info");
            Assert.False(noMap.GetProperty("mappings").GetBoolean());
            var search = await Check(noMapProfile, 0, null, "search", "DT_AllProperties");
            var package = Assert.Single(search.GetProperty("items").EnumerateArray()).GetProperty("id").GetString()!;
            var unmapped = await Run(["search", "NestedAlpha", "--scan", "text", "--no-daemon"], directory.FullName, config, noMapProfile);
            Assert.Equal(6, unmapped.Exit);
            Assert.Equal("partial", JsonLine(unmapped.Stderr).GetProperty("code").GetString());
            var missing = JsonLine(unmapped.Stdout);
            Assert.Empty(missing.GetProperty("items").EnumerateArray());
            Assert.True(missing.GetProperty("scan").GetProperty("text").GetProperty("mappingRequired").GetInt32() > 0);
            var mapped = await Run(["search", "NestedAlpha", "--scan", "text", "--no-daemon"], directory.FullName, config,
                Path.Combine(directory.FullName, "Unversioned.json"));
            Assert.True(mapped.Exit is 0 or 6, mapped.Stderr);
            if (mapped.Exit == 6) Assert.Equal("partial", JsonLine(mapped.Stderr).GetProperty("code").GetString());
            else Assert.Empty(mapped.Stderr);
            var fields = JsonLine(mapped.Stdout).GetProperty("items").EnumerateArray().ToArray();
            Assert.Equal(2, fields.Select(x => x.GetProperty("id").GetString()).Distinct().Count());
            var field = Assert.Single(fields, x => x.GetProperty("type").GetString() == "DataTable");
            Assert.Equal("dataTable.field", field.GetProperty("source").GetString());
            Assert.Equal("NestedAlpha", field.GetProperty("context").GetString());
            Assert.StartsWith("/", field.GetProperty("at").GetString());
            var tableId = field.GetProperty("id").GetString()!;
            var ordinal = field.GetProperty("index").ToString();
            var mappedProfile = Path.Combine(directory.FullName, "Unversioned.json");
            var rowPage = await Check(mappedProfile, 0, null, "inspect", tableId, "--entry", ordinal);
            Assert.Equal("Alpha", rowPage.GetProperty("rowName").GetString());
            var selected = await Check(mappedProfile, 0, null,
                "inspect", tableId, "--entry", ordinal, "--at", field.GetProperty("at").GetString()!);
            Assert.Equal("NestedAlpha", selected.GetProperty("selected").GetProperty("value").GetString());
            await Check(noMapProfile, 5, "mapping_required", "inspect", package);
            await Check(noMapProfile, 5, "mapping_required",
                "export", package, "--format", "json", "--output", "no-map-package");
            var objectId = $"obj:{package[4..]}#0";
            await Check(noMapProfile, 5, "mapping_required", "inspect", objectId, "--entry", ordinal);
            await Check(noMapProfile, 5, "mapping_required",
                "export", objectId, "--format", "json", "--output", "no-map-object");
            Assert.False(Directory.Exists(Path.Combine(directory.FullName, "no-map-package")));
            Assert.False(Directory.Exists(Path.Combine(directory.FullName, "no-map-object")));
        }
        finally
        {
            if (!independent && OperatingSystem.IsWindows()) await Run(["daemon", "stop"], config: config);
            directory.Delete(true);
        }
    }
}
