using System.Diagnostics;
using System.Text.Json;
using Xunit;

namespace Cue4X.Tests;

public partial class CliTests
{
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
    public async Task SchemaDescribesOnlyAvailableCommands()
    {
        var index = JsonLine(await Success("schema"));
        Assert.Equal(1, index.GetProperty("contractMajor").GetInt32());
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
            var example = detail.GetProperty("example").GetString()!;
            Assert.Contains(example, help);
            if (name.StartsWith("jobs ", StringComparison.Ordinal) || name is "snapshot" or "diff" or "info" or "search" or "inspect" or "refs" or "preview" or "export" || name.StartsWith("daemon ", StringComparison.Ordinal) || name.StartsWith("profile ", StringComparison.Ordinal))
                Assert.StartsWith($"cue4x {name}", example);
            else
                await Success(example.Split(' ')[1..]);
        }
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

    private static async Task Failure(int expectedExit, string code, params string[] args)
    {
        var (exit, stdout, stderr) = await Run(args);
        Assert.Equal(expectedExit, exit);
        Assert.Empty(stdout);
        var diagnostic = JsonLine(stderr);
        Assert.Equal(code, diagnostic.GetProperty("code").GetString());
        Assert.NotEmpty(diagnostic.GetProperty("hint").GetString()!);
    }

    private static JsonElement JsonLine(string text)
    {
        Assert.EndsWith("\n", text);
        Assert.Equal(1, text.Count(c => c == '\n'));
        return JsonSerializer.Deserialize<JsonElement>(text);
    }

    private static async Task<string> Success(params string[] args)
    {
        var (exit, stdout, stderr) = await Run(args);
        Assert.Empty(stderr);
        Assert.Equal(0, exit);
        return stdout;
    }

    private static async Task<(int Exit, string Stdout, string Stderr)> Run(string[] args, string? directory = null, string? config = null, string? profile = null, string? decoder = null, string? radaDecoder = null)
    {
        var start = new ProcessStartInfo("dotnet")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        start.WorkingDirectory = directory ?? Environment.CurrentDirectory;
        if (radaDecoder != null) start.Environment["CUE4X_RADADEC"] = radaDecoder;
        if (decoder != null) start.Environment["CUE4X_VGMSTREAM"] = decoder;
        start.Environment["CUE4X_PROFILE"] = profile;
        start.Environment["CUE4X_CONFIG_HOME"] = config ?? Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "cue4x.dll"));
        foreach (var arg in args)
            start.ArgumentList.Add(arg);

        using var process = Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        return (process.ExitCode, await stdout, await stderr);
    }
}
