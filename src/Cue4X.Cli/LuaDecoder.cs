using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using CUE4Parse.UE4.Lua.unluac;
using Cue4X.Core;

namespace Cue4X.Cli;

internal static class LuaDecoder
{
    private const int Limit = 8 * 1024 * 1024;

    // Standard little-endian Lua 5.3, including LUAC_INT and LUAC_NUM.
    private static readonly byte[] Header = Convert.FromHexString(
        "1B4C7561530019930D0A1A0A0408040808" + "78560000000000000000000000287740");

    // Include the main upvalue count and space for one function with a return instruction.
    internal static bool Supported(byte[] data) => data.Length is >= 78 and <= Limit &&
        data.AsSpan().StartsWith(Header);

    internal static string Library(string? path)
    {
        if (!OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture != Architecture.X64 ||
            string.IsNullOrEmpty(path) || !Path.IsPathFullyQualified(path) || !char.IsAsciiLetter(path[0]) ||
            !Path.GetFileName(path).Equals("unluac.dll", StringComparison.OrdinalIgnoreCase) ||
            new DriveInfo(Path.GetPathRoot(path)!).DriveType != DriveType.Fixed || !File.Exists(path))
            throw new SelectionError("unsupported");
        return Path.GetFullPath(path);
    }

    internal static string Decode(byte[] data, CancellationToken cancellation)
    {
        if (!Supported(data)) throw new SelectionError("unsupported");
        var library = Library(Environment.GetEnvironmentVariable("CUE4X_UNLUAC"));
        var host = Environment.ProcessPath!;
        var start = new ProcessStartInfo(host) { WorkingDirectory = AppContext.BaseDirectory };
        if (Path.GetFileNameWithoutExtension(host).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(typeof(LuaDecoder).Assembly.Location);
        start.ArgumentList.Add("--decode-lua");
        start.Environment["CUE4X_UNLUAC"] = library;
        return Run(start, data, cancellation, TimeSpan.FromSeconds(30)).GetAwaiter().GetResult();
    }

    internal static async Task<string> Run(ProcessStartInfo start, byte[] data, CancellationToken cancellation, TimeSpan timeout)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        stop.CancelAfter(timeout);
        stop.Token.ThrowIfCancellationRequested();
        start.UseShellExecute = false;
        start.CreateNoWindow = true;
        start.RedirectStandardInput = start.RedirectStandardOutput = start.RedirectStandardError = true;
        start.Environment["PATH"] = Environment.SystemDirectory;
        using var process = Process.Start(start)!;
        using var registration = stop.Token.Register(() =>
        {
            try { process.Kill(); }
            catch (InvalidOperationException) { /* Already exited. */ }
        });
        try
        {
            var errors = process.StandardError.BaseStream.CopyToAsync(Stream.Null, stop.Token);
            var output = Read(process.StandardOutput.BaseStream, stop.Token);
            await process.StandardInput.BaseStream.WriteAsync(data, stop.Token);
            process.StandardInput.Close();
            var bytes = await output;
            await process.WaitForExitAsync(stop.Token);
            await errors;
            if (process.ExitCode != 0 || bytes.Length == 0) throw new InvalidDataException();
            var text = new UTF8Encoding(false, true).GetString(bytes);
            if (text.Contains('\0')) throw new InvalidDataException();
            return text;
        }
        finally
        {
            if (!process.HasExited) process.Kill();
            await process.WaitForExitAsync();
        }
    }

    private static async Task<byte[]> Read(Stream stream, CancellationToken token)
    {
        using var result = new MemoryStream();
        var buffer = new byte[16384];
        while (true)
        {
            var count = await stream.ReadAsync(buffer, token);
            if (count == 0) return result.ToArray();
            if (result.Length + count > Limit) throw new InvalidDataException();
            result.Write(buffer, 0, count);
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern nint LoadLibraryExW(string path, nint file, uint flags);

    internal static int Worker()
    {
        var data = Read(Console.OpenStandardInput(), CancellationToken.None).GetAwaiter().GetResult();
        if (!Supported(data)) return 1;
        // LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR | LOAD_LIBRARY_SEARCH_SYSTEM32
        var handle = LoadLibraryExW(Library(Environment.GetEnvironmentVariable("CUE4X_UNLUAC")), 0, 0x100 | 0x800);
        if (handle == 0) return 1;
        using var decoder = new Unluac(handle);
        if (decoder.Decompile(data, [], (uint)EUnluacFlags.Decompile, out var output, out _) != EUnluacErrorCode.Ok ||
            output.Length is 0 or > Limit) return 1;
        Console.OpenStandardOutput().Write(output);
        return 0;
    }
}
