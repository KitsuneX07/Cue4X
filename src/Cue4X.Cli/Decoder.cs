using System.CommandLine;
using System.IO.Compression;
using System.Security.Cryptography;
using Cue4X.Core;

namespace Cue4X.Cli;

internal static class Decoder
{
    internal const string Source = "https://github.com/vgmstream/vgmstream/releases/download/" + AudioTools.Version + "/vgmstream-win64.zip";
    private const string Digest = "692d45070852a35c1fa42726aa3c9de528e44eec925d37d99b1074256b99a229";

    internal static CliCommand Create() => CreateCommand(AudioTools.DirectoryPath, Download, Digest);

    private static byte[] Download()
    {
        using var client = new HttpClient { MaxResponseContentBufferSize = 128 * 1024 * 1024 };
        return client.GetByteArrayAsync(Source).GetAwaiter().GetResult();
    }

    internal static CliCommand CreateCommand(string destination, Func<byte[]> download, string digest)
    {
        var consent = new Option<bool>("--consent") { Description = "Only after explicit user approval for this download.", Arity = ArgumentArity.Zero };
        var command = new CliCommand("install-vgmstream", "Install optional Windows x64 WAV decoder from " + Source + ". Returns status installed or reused.",
            "cue4x install-vgmstream --consent", new { path = "absolute decoder path", status = "installed | reused" }) { Errors = ["invalid_argument", "unsupported", "install_failed"] };
        command.Add(consent);
        command.SetAction(p =>
        {
            if (!p.GetValue(consent)) return Output.Invalid("Explicit approval required before passing --consent.");
            if (!OperatingSystem.IsWindows() || System.Runtime.InteropServices.RuntimeInformation.OSArchitecture != System.Runtime.InteropServices.Architecture.X64)
                return Output.Error(Exit.Unavailable, "unsupported", "Requires Windows x64.", "Use a supported host.");
            try
            {
                return Output.Json(Install(destination, download, digest));
            }
            catch (Exception)
            {
                return Output.Error(Exit.Unavailable, "install_failed", "Decoder download, verification or installation failed.", "Check connectivity and local permissions or configure an offline copy.");
            }
        });
        return command;
    }

    internal sealed record Result(string Path, string Status);

    internal static Result Install(string destination, Func<byte[]> download, string digest)
    {
        var executable = Path.Combine(destination, "vgmstream-cli.exe");
        if (File.Exists(executable)) return new(executable, "reused");
        var bytes = download();
        if (!Convert.ToHexStringLower(SHA256.HashData(bytes)).Equals(digest, StringComparison.Ordinal))
            throw new InvalidDataException();
        var parent = Directory.CreateDirectory(UserStorage.DirectoryPath(Path.GetDirectoryName(destination)!));
        var staging = parent.CreateSubdirectory(Guid.NewGuid().ToString("N"));
        try
        {
            using var archive = new ZipArchive(new MemoryStream(bytes));
            long remaining = 512 * 1024 * 1024;
            foreach (var entry in archive.Entries)
            {
                if (entry.FullName != entry.Name || entry.Name.AsSpan().ContainsAny('/', '\\', ':') ||
                    entry.Name is "." or ".." || entry.Name.TrimEnd(' ', '.') != entry.Name)
                    throw new InvalidDataException();
                if (entry.Name != "vgmstream-cli.exe" && !entry.Name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) continue;
                if (entry.Length <= 0 || entry.Length > remaining) throw new InvalidDataException();
                remaining -= entry.Length;
                entry.ExtractToFile(Path.Combine(staging.FullName, entry.Name));
            }
            if (!File.Exists(Path.Combine(staging.FullName, "vgmstream-cli.exe"))) throw new InvalidDataException();
            File.WriteAllLines(Path.Combine(staging.FullName, ".cue4x-files"), staging.GetFiles().Select(f => f.Name));
            Directory.Move(staging.FullName, destination);
            return new(executable, "installed");
        }
        finally { if (staging.Exists) staging.Delete(true); }
    }
}
