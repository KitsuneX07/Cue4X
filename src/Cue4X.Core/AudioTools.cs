using System.Diagnostics;

namespace Cue4X.Core;

public static class AudioTools
{
    public const string Version = "r2168";
    public static string DirectoryPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Cue4X", "tools", "vgmstream", Version);

    internal static byte[] Decode(byte[] data, string codec)
    {
        var rada = codec == "rada";
        var tool = rada ? Environment.GetEnvironmentVariable("CUE4X_RADADEC") :
            Environment.GetEnvironmentVariable("CUE4X_VGMSTREAM") ?? Path.Combine(DirectoryPath, "vgmstream-cli.exe");
        if (string.IsNullOrEmpty(tool) || !Path.IsPathFullyQualified(tool) || !File.Exists(tool) ||
            !Path.GetFileName(tool).Equals(rada ? "radadec.exe" : "vgmstream-cli.exe", StringComparison.OrdinalIgnoreCase))
            throw new SelectionError(rada ? "radadec_missing" : "vgmstream_missing");
        return Run(new ProcessStartInfo(tool), data, codec, 30000);
    }

    internal static byte[] Run(ProcessStartInfo start, byte[] data, string codec, int timeout)
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var input = Path.Combine(folder.FullName, "track." + codec);
            var output = Path.Combine(folder.FullName, "track.wav");
            File.WriteAllBytes(input, data);
            start.UseShellExecute = false;
            start.CreateNoWindow = true;
            start.WorkingDirectory = folder.FullName;
            start.RedirectStandardOutput = true;
            start.RedirectStandardError = true;
            start.Environment["PATH"] = Environment.SystemDirectory;
            if (codec == "rada")
            {
                start.ArgumentList.Add("-i");
                start.ArgumentList.Add(input);
            }
            start.ArgumentList.Add("-o");
            start.ArgumentList.Add(output);
            if (codec != "rada") start.ArgumentList.Add(input);
            using var process = Process.Start(start)!;
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            if (!process.WaitForExit(timeout))
            {
                process.Kill(true);
                process.WaitForExit();
                throw new SelectionError("decoder_timeout");
            }
            if (process.ExitCode != 0 || new FileInfo(output).Length > 512 * 1024 * 1024)
                throw new InvalidDataException();
            return File.ReadAllBytes(output);
        }
        finally { folder.Delete(true); }
    }
}
