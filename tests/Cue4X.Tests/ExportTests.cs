using System.Text.Json;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Xunit;

namespace Cue4X.Tests;

public partial class CliTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ExportPublishesOnlyValidatedObjects(bool independent)
    {
        var directory = Directory.CreateTempSubdirectory();
        var profile = Path.Combine(directory.FullName, "demo.json");
        var config = directory.CreateSubdirectory("config").FullName;
        var root = directory.CreateSubdirectory("data");
        var output = Path.Combine(directory.FullName, "out");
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
        async Task<string> ObjectId(string name, int slot)
        {
            var package = (await Check(0, null, "search", name))[0].GetProperty("id").GetString()!;
            return (await Check(0, null, "inspect", package))[slot].GetProperty("id").GetString()!;
        }
        void Pixel(JsonElement row, string name, byte red)
        {
            var path = Path.Combine(output, name + ".png");
            Assert.True(row.GetProperty("written").GetBoolean());
            Assert.Equal(path, row.GetProperty("path").GetString());
            Assert.Equal(new FileInfo(path).Length, row.GetProperty("bytes").GetInt64());
            using var image = Image.Load<Rgba32>(path);
            Assert.Equal((1, 1), (image.Width, image.Height));
            Assert.Equal(new Rgba32(red, 2, 3, 255), image[0, 0]);
        }

        try
        {
            File.WriteAllText(profile, """{"game":"GAME_UE4_27","root":"data"}""");
            foreach (var file in Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "Fixtures"), "*.pak"))
                File.Copy(file, Path.Combine(root.FullName, Path.GetFileName(file)));
            var shield = await ObjectId("Shield", 1);
            var badge = await ObjectId("Badge", 0);
            string[] options = ["--format", "png", "--output", "out"];
            await Check(2, "invalid_argument", ["export", ..Enumerable.Repeat(badge, 21), ..options]);
            await Check(2, "invalid_argument", ["export", shield, shield[..^1] + "0", ..options]);
            await Check(3, "not_found", ["export", badge, shield[..^1] + "2", ..options]);
            await Check(2, "invalid_argument", "export", badge, "--format", "png", "--output", "data/out");
            await Check(2, "invalid_argument", ["export", badge, "bad", ..options]);
            var stale = shield[..4] + new string('0', 64) + shield[68..];
            await Check(4, "stale_id", ["export", badge, stale, ..options]);
            await Check(2, "invalid_argument", "export", badge, "--format", "png", "--output", "out/../data");
            await Check(2, "invalid_argument", "export", badge, "--format", "png", "--output", "NUL");
            await Check(2, "invalid_argument", "export", badge, "--format", "jpg", "--output", "out");
            Assert.False(Directory.Exists(output));
            Assert.False(Directory.Exists(Path.Combine(root.FullName, "out")));
            if (OperatingSystem.IsWindows())
            {
                using var junction = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe")
                {
                    ArgumentList = { "/d", "/c", "mklink", "/J", "out", "data" },
                    WorkingDirectory = directory.FullName,
                    RedirectStandardOutput = true,
                    CreateNoWindow = true,
                    UseShellExecute = false
                })!;
                await junction.WaitForExitAsync();
                Assert.Equal(0, junction.ExitCode);
                await Check(2, "invalid_argument", ["export", badge, ..options, "--overwrite"]);
                Assert.False(File.Exists(Path.Combine(root.FullName, "Badge.png")));
                Directory.Delete(output);
            }
            Directory.CreateDirectory(output);
            var blocked = Directory.CreateDirectory(Path.Combine(output, "Shield.png"));
            await Check(5, "io_error", ["export", shield, ..options]);
            Assert.Empty(Directory.GetFiles(output));
            blocked.Delete();
            var filePath = Path.Combine(output, "Badge.png");
            File.WriteAllText(filePath, "old");
            var mixed = await Check(6, "partial", ["export", badge, shield, ..options]);
            Assert.Equal("output_exists", mixed[0].GetProperty("code").GetString());
            Assert.Equal("old", File.ReadAllText(filePath));
            Pixel(mixed[1], "Shield", 50);
            await Check(4, "output_exists", ["export", badge, ..options]);
            Pixel((await Check(0, null, ["export", mixed[0].GetProperty("id").GetString()!, ..options, "--overwrite"]))[0], "Badge", 30);
            var failed = await Run(["export", shield, badge, ..options, ..independent ? new[] { "--no-daemon" } : Array.Empty<string>()],
                directory.FullName, config, profile);
            Assert.Equal(4, failed.Exit);
            Assert.Empty(failed.Stdout);
            var diagnostics = failed.Stderr.Split('\n', StringSplitOptions.RemoveEmptyEntries);
            Assert.Equal(new[] { shield, badge }, diagnostics.Select(line => JsonSerializer.Deserialize<JsonElement>(line).GetProperty("id").GetString()));
            Assert.Equal(2, Directory.GetFiles(output).Length);
        }
        finally
        {
            if (!independent && OperatingSystem.IsWindows()) await Run(["daemon", "stop"], config: config);
            directory.Delete(true);
        }
    }
}
