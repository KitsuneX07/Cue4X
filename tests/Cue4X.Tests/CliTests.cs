using System.Text.Json;
using Xunit;

namespace Cue4X.Tests;

public sealed class CliTests(CliHost host) : CliTestBase(host)
{
    [Theory]
    [InlineData("export", "--type", "Texture2D", "object")]
    [InlineData("search", "--mode", "properties", "properties")]
    public async Task FocusedSchemaMatchesFullContract(string command, string option, string value, string mode)
    {
        var full = await Success("schema", command);
        var focused = await Success("schema", command, option, value);
        Assert.True(focused.Length < full.Length);
        var original = JsonLine(full).GetProperty("result");
        var result = JsonLine(focused).GetProperty("result");
        Assert.Equal(original.GetProperty("required").GetRawText(), result.GetProperty("required").GetRawText());
        var selected = Assert.Single(result.GetProperty("modes").EnumerateObject());
        Assert.Equal(mode, selected.Name);
        var expected = original.GetProperty("modes").GetProperty(mode);
        if (command == "export")
        {
            Assert.Equal(original.GetProperty("summary").GetRawText(), result.GetProperty("summary").GetRawText());
            Assert.Equal(original.GetProperty("constraints").GetProperty("--manifest").GetString(),
                result.GetProperty("constraints").GetProperty("--manifest").GetString());
            var formats = Assert.Single(selected.Value.GetProperty("formats").EnumerateObject());
            Assert.Equal(value, formats.Name);
            Assert.Equal(expected.GetProperty("formats").GetProperty(value).GetRawText(), formats.Value.GetRawText());
            Assert.Equal(expected.GetProperty("common").GetRawText(), selected.Value.GetProperty("common").GetRawText());
            Assert.True(result.GetProperty("constraints").TryGetProperty("--mip", out _));
            Assert.DoesNotContain("SkeletalMesh", focused);
        }
        else Assert.Equal(expected.GetRawText(), selected.Value.GetRawText());
        var error = await Run(["schema", command, option, "missing"]);
        Assert.Equal(2, error.Exit);
        Assert.Empty(error.Stdout);
        Assert.Equal("invalid_argument", JsonLine(error.Stderr).GetProperty("code").GetString());
    }

    [Fact]
    public async Task HelpExplainsHowToDiscoverCommands()
    {
        var output = await Success("--help");
        Assert.Contains("cue4x help <command>", output);
    }

    [Fact]
    public async Task VersionIsPlainText()
    {
        Assert.Matches(@"^cue4x \d+\.\d+\.\d+\s*$", await Success("--version"));
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("--unknown")]
    [InlineData("--version", "missing")]
    [InlineData("help", "missing")]
    public async Task InvalidRequestsProduceOnlyADiagnostic(params string[] args)
    {
        await Failure(2, "invalid_argument", args);
    }

    [Fact]
    public async Task MissingIdAndOutputHintsNameParameterAndSyntax()
    {
        var missing = Path.Combine(Path.GetTempPath(), "cue4x-missing-" + Guid.NewGuid().ToString("N") + ".txt");
        async Task Check(string field, string expected, params string[] args)
        {
            var result = await Run(args);
            Assert.Equal(2, result.Exit);
            Assert.Empty(result.Stdout);
            var diagnostic = JsonLine(result.Stderr);
            Assert.Equal("invalid_argument", diagnostic.GetProperty("code").GetString());
            Assert.Equal(field, diagnostic.GetProperty("field").GetString());
            Assert.Contains(expected, diagnostic.GetProperty("hint").GetString());
        }

        await Check("id", "cue4x inspect <id>", "inspect");
        await Check("id", "cue4x export <id> --format <format> --output <dir>",
            "export", "--format", "raw", "--output", "out");
        await Check("--output", "cue4x export <id> --format <format> --output <dir>",
            "export", "pkg:" + new string('A', 64) + ":Fixture/Content/Shield.uasset", "--format", "raw");
        await Check("--ids-file", "cue4x inspect --ids-file <file>", "inspect", "--ids-file", missing);
        await Check("--ids-file", "cue4x export --ids-file <file> --format <format> --output <dir>",
            "export", "--ids-file", missing, "--format", "raw", "--output", "out");
        await Check("id", "cue4x export <id> --format <format> --output <dir>",
            "export", "--summary", "--manifest", "rows.jsonl", "--format", "raw", "--output", "out");
        var summary = await Run(["export", "--summary", "--format", "raw", "--output", "out"]);
        Assert.Equal(2, summary.Exit);
        Assert.Empty(summary.Stdout);
        var summaryDiagnostic = JsonLine(summary.Stderr);
        Assert.Equal("invalid_argument", summaryDiagnostic.GetProperty("code").GetString());
        Assert.Equal("Use --summary with --manifest on a synchronous export.", summaryDiagnostic.GetProperty("message").GetString());
    }

