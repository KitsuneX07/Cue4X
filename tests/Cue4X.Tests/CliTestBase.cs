using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Xunit;

[assembly: CollectionBehavior(MaxParallelThreads = 6)]

namespace Cue4X.Tests;

// Windows daemon pipes include the CLI assembly path. Each class owns its
// own endpoint across calls, including stop/restart and job polling.
public sealed class CliHost : IAsyncLifetime
{
    private readonly DirectoryInfo? directory;
    private string AssemblyPath { get; }

    public CliHost()
    {
        var source = AppContext.BaseDirectory;
        AssemblyPath = Path.Combine(source, "cue4x.dll");
        if (!OperatingSystem.IsWindows()) return;

        directory = Directory.CreateTempSubdirectory();
        AssemblyPath = Path.Combine(directory.FullName, "cue4x.dll");
        foreach (var file in Directory.EnumerateFiles(source, "*.dll")
            .Concat(Directory.EnumerateFiles(source, "cue4x.*.json")))
            File.Copy(file, Path.Combine(directory.FullName, Path.GetFileName(file)));

        var native = Path.Combine(source, "runtimes", RuntimeInformation.RuntimeIdentifier, "native");
        if (Directory.Exists(native))
            foreach (var file in Directory.EnumerateFiles(native, "*.dll"))
                File.Copy(file, Path.Combine(directory.FullName, Path.GetFileName(file)));
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        if (directory == null) return;
        await Run(["daemon", "stop"]);
        directory.Delete(true);
    }

    internal async Task<(int Exit, string Stdout, string Stderr)> Run(string[] args, string? directory = null, string? config = null, string? profile = null, string? decoder = null, string? radaDecoder = null)
    {
        var start = new ProcessStartInfo("dotnet")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        start.WorkingDirectory = directory ?? Environment.CurrentDirectory;
        if (this.directory != null) start.Environment["LOCALAPPDATA"] = this.directory.FullName;
        if (radaDecoder != null) start.Environment["CUE4X_RADADEC"] = radaDecoder;
        if (decoder != null) start.Environment["CUE4X_VGMSTREAM"] = decoder;
        start.Environment["CUE4X_PROFILE"] = profile;
        start.Environment["CUE4X_CONFIG_HOME"] = config ?? Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        start.ArgumentList.Add(AssemblyPath);
        foreach (var arg in args)
            start.ArgumentList.Add(arg);

        using var process = Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        return (process.ExitCode, await stdout, await stderr);
    }
}

public abstract class CliTestBase(CliHost host) : IClassFixture<CliHost>
{
    protected async Task Failure(int expectedExit, string code, params string[] args)
    {
        var (exit, stdout, stderr) = await host.Run(args);
        Assert.Equal(expectedExit, exit);
        Assert.Empty(stdout);
        var diagnostic = JsonLine(stderr);
        Assert.Equal(code, diagnostic.GetProperty("code").GetString());
        Assert.NotEmpty(diagnostic.GetProperty("hint").GetString()!);
    }

    protected static void AssertRequired(JsonElement schema, JsonElement result, string key = "required")
    {
        foreach (var field in schema.GetProperty(key).EnumerateArray())
            Assert.True(result.TryGetProperty(field.GetString()!, out _), field.GetString());
    }

    protected static JsonElement JsonLine(string text)
    {
        Assert.EndsWith("\n", text);
        Assert.Equal(1, text.Count(c => c == '\n'));
        return JsonSerializer.Deserialize<JsonElement>(text);
    }

    protected async Task<string> Success(params string[] args)
    {
        var (exit, stdout, stderr) = await host.Run(args);
        Assert.Empty(stderr);
        Assert.Equal(0, exit);
        return stdout;
    }

    protected Task<(int Exit, string Stdout, string Stderr)> Run(string[] args, string? directory = null, string? config = null, string? profile = null, string? decoder = null, string? radaDecoder = null) =>
        host.Run(args, directory, config, profile, decoder, radaDecoder);
}
