using System.Diagnostics;
using System.Text.Json;
using Xunit;

namespace Cue4X.Tests;

public class CliTests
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

    private static async Task<(int Exit, string Stdout, string Stderr)> Run(string[] args)
    {
        var start = new ProcessStartInfo("dotnet")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        start.Environment.Remove("CUE4X_PROFILE");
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
