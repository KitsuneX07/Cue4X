using System.Security.Cryptography;
using System.Text.Json;
using CUE4Parse.Encryption.Aes;
using CUE4Parse.FileProvider;
using CUE4Parse.FileProvider.Objects;
using CUE4Parse.MappingsProvider.Usmap;
using CUE4Parse.UE4.Objects.Core.Misc;
using CUE4Parse.UE4.Readers;

namespace Cue4X.Core;

public sealed record MountInfo(string Version, int Mounted, int Unavailable, int LooseFiles, bool Mappings)
{
    public bool Partial => Unavailable > 0;
}

public sealed class GameMount : IDisposable
{
    private sealed class LocalMappings(byte[] data) : UsmapTypeMappingsProvider
    {
        public override void Reload() => Load(data);
    }

    internal DefaultFileProvider Provider { get; }
    private readonly List<FArchive> streams = [];
    public MountInfo Info { get; private set; } = null!;

    private GameMount(LocalProfile profile)
    {
        Provider = new DefaultFileProvider(profile.Root, SearchOption.AllDirectories, profile.Versions);
    }

    public static GameMount Open(LocalProfile profile, CancellationToken cancellation = default)
    {
        var mount = new GameMount(profile);
        try
        {
            mount.Info = mount.Initialize(profile, cancellation);
            return mount;
        }
        catch
        {
            mount.Dispose();
            throw;
        }
    }

    private MountInfo Initialize(LocalProfile profile, CancellationToken cancellation)
    {
        var root = new DirectoryInfo(profile.Root);
        var versions = profile.Versions;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        void Include(object value) => hash.AppendData(JsonSerializer.SerializeToUtf8Bytes(value));

        Include(new
        {
            root = Path.TrimEndingDirectorySeparator(root.FullName),
            reader = typeof(DefaultFileProvider).Assembly.ManifestModule.ModuleVersionId,
            versions.Game, versions.Platform,
            options = versions.Options.OrderBy(x => x.Key, StringComparer.Ordinal),
            maps = versions.MapStructTypes.OrderBy(x => x.Key, StringComparer.Ordinal),
            custom = versions.CustomVersions?.Versions.Select(x => new { key = x.Key.ToString(), x.Version })
        });
        if (profile.Mappings != null)
        {
            var mapping = File.ReadAllBytes(profile.Mappings);
            var mappings = new LocalMappings(mapping);
            mappings.Reload();
            if (mappings.MappingsForGame == null)
                throw new InvalidDataException();
            Provider.MappingsContainer = mappings;
            Include(SHA256.HashData(mapping));
        }

        var (loose, archives) = RegisterSources(profile, root, Include, cancellation);
        cancellation.ThrowIfCancellationRequested();
        Provider.Mount();
        if (profile.KeysFile != null)
        {
            var keys = ProfileCheck.ReadKeys(profile.KeysFile);
            Provider.SubmitKeys(keys.Select(pair => KeyValuePair.Create(
                new FGuid(pair.Key.ToString("N")), new FAesKey(Convert.FromHexString(pair.Value)))));
        }
        cancellation.ThrowIfCancellationRequested();
        if (Provider.MountedVfs.Count == 0 && !loose.Values.Any(file => file.IsUePackage))
            throw new InvalidDataException();

        foreach (var reader in Provider.MountedVfs.OrderBy(r => r.Path, StringComparer.Ordinal))
            Include(new { reader.Path, reader.MountPoint, reader.ReadOrder, reader.FileCount });
        var mounted = Provider.MountedVfs.Count;
        return new MountInfo(Convert.ToHexString(hash.GetHashAndReset()), mounted, archives - mounted,
            loose.Count, Provider.MappingsContainer?.MappingsForGame != null);
    }

    private (Dictionary<string, GameFile> Loose, int Archives) RegisterSources(
        LocalProfile profile, DirectoryInfo root, Action<object> include, CancellationToken cancellation)
    {
        var versions = profile.Versions;
        var loose = new Dictionary<string, GameFile>(Provider.PathComparer);
        var archives = 0;
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = false,
            AttributesToSkip = FileAttributes.ReparsePoint
        };
        var files = root.EnumerateFiles("*", options).Select(file =>
        {
            cancellation.ThrowIfCancellationRequested();
            return file;
        }).OrderBy(f => f.FullName, StringComparer.Ordinal);
        var project = root.EnumerateFiles("*.uproject", new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint })
            .OrderBy(f => f.Name, StringComparer.Ordinal).FirstOrDefault();
        var prefix = (project == null ? root.Name : Path.GetFileNameWithoutExtension(project.Name)) + "/";
        foreach (var file in files)
        {
            cancellation.ThrowIfCancellationRequested();
            if (file.FullName == profile.KeysFile || file.FullName == profile.Mappings)
                continue;
            var ext = file.Extension.TrimStart('.').ToUpperInvariant();
            var archive = ext is "PAK" or "UTOC" ||
                (ext == "UPAK" && versions.Game == CUE4Parse.UE4.Versions.EGame.GAME_LordOfMysteries);
            if (!archive && ext is not ("UCAS" or "TFC" or "UPROJECT") && !GameFile.UeKnownExtensionsSet.Contains(ext))
                continue;

            include(new { path = Path.GetRelativePath(root.FullName, file.FullName), file.Length, file.LastWriteTimeUtc });
            if (archive)
            {
                archives++;
                // Registration can fail before the provider takes ownership of the archive.
                try
                {
                    Provider.RegisterRandomAccessVfs(OpenStream(file.FullName), (FArchive?)null, OpenStream);
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            else if (ext == "TFC")
                Provider.RegisterTextureCache(file);
            else if (GameFile.UeKnownExtensionsSet.Contains(ext))
            {
                var entry = new OsGameFile(root, file, prefix, versions);
                loose[entry.Path] = entry;
            }
        }
        Provider.Files.AddFiles(loose);
        return (loose, archives);
    }

    private FArchive OpenStream(string path)
    {
        var stream = new FRandomAccessFileStreamArchive(path, Provider.Versions);
        streams.Add(stream);
        return stream;
    }

    public void Dispose()
    {
        try
        {
            Provider.Dispose();
        }
        finally
        {
            foreach (var stream in streams)
                stream.Dispose();
        }
    }
}
