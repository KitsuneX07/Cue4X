using System.Text;

namespace Cue4X.Cli;

internal static class BatchInput
{
    public const int MaxItems = 10000;

    public static string[]? Read(string file)
    {
        try
        {
            using var stream = File.OpenRead(file);
            if (stream.Length > 4 * 1024 * 1024) return null;
            using var reader = new StreamReader(stream, new UTF8Encoding(true, true), detectEncodingFromByteOrderMarks: false);
            var lines = new List<string>();
            while (reader.ReadLine() is { } line)
            {
                if (lines.Count == MaxItems) return null;
                lines.Add(line);
            }
            return lines.Count == 0 ? null : lines.ToArray();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }
}
