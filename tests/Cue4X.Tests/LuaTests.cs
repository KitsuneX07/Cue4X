using System.Diagnostics;
using Cue4X.Cli;
using Cue4X.Core;
using Xunit;

namespace Cue4X.Tests;

public class LuaTests
{
    [Fact]
    public void StandardHeaderOnly()
    {
        var chunk = Convert.FromHexString("1B4C7561530019930D0A1A0A0408040808" +
            "78560000000000000000000000287740" +
            "01" + "00" + "0000000000000000" + "000102" + "0100000026008000" +
            "000000000000000000000000000000000000000000000000");
        Assert.True(LuaDecoder.Supported(chunk));
        foreach (var path in new[] { null, "", "unluac.dll", @"..\unluac.dll", @"C:\wrong.dll" })
            Assert.Equal("unsupported", Assert.Throws<SelectionError>(() => LuaDecoder.Library(path)).Code);
        Assert.False(LuaDecoder.Supported(chunk[..33]));
        Assert.False(LuaDecoder.Supported(new byte[8388609]));
        foreach (var index in Enumerable.Range(0, 33))
        {
            chunk[index] ^= 1;
            Assert.False(LuaDecoder.Supported(chunk));
            chunk[index] ^= 1;
        }
        Assert.Equal("unsupported", Assert.Throws<SelectionError>(() => LuaDecoder.Decode(chunk[..8], default)).Code);
    }

    [Fact]
    public async Task IsolatedOutput()
    {
        if (!OperatingSystem.IsWindows()) return;
        var shell = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
        // Match the worker's input protocol so an early exit cannot race the parent's write.
        const string readInput = "[Console]::OpenStandardInput().CopyTo([IO.Stream]::Null); ";
        Task<string> Fake(string command, int timeout = 10000, CancellationToken token = default) => LuaDecoder.Run(new ProcessStartInfo(shell)
        {
            ArgumentList = { "-NoProfile", "-NonInteractive", "-Command", command }
        }, [42], token, TimeSpan.FromMilliseconds(timeout));

        Assert.Equal("return 42", await Fake("[Console]::Error.Write('noise'); [Console]::Write('return ' + [Console]::OpenStandardInput().ReadByte())"));
        await Assert.ThrowsAsync<InvalidDataException>(() => Fake(readInput + "[Console]::Write('result'); exit 7"));
        await Assert.ThrowsAsync<InvalidDataException>(() => Fake(readInput + "[Console]::Write('x' * 8388609)"));
        await Assert.ThrowsAnyAsync<Exception>(() => Fake("Start-Sleep 60", 100));
        using var cancel = new CancellationTokenSource(100);
        await Assert.ThrowsAnyAsync<Exception>(() => Fake("Start-Sleep 60", token: cancel.Token));
        Assert.True(cancel.IsCancellationRequested);
    }
}
