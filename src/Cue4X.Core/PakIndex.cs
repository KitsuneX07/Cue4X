using System.Security.Cryptography;
using System.Text.Json;

namespace Cue4X.Core;

public sealed record PakIndex(string Version, int Scanned, int Skipped, int Outside, int Failed,
    Dictionary<string, List<string>> Incoming)
{
    internal PackageImports Lookup(string target, StringComparer comparer, CancellationToken cancellation)
    {
        var paths = new Dictionary<string, List<string>>(Incoming, comparer);
        var matches = new List<ResourceId>();
        foreach (var source in paths.GetValueOrDefault(target) ?? [])
        {
            cancellation.ThrowIfCancellationRequested();
            matches.Add(ResourceId.Parse(source));
        }
        return new(matches, Scanned, Skipped, "pak-imports", Outside, Failed, "index");
    }

    internal static PakIndex? Load(string file, string version)
    {
        try
        {
            if (new FileInfo(file).LinkTarget != null) return null;
            var bytes = File.ReadAllBytes(file);
            if (bytes.Length <= 32 || !SHA256.HashData(bytes.AsSpan(32)).AsSpan().SequenceEqual(bytes.AsSpan(0, 32)))
                return null;
            var index = JsonSerializer.Deserialize<PakIndex>(bytes.AsSpan(32));
            return index?.Version == version ? index : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    public static PakIndex Build(GameMount mount, string file, CancellationToken cancellation)
    {
        var incoming = new Dictionary<string, List<string>>(mount.Provider.PathComparer);
        var result = PackageImports.ScanPak(new ResourceIndex(mount), null, mount.Provider, cancellation, incoming);
        var index = new PakIndex(mount.Info.Version, result.Scanned, result.Skipped, result.Outside, result.Failed, incoming);
        var temp = Path.Combine(Path.GetDirectoryName(file)!, Path.GetRandomFileName());
        var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        try
        {
            using (stream)
            {
                stream.Position = 32;
                JsonSerializer.Serialize(stream, index);
                stream.Position = 32;
                var digest = SHA256.HashData(stream);
                stream.Position = 0;
                stream.Write(digest);
                stream.Flush(true);
            }
            cancellation.ThrowIfCancellationRequested();
            File.Move(temp, file, true);
        }
        catch
        {
            File.Delete(temp);
            throw;
        }
        return index;
    }
}
