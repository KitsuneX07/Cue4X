namespace Cue4X.Core;

public static class UserStorage
{
    public static string LocalRoot => Path.GetFullPath("Cue4X", Environment.GetEnvironmentVariable("LOCALAPPDATA") ??
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
    public static string Install => LocalRoot; // Compatibility with existing callers. This is independent of the executable location.
    public static string ConfigHome => Environment.GetEnvironmentVariable("CUE4X_CONFIG_HOME") ??
        Path.GetDirectoryName(LocalRoot)!;
    public static string Temp => Path.Combine(LocalRoot, "temp");

    public static void CleanExpiredWork()
    {
        var cutoff = DateTime.UtcNow.AddDays(-1);
        foreach (var kind in new[] { "decode", "install" })
        {
            try
            {
                var parent = Path.Combine(Temp, kind);
                if (!Directory.Exists(parent)) continue;
                foreach (var folder in new DirectoryInfo(DirectoryPath(parent)).EnumerateDirectories())
                {
                    if (!Guid.TryParseExact(folder.Name, "N", out _) || folder.LastWriteTimeUtc >= cutoff ||
                        folder.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
                    var marker = Path.Combine(folder.FullName, ".cue4x-temp");
                    if (!File.Exists(marker) || AssetExport.Linked(marker)) continue;
                    try
                    {
                        // A running decoder or installer holds this file until it has finished.
                        using (File.Open(marker, FileMode.Open, FileAccess.Read, FileShare.None)) { }
                        folder.Delete(true);
                    }
                    catch (IOException) { }
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    public static string Data(string home)
    {
        if (!Path.IsPathFullyQualified(home)) throw new InvalidSetting("config");
        return Path.Combine(LocalProfile.Resolve(home, Environment.CurrentDirectory, "config"), "Cue4X");
    }

    public static string DirectoryPath(string path)
    {
        if (!Path.IsPathFullyQualified(path)) throw new IOException("Expected an absolute path.");
        for (var current = new DirectoryInfo(path); current != null; current = current.Parent)
            if (AssetExport.Linked(current.FullName) || File.Exists(current.FullName))
                throw new IOException("Expected an ordinary directory.");
        return path;
    }

    // Named profiles and protected records are both one level below the data root.
    internal static string Sibling(string file, string directory, string name)
    {
        var parent = new FileInfo(file).Directory?.Parent ?? throw new InvalidSetting("config");
        var path = Path.Combine(DirectoryPath(Path.GetFullPath(directory, parent.FullName)), name);
        if (AssetExport.Linked(path)) throw new IOException("Expected a regular file.");
        return path;
    }
}
