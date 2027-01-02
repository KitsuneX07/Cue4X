using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using Cue4X.Core;
using Xunit;
using Installer = Cue4X.Cli.Decoder;

namespace Cue4X.Tests;

public sealed class DecoderTests(CliHost host) : CliTestBase(host)
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MissingDecoderOnlyBlocksConversion(bool independent)
    {
        var dir = Directory.CreateTempSubdirectory();
        var root = dir.CreateSubdirectory("data");
        var config = dir.CreateSubdirectory("config").FullName;
        var profile = Path.Combine(dir.FullName, "demo.json");
        try
        {
            File.WriteAllText(profile, """{"game":"GAME_UE4_27","root":"data"}""");
            var pak = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Audio.pak"));
            "wem"u8.CopyTo(pak.AsSpan(pak.AsSpan().IndexOf("Impulse.ogg"u8) + 8));
            File.WriteAllBytes(Path.Combine(root.FullName, "Audio.pak"), pak);
            Task<(int Exit, string Stdout, string Stderr)> Invoke(params string[] args) =>
                Run(independent ? [.. args, "--no-daemon"] : args, dir.FullName, config, profile,
                    Path.Combine(dir.FullName, "missing", "vgmstream-cli.exe"));
            async Task<string> Id(string name) =>
                JsonLine((await Invoke("search", name, "--kind", "file")).Stdout).GetProperty("items")[0].GetProperty("id").GetString()!;
            var wem = await Id("Impulse");
            var click = await Id("Click");
            var preview = await Invoke("preview", wem, "--duration-ms", "25");
            Assert.Equal(5, preview.Exit);
            Assert.Empty(preview.Stdout);
            Assert.Contains("vgmstream_missing", preview.Stderr);
            Assert.DoesNotContain("radadec", preview.Stderr);
            Assert.Contains("explicit approval", JsonLine(preview.Stderr).GetProperty("hint").GetString());
            var batch = await Invoke("export", wem, click, "--format", "wav", "--output", "out");
            Assert.Equal(6, batch.Exit);
            Assert.Contains("vgmstream_missing", batch.Stdout);
            Assert.True(File.Exists(Path.Combine(dir.FullName, "out", "Click.wav")));
            var original = await Invoke("export", wem, "--format", "audio", "--output", "out");
            Assert.Equal(0, original.Exit);
            Assert.Empty(original.Stderr);
            Assert.True(File.ReadAllBytes(Path.Combine(dir.FullName, "out", "Impulse.audio")).AsSpan().StartsWith("OggS"u8));
        }
        finally
        {
            if (!independent && OperatingSystem.IsWindows()) await Run(["daemon", "stop"], config: config);
            dir.Delete(true);
        }
    }

    [Fact]
    public async Task InstallRequiresConsent()
    {
        var result = await Run(["install-vgmstream"]);
        Assert.Equal(2, result.Exit);
        Assert.Empty(result.Stdout);
        Assert.Contains("invalid_argument", result.Stderr);
    }

    [Fact]
    public void RejectEscapingArchiveAndKeepExistingFiles()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var target = dir.CreateSubdirectory("existing");
            var original = Path.Combine(target.FullName, "original.dll");
            File.WriteAllText(original, "existing");
            using var stream = new MemoryStream();
            using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, true))
            {
                using (var entry = archive.CreateEntry("vgmstream-cli.exe").Open()) entry.WriteByte(1);
                using (var entry = archive.CreateEntry("../original.dll").Open()) entry.WriteByte(2);
            }
            var bytes = stream.ToArray();
            var digest = Convert.ToHexStringLower(SHA256.HashData(bytes));
            Assert.Throws<InvalidDataException>(() => Installer.Install(target.FullName, () => bytes, digest));
            Assert.Equal("existing", File.ReadAllText(original));
            Assert.Single(dir.EnumerateFileSystemInfos());
            Assert.Single(target.EnumerateFiles());
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void VerifyBeforePublishing()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var target = Path.Combine(root.FullName, "tools");
            using var stream = new MemoryStream();
            using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, true))
            using (var entry = archive.CreateEntry("vgmstream-cli.exe").Open())
                entry.WriteByte(42);
            var bytes = stream.ToArray();
            Assert.Throws<InvalidDataException>(() => Installer.Install(target, () => bytes, "bad"));
            Assert.False(Directory.Exists(target));
            var digest = Convert.ToHexStringLower(SHA256.HashData(bytes));
            var downloads = 0;
            byte[] Download()
            {
                downloads++;
                return bytes;
            }

            var path = Path.Combine(target, "vgmstream-cli.exe");
            if (OperatingSystem.IsWindows() && System.Runtime.InteropServices.RuntimeInformation.OSArchitecture == System.Runtime.InteropServices.Architecture.X64)
            {
                var stdout = Console.Out;
                var stderr = Console.Error;
                using var output = new StringWriter();
                using var errors = new StringWriter();
                try
                {
                    Console.SetOut(output);
                    Console.SetError(errors);
                    var failed = Installer.CreateCommand(target, () => bytes, "bad");
                    Assert.Equal(5, failed.Parse(["--consent"]).Invoke());
                    Assert.Empty(output.ToString());
                    Assert.Contains("install_failed", errors.ToString());
                    errors.GetStringBuilder().Clear();

                    var command = Installer.CreateCommand(target, Download, digest);
                    foreach (var status in new[] { "installed", "reused" })
                    {
                        Assert.Equal(0, command.Parse(["--consent"]).Invoke());
                        Assert.Empty(errors.ToString());
                        var result = JsonLine(output.ToString());
                        Assert.Equal(path, result.GetProperty("path").GetString());
                        Assert.Equal(status, result.GetProperty("status").GetString());
                        output.GetStringBuilder().Clear();
                    }
                }
                finally
                {
                    Console.SetOut(stdout);
                    Console.SetError(stderr);
                }
            }
            else
            {
                Assert.Equal(new Installer.Result(path, "installed"), Installer.Install(target, Download, digest));
                Assert.Equal(new Installer.Result(path, "reused"), Installer.Install(target, Download, digest));
            }
            Assert.Equal(1, downloads);
            Assert.Equal(new byte[] { 42 }, File.ReadAllBytes(path));
            Assert.Contains("vgmstream-cli.exe", File.ReadAllLines(Path.Combine(target, ".cue4x-files")));
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public void BuiltInAdxProducesValidWave()
    {
        var pak = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Audio.pak"));
        var wave = pak.AsSpan(pak.AsSpan().IndexOf("RIFF"u8), 1644).ToArray();
        var samples = new VGAudio.Containers.Wave.WaveReader().Read(wave);
        var adx = new VGAudio.Containers.Adx.AdxWriter().GetFile(samples);
        var converted = AudioExport.Convert(adx, "wav", codec: "adx");
        Assert.True(converted.AsSpan().StartsWith("RIFF"u8));
        Assert.Equal(8000, BitConverter.ToInt32(converted, 24));
        Assert.True(converted.Length > 44);
    }

    [Fact]
    public void SubstituteReturnsPcmAndTimesOut()
    {
        if (!OperatingSystem.IsWindows()) return;
        var pak = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Audio.pak"));
        var wave = pak.AsSpan(pak.AsSpan().IndexOf("RIFF"u8), 1644).ToArray();
        Assert.Same(wave, AudioExport.Convert(wave, "audio", codec: "wem"));
        var shell = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
        ProcessStartInfo Fake(string body) => new(shell)
        {
            ArgumentList = { "-NoProfile", "-NonInteractive", "-Command", "& { param($o) " + body + " }" }
        };
        var copy = Fake("[IO.File]::Copy($args[0], $o)");
        var result = AudioTools.Run(copy, wave, "wem", 10000);
        Assert.Equal(Path.Combine(UserStorage.LocalRoot, "temp", "decode"), Path.GetDirectoryName(copy.WorkingDirectory));
        Assert.False(Directory.Exists(copy.WorkingDirectory));
        Assert.Equal(wave, AudioExport.Convert(result, "wav"));
        Assert.Throws<InvalidDataException>(() => AudioTools.Run(Fake("exit 7"), wave, "wem", 10000));
        Assert.Equal("decoder_timeout", Assert.Throws<SelectionError>(() =>
            AudioTools.Run(Fake("Start-Sleep 5"), wave, "wem", 10)).Code);
    }
}
