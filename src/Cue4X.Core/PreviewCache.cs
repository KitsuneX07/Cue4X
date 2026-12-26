namespace Cue4X.Core;

internal static class PreviewCache
{
    internal static string Store(string cache, IReadOnlyList<string> roots, byte[] bytes, string extension)
    {
        foreach (var root in roots) AssetExport.CheckDirectory(cache, root);
        Directory.CreateDirectory(cache);
        foreach (var root in roots) AssetExport.CheckDirectory(cache, root);
        using var gate = new Mutex(false, "Cue4X.Preview." + Convert.ToHexString(
            System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(cache.ToUpperInvariant()))));
        try { gate.WaitOne(); }
        catch (AbandonedMutexException) { }
        try
        {
            long remaining = 256L * 1024 * 1024 - bytes.Length;
            var cutoff = DateTime.UtcNow.AddDays(-1);
            foreach (var file in new DirectoryInfo(cache).EnumerateFiles("preview-*")
                         .Where(f => f.Extension is ".png" or ".wav")
                         .OrderByDescending(f => f.LastWriteTimeUtc))
            {
                if (file.Attributes.HasFlag(FileAttributes.ReparsePoint) || file.Name.Length != 44 ||
                    !Guid.TryParseExact(file.Name.AsSpan(8, 32), "N", out _)) continue;
                if (file.LastWriteTimeUtc < cutoff || file.Length > remaining) file.Delete();
                else remaining -= file.Length;
            }
            var path = Path.Combine(cache, $"preview-{Guid.NewGuid():N}{extension}");
            AssetExport.Publish(cache, path, bytes, false);
            return path;
        }
        finally { gate.ReleaseMutex(); }
    }
}