    [Fact]
    public async Task SchemaDescribesOnlyAvailableCommands()
    {
        var index = JsonLine(await Success("schema"));
        Assert.Equal(1, index.GetProperty("contractMajor").GetInt32());
        var execution = index.GetProperty("execution");
        var exits = execution.GetProperty("exitCodes");
        Assert.Equal(Enumerable.Range(0, 7), exits.EnumerateObject().Select(e => int.Parse(e.Name)));
        Assert.Contains("stdout", exits.GetProperty("6").GetString());
        Assert.True(execution.GetProperty("stderr").TryGetProperty("code", out _));
        var commands = index.GetProperty("commands").Deserialize<string[]>()!;
        Assert.Contains("schema", commands);
        Assert.Contains("games search", commands);
        Assert.Contains("preview", commands);
        Assert.Contains("export", commands);
        foreach (var name in commands)
        {
            var path = name.Split(' ');
            var detail = JsonLine(await Success(["schema", ..path]));
            Assert.Equal(name, detail.GetProperty("command").GetString());
            var help = await Success(["help", ..path]);
            Assert.Contains(exits.GetProperty("6").GetString()!, help);
            if (name is "search" or "export" or "snapshot" or "diff")
            {
                var submission = detail.GetProperty("submission");
                Assert.Equal("string", submission.GetProperty("required").GetProperty("id").GetString());
                Assert.Contains(submission.GetProperty("workflow").GetString()!, help);
            }
            if (name == "jobs result")
            {
                Assert.Equal(["--failed", "--wait", "--timeout", "--limit", "--cursor"], detail.GetProperty("options").EnumerateArray().Select(o => o.GetProperty("name").GetString()));
                Assert.Equal(["search", "export", "snapshot", "diff"], detail.GetProperty("result").GetProperty("modes").EnumerateObject().Select(m => m.Name));
            }
            var example = detail.GetProperty("example").GetString()!;
            Assert.Contains(example, help);
            if (name.StartsWith("jobs ", StringComparison.Ordinal) || name is "snapshot" or "diff" or "info" or "search" or "inspect" or "placements" or "refs" or "index build" or "preview" or "export" || name.StartsWith("daemon ", StringComparison.Ordinal) || name.StartsWith("profile ", StringComparison.Ordinal))
                Assert.StartsWith($"cue4x {name}", example);
            else
                await Success(example.Split(' ')[1..]);
        }
    }

    [Fact]
    public async Task SchemaReportsSelectableFieldsWithoutMount()
    {
        static string[] Names(string json) => JsonLine(json).GetProperty("fields").EnumerateArray()
            .Select(value => value.GetString()!).ToArray();

        Assert.Equal(["id", "path", "kind"], Names(await Success("schema", "search")));
        Assert.Equal(["id", "slot", "name", "type", "at", "count", "value", "truncated"], Names(await Success("schema", "inspect")));
        Assert.Equal(["id", "path"], Names(await Success("schema", "refs")));
        Assert.Empty(Names(await Success("schema", "export")));
        Assert.Empty(Names(await Success("schema", "preview")));
        var info = await Success("schema", "info");
        Assert.Empty(Names(info));
        Assert.Contains("--probe-mappings", await Success("help", "info"));
        Assert.Contains("--probe-mappings", info);
        Assert.Equal("unknown", JsonLine(info).GetProperty("result").GetProperty("mappingProbe").GetProperty("buildCompatibility").GetString());
    }

    [Fact]
    public async Task FieldSelectionMatchesSchemaBeforeMount()
    {
        const string version = "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
        var package = $"pkg:{version}:Fixture/Content/Test.uasset";
        var obj = $"obj:{version}:Fixture/Content/Test.uasset#0";
        await Failure(2, "invalid_field", "search", "--fields", "type");
        await Failure(2, "invalid_field", "inspect", package, "--fields", "path");
        await Failure(2, "invalid_field", "inspect", obj, "--fields", "id");
        await Failure(2, "invalid_field", "refs", package, "--fields", "kind");
        await Failure(5, "profile_required", "search", "--fields", "id,path,kind");
        await Failure(5, "profile_required", "inspect", package, "--fields", "id,slot,name,type");
        await Failure(5, "profile_required", "inspect", obj, "--fields", "at,name,type,count,value,truncated");
        await Failure(5, "profile_required", "refs", package, "--fields", "id,path");
    }

