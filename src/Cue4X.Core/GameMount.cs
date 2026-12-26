using System.Security.Cryptography;
using System.Text.Json;
using CUE4Parse.Encryption.Aes;
using CUE4Parse.FileProvider;
using CUE4Parse.FileProvider.Objects;
using CUE4Parse.MappingsProvider.Usmap;
using CUE4Parse.UE4.IO;
using CUE4Parse.UE4.IO.Objects;
using CUE4Parse.UE4.Objects.Core.Misc;
using CUE4Parse.UE4.Readers;

namespace Cue4X.Core;

public sealed record MountInfo(string Version, int Mounted, int Unavailable, int LooseFiles, bool Mappings)
{
    public MappingProbe? MappingProbe { get; init; }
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

    internal string[] ArchiveNames { get; private set; } = [];
    internal string Scope { get; private set; } = "";

    private GameMount(LocalProfile profile)
    {
        Provider = new DefaultFileProvider(profile.Root, SearchOption.AllDirectories, profile.Versions);
    }

    public static GameMount Open(LocalProfile profile, CancellationToken cancellation = default)
    {
        using var snapshot = Scan(profile, cancellation);
        return Open(snapshot, cancellation);
    }

    internal sealed record Snapshot(LocalProfile Profile, string Scope, byte[]? Mapping, IncrementalHash Hash,
        string Prefix, List<(FileInfo File, string Extension, bool Archive)> Sources) : IDisposable
    {
        public string Token => Convert.ToHexString(Hash.GetCurrentHash());
        public void Dispose() => Hash.Dispose();
    }

    internal static GameMount Open(Snapshot snapshot, CancellationToken cancellation)
    {
        var mount = new GameMount(snapshot.Profile);
        try
        {
            mount.Info = mount.Initialize(snapshot, cancellation);
            return mount;
        }
        catch
        {
            mount.Dispose();
            throw;
        }
    }

    internal static Snapshot Scan(LocalProfile profile, CancellationToken cancellation)
    {
        var root = new DirectoryInfo(profile.Root);
        var versions = profile.Versions;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        void Include(object value) => hash.AppendData(JsonSerializer.SerializeToUtf8Bytes(value));

        Include(new
        {
            versions.Game, versions.Platform,
            options = versions.Options.OrderBy(x => x.Key, StringComparer.Ordinal),
            maps = versions.MapStructTypes.OrderBy(x => x.Key, StringComparer.Ordinal),
            custom = versions.CustomVersions?.Versions.Select(x => new { key = x.Key.ToString(), x.Version })
        });
        var scope = Convert.ToHexString(hash.GetCurrentHash());
        Include(Path.TrimEndingDirectorySeparator(root.FullName));
        Include(typeof(DefaultFileProvider).Assembly.ManifestModule.ModuleVersionId);
        if (profile.KeyCache != null)
            profile = profile with { Cached = AuthorizedCache.Load(profile.KeyCache) };
        var mapping = profile.MappingBytes();
        if (mapping != null)
            Include(SHA256.HashData(mapping));

        var sources = new List<(FileInfo, string, bool)>();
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
            if (!archive && ext is not ("FSB" or "PNG" or "JPG" or "JPEG" or "BMP" or "SVG" or "UCAS" or "TFC" or "UPROJECT") && !GameFile.UeKnownExtensionsSet.Contains(ext))
                continue;

            Include(new { path = Path.GetRelativePath(root.FullName, file.FullName), file.Length, file.LastWriteTimeUtc });
            sources.Add((file, ext, archive));
        }
        return new Snapshot(profile, scope, mapping, hash.Clone(), prefix, sources);
    }

    private MountInfo Initialize(Snapshot snapshot, CancellationToken cancellation)
    {
        Scope = snapshot.Scope;
        ArchiveNames = snapshot.Sources.Where(source => source.Archive || source.Extension == "UCAS")
            .Select(source => source.File.Name).ToArray();
        var profile = snapshot.Profile;
        var root = new DirectoryInfo(profile.Root);
        var hash = snapshot.Hash;
        if (snapshot.Mapping != null)
        {
            var mappings = new LocalMappings(snapshot.Mapping);
            mappings.Reload();
            if (mappings.MappingsForGame == null)
                throw new InvalidDataException();
            Provider.MappingsContainer = mappings;
        }

        var loose = new Dictionary<string, GameFile>(Provider.PathComparer);
        var archives = 0;
        foreach (var (file, ext, archive) in snapshot.Sources)
        {
            cancellation.ThrowIfCancellationRequested();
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
            else if (ext is "FSB" or "PNG" or "JPG" or "JPEG" or "BMP" or "SVG" || GameFile.UeKnownExtensionsSet.Contains(ext))
            {
                var entry = new OsGameFile(root, file, snapshot.Prefix, profile.Versions);
                loose[entry.Path] = entry;
            }
        }
        Provider.Files.AddFiles(loose);
        cancellation.ThrowIfCancellationRequested();
        Provider.Mount();
        if (profile.HasKeys)
        {
            var keys = profile.Keys();
            Provider.SubmitKeys(keys.Select(pair => KeyValuePair.Create(
                new FGuid(pair.Key.ToString("N")), new FAesKey(Convert.FromHexString(pair.Value)))));
        }
        cancellation.ThrowIfCancellationRequested();
        if (Provider.MountedVfs.Count == 0 && !loose.Values.Any(file => file.IsUePackage))
            throw new InvalidDataException();

        foreach (var reader in Provider.MountedVfs.OrderBy(r => r.Path, StringComparer.Ordinal))
            hash.AppendData(JsonSerializer.SerializeToUtf8Bytes(new { reader.Path, reader.MountPoint, reader.ReadOrder, reader.FileCount }));
        var mounted = Provider.MountedVfs.Count;
        // CUE4Parse loads script metadata before skipping readers without a directory index.
        // GlobalData has no source identity, so only credit an unambiguous reader.
        if (Provider.GlobalData != null)
        {
            var globals = Provider.UnloadedVfs.Concat(Provider.MountedVfs).OfType<IoStoreReader>()
                .Where(reader => reader.Name.Equals("global.utoc", StringComparison.OrdinalIgnoreCase) ||
                                 reader.Name.Equals("global_console_win.utoc", StringComparison.OrdinalIgnoreCase))
                .Take(2).ToArray();
            if (globals is [{ HasDirectoryIndex: false, TocResource.ChunkIds: [{ ChunkType: (byte)EIoChunkType5.ScriptObjects }] }])
                mounted++;
        }
        return new MountInfo(Convert.ToHexString(hash.GetHashAndReset()), mounted, archives - mounted,
            loose.Count, Provider.MappingsContainer?.MappingsForGame != null);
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