    [Theory]
    [InlineData("wUtHeRiNg", "GAME_WutheringWaves", "GAME_UE4_26", true)]
    [InlineData("UE5_9", "GAME_UE5_9", "GAME_UE5_9", false)]
    [InlineData("UE5_LATEST", "GAME_UE5_LATEST", "GAME_UE5_9", false)]
    public async Task SearchReturnsThePresetAndItsBaseEngine(string text, string id, string engine, bool specialized)
    {
        var page = JsonLine(await Success("games", "search", text));
        var item = Assert.Single(page.GetProperty("items").EnumerateArray());
        Assert.Equal(id, item.GetProperty("id").GetString());
        Assert.Equal(engine, item.GetProperty("engine").GetString());
        Assert.Equal(specialized, item.GetProperty("specialized").GetBoolean());
        Assert.Equal(JsonValueKind.Null, page.GetProperty("next").ValueKind);
    }

    [Fact]
    public async Task CursorResumesTheSameQueryInAnotherProcess()
    {
        var first = JsonLine(await Success("games", "search", "UE4_26", "--limit", "1"));
        Assert.Equal("GAME_UE4_26", Assert.Single(first.GetProperty("items").EnumerateArray()).GetProperty("id").GetString());
        var token = first.GetProperty("next").GetString()!;
        var second = JsonLine(await Success("games", "search", "UE4_26", "--cursor", token));
        Assert.Equal("GAME_UE4_26_Plus", Assert.Single(second.GetProperty("items").EnumerateArray()).GetProperty("id").GetString());
        Assert.Equal(JsonValueKind.Null, second.GetProperty("next").ValueKind);
        await Failure(2, "invalid_cursor", "games", "search", "UE5", "--cursor", token);
        await Failure(2, "invalid_cursor", "games", "search", "UE4_26", "--cursor", token + "x");
    }

    [Theory]
    [InlineData("--limt")]
    [InlineData("--limit")]
    [InlineData("--limit", "abc")]
    [InlineData("--limit", "0")]
    [InlineData("--limit", "101")]
    [InlineData("--limit", "1", "--limit", "2")]
    [InlineData("more", "arguments")]
    public async Task SearchRejectsInvalidArguments(params string[] args)
    {
        await Failure(2, "invalid_argument", ["games", "search", ..args]);
    }

    [Fact]
    public async Task SearchTreatsTextLiterallyAndAllowsEmptyResults()
    {
        var page = JsonLine(await Success("games", "search", ".*"));
        Assert.Empty(page.GetProperty("items").EnumerateArray());
        Assert.Equal(JsonValueKind.Null, page.GetProperty("next").ValueKind);
        await Success("games", "search", "--", "--limt");
    }

    [Fact]
    public async Task BrowsePagesAreBoundedAndOrderedByPresetId()
    {
        var first = JsonLine(await Success("games", "search"));
        var next = first.GetProperty("next").GetString()!;
        var second = JsonLine(await Success("games", "search", "--limit", "100", "--cursor", next));
        var firstRows = first.GetProperty("items");
        var secondRows = second.GetProperty("items");
        Assert.Equal(20, firstRows.GetArrayLength());
        Assert.Equal(100, secondRows.GetArrayLength());
        var ids = firstRows.EnumerateArray().Concat(secondRows.EnumerateArray())
            .Select(row => row.GetProperty("id").GetString()!).ToArray();
        Assert.Equal(ids.Distinct().Order(StringComparer.Ordinal), ids);
    }

    [Fact]
    public async Task SearchHelpAndSchemaExplainHowToUseResults()
    {
        var help = await Success("help", "games", "search");
        Assert.Equal(help, await Success("games", "search", "--help"));
        Assert.Contains("cue4x games search Wuthering", await Success("--help"));
        var detail = JsonLine(await Success("schema", "games", "search"));
        var options = detail.GetProperty("options").EnumerateArray();
        var limit = Assert.Single(options, o => o.GetProperty("name").GetString() == "--limit");
        Assert.Equal(20, limit.GetProperty("default").GetInt32());
        Assert.Contains("--cursor", help);
        Assert.Contains("game-specific", help);
    }

    [Fact]
    public async Task CursorFromADifferentCatalogRequiresRestart()
    {
        // A v1 cursor for UE4_26 after one result in a simulated earlier catalog.
        const string token = "0000000000000000.1.F1A6E43C1D1BDBF3C0D9992871866F49";
        await Failure(4, "stale_cursor", "games", "search", "UE4_26", "--cursor", token);
    }
}
