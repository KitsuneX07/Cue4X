using System.Buffers.Binary;
using System.IO.Compression;
using System.IO.Enumeration;
using System.Security.Cryptography;
using System.Text.Json;
using CUE4Parse.Encryption.Aes;
using CUE4Parse.FileProvider;
using CUE4Parse.FileProvider.Objects;
using CUE4Parse.MappingsProvider.Usmap;
using CUE4Parse.UE4.VirtualFileSystem;
using CUE4Parse.UE4.IO;
using CUE4Parse.UE4.IO.Objects;
using CUE4Parse.UE4.Objects.Core.Misc;
using CUE4Parse.UE4.Readers;

namespace Cue4X.Core;

public sealed record SourceIssue(string Root, string Path, string Stage, string Reason);
public sealed record KeyCoverage(int Required, int Matched)
{
    public int Missing => Required - Matched;
}
public sealed record SourcePage(bool Usable, Dictionary<string, int> Reasons, SourceIssue[] Items, KeyCoverage Keys);

public sealed record MountInfo(string Version, int Mounted, int Unavailable, int LooseFiles, bool Mappings)
{
    public SourcePage? Explanation { get; init; }
    public string[] ExcludeDirectories { get; init; } = [];
    public int Excluded { get; init; }
    public int Ignored { get; init; }
    public string[] UnavailableRoots { get; init; } = [];
    public bool GlobalConflict => GlobalSources.Length > 1;
    public string[] GlobalSources { get; init; } = [];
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
    internal bool Usable { get; private set; }
    private readonly List<SourceIssue> issues = [];
    private KeyCoverage keyCoverage = new(0, 0);

    internal MountInfo Explain(int start, int count) => Info with
    {
        Explanation = new(Usable, issues.CountBy(issue => issue.Reason).ToDictionary(),
            issues.Skip(start).Take(count).ToArray(), keyCoverage)
    };

    internal List<SourceConflict> Conflicts { get; } = [];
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

    internal sealed record Snapshot(LocalProfile Profile, string Scope, byte[]? Mapping, Dictionary<Guid, string>? Keys, IncrementalHash Hash,
        string[] Missing, int Excluded, List<(FileInfo File, string Extension, bool Archive, DirectoryInfo Root, string Prefix, int Number)> Sources) : IDisposable
    {
        public string Token => Convert.ToHexString(Hash.GetCurrentHash());
        public void Dispose() => Hash.Dispose();
    }

    internal static GameMount Open(Snapshot snapshot, CancellationToken cancellation, bool explain = false)
    {
        var mount = new GameMount(snapshot.Profile);
        try
        {
            mount.Info = mount.Initialize(snapshot, cancellation);
            if (!mount.Usable && !explain) throw new InvalidDataException();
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
        if (profile.Roots.Count > 1) Include(profile.Roots);
        if (profile.ExcludeDirectories.Length > 0) Include(new { profile.ExcludeDirectories });
        var scope = Convert.ToHexString(hash.GetCurrentHash());
        Include(Path.TrimEndingDirectorySeparator(profile.Root));
        if (profile.Game == "GAME_CrystalOfAtlan") Include(profile.IndexHome);
        Include(typeof(DefaultFileProvider).Assembly.ManifestModule.ModuleVersionId);
        if (profile.KeyCache != null)
            profile = profile with { Cached = AuthorizedCache.Load(profile.KeyCache) };
        var mapping = profile.MappingBytes();
        if (mapping != null)
            Include(SHA256.HashData(mapping));

        var sources = new List<(FileInfo, string, bool, DirectoryInfo, string, int)>();
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = false,
            AttributesToSkip = FileAttributes.ReparsePoint
        };
        var missing = new List<string>();
        var seen = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        var rules = profile.ExcludeDirectories.ToHashSet(seen.Comparer);
        var excluded = new HashSet<string>(seen.Comparer);
        foreach (var (number, path) in profile.Roots.Index())
        {
            var root = new DirectoryInfo(path);
            var start = sources.Count;
            if (profile.Roots.Count > 1) Include(number);
            try
            {
                var files = new FileSystemEnumerable<FileInfo>(root.FullName,
                    (ref FileSystemEntry entry) => (FileInfo)entry.ToFileSystemInfo(), options)
                {
                    ShouldIncludePredicate = (ref FileSystemEntry entry) =>
                    {
                        cancellation.ThrowIfCancellationRequested();
                        return !entry.IsDirectory;
                    },
                    ShouldRecursePredicate = (ref FileSystemEntry entry) =>
                    {
                        if (rules.Count == 0) return true;
                        var directory = entry.ToFullPath();
                        var relative = Path.GetRelativePath(root.FullName, directory).Replace(Path.DirectorySeparatorChar, '/');
                        if (!rules.Contains(relative)) return true;
                        excluded.Add(directory);
                        return false;
                    }
                };
                var project = root.EnumerateFiles("*.uproject", new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint })
                    .OrderBy(f => f.Name, StringComparer.Ordinal).FirstOrDefault();
                var prefix = (project == null ? root.Name : Path.GetFileNameWithoutExtension(project.Name)) + "/";
                var ordered = files.OrderBy(f => f.FullName, StringComparer.Ordinal).ToArray();
                foreach (var file in ordered)
                {
                    cancellation.ThrowIfCancellationRequested();
                    if (!seen.Add(file.FullName) || file.FullName == profile.KeysFile || file.FullName == profile.Mappings)
                        continue;
                    var ext = file.Extension.TrimStart('.').ToUpperInvariant();
                    var archive = ext is "PAK" or "UTOC" ||
                        (ext == "UPAK" && versions.Game == CUE4Parse.UE4.Versions.EGame.GAME_LordOfMysteries);
                    if (!archive && ext is not ("FSB" or "PNG" or "JPG" or "JPEG" or "BMP" or "SVG" or "UCAS" or "TFC" or "UPROJECT") && !GameFile.UeKnownExtensionsSet.Contains(ext) && !DatabaseInspection.Supports(file.Name))
                        continue;

                    Include(new { path = Path.GetRelativePath(root.FullName, file.FullName), file.Length, file.LastWriteTimeUtc });
                    sources.Add((file, ext, archive, root, prefix, number));
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                foreach (var source in sources.Skip(start)) seen.Remove(source.Item1.FullName);
                sources.RemoveRange(start, sources.Count - start);
                missing.Add($"root{number + 1}");
                Include("unavailable");
            }
        }
        if (rules.Count > 0) Include(excluded.Count);
        return new Snapshot(profile, scope, mapping, profile.HasKeys ? profile.Keys() : null, hash.Clone(), missing.ToArray(), excluded.Count, sources);
    }

    private MountInfo Initialize(Snapshot snapshot, CancellationToken cancellation)
    {
        Scope = snapshot.Scope;
        ArchiveNames = snapshot.Sources.Where(source => source.Archive || source.Extension == "UCAS")
            .Select(source => source.File.Name).ToArray();
        var profile = snapshot.Profile;

        var hash = snapshot.Hash;
        if (snapshot.Mapping != null)
        {
            var mappings = new LocalMappings(snapshot.Mapping);
            mappings.Reload();
            if (mappings.MappingsForGame == null)
                throw new InvalidDataException();
            Provider.MappingsContainer = mappings;
        }

        var loose = new List<GameFile>();
        var multi = profile.Roots.Count > 1;
        var candidates = snapshot.Sources.Where(source => source.Archive &&
            (source.File.Name.Equals("global.utoc", StringComparison.OrdinalIgnoreCase) ||
             source.File.Name.Equals("global_console_win.utoc", StringComparison.OrdinalIgnoreCase))).ToArray();
        var globalConflict = multi && candidates.Length > 1;
        var textureCaches = snapshot.Sources.Where(source => source.Extension == "TFC")
            .GroupBy(source => Path.GetFileNameWithoutExtension(source.File.Name), Provider.PathComparer)
            .ToDictionary(group => group.Key, group => group.Count(), Provider.PathComparer);
        foreach (var missing in snapshot.Missing)
            issues.Add(new(missing, ".", "scan", "access_failed"));
        var registered = new List<(FArchive Stream, SourceIssue Source)>();
        foreach (var (file, ext, archive, root, prefix, number) in snapshot.Sources)
        {
            cancellation.ThrowIfCancellationRequested();
            SourceIssue Issue(string stage, string reason) => new($"root{number + 1}",
                Path.GetRelativePath(root.FullName, file.FullName).Replace('\\', '/'), stage, reason);
            if (archive)
            {
                // The upstream provider retains the first global reader. Do not register
                // dependent containers against an arbitrary script table.
                if (globalConflict && ext == "UTOC")
                {
                    issues.Add(Issue("register", "global_conflict"));
                    continue;
                }
                // Registration can fail before the provider takes ownership of the archive.
                try
                {
                    var stream = profile.Game == "GAME_CrystalOfAtlan" && ext == "PAK"
                        ? OpenIndexedPak(profile, file) : OpenStream(file.FullName);
                    // The provider swallows reader construction errors. Capture companion
                    // failures at the point where the reader actually requests the file.
                    var source = Issue("register", "unknown");
                    Provider.RegisterRandomAccessVfs(stream, (FArchive?)null, path =>
                    {
                        try { return OpenStream(path); }
                        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                        {
                            source = source with { Stage = "companion", Reason = error is FileNotFoundException or DirectoryNotFoundException
                                ? "missing_companion" : "access_failed" };
                            throw;
                        }
                    });
                    registered.Add((stream, source));
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    issues.Add(Issue("open", "access_failed"));
                }
            }
            else if (ext == "TFC")
            {
                if (multi && textureCaches[Path.GetFileNameWithoutExtension(file.Name)] > 1)
                    issues.Add(Issue("register", "cache_conflict"));
                else
                    Provider.RegisterTextureCache(file);
            }
            else if (ext is "FSB" or "PNG" or "JPG" or "JPEG" or "BMP" or "SVG" || GameFile.UeKnownExtensionsSet.Contains(ext) || DatabaseInspection.Supports(file.Name))
            {
                var entry = new OsGameFile(root, file, prefix, profile.Versions);
                loose.Add(entry);
            }
        }
        if (!multi)
        {
            var files = new Dictionary<string, GameFile>(Provider.PathComparer);
            foreach (var entry in loose) files[entry.Path] = entry;
            Provider.Files.AddFiles(files);
            loose = files.Values.ToList();
        }
        cancellation.ThrowIfCancellationRequested();
        Provider.Mount();
        if (snapshot.Keys is { } keys)
        {
            Provider.SubmitKeys(keys.Select(pair => KeyValuePair.Create(
                new FGuid(pair.Key.ToString("N")), new FAesKey(Convert.FromHexString(pair.Value)))));
        }
        cancellation.ThrowIfCancellationRequested();
        Usable = Provider.MountedVfs.Count > 0 || loose.Any(file => file.IsUePackage);

        if (multi) ResolveSources(snapshot, loose);
        foreach (var reader in Provider.MountedVfs.OrderBy(r => r.Path, StringComparer.Ordinal))
            hash.AppendData(JsonSerializer.SerializeToUtf8Bytes(new { reader.Path, reader.MountPoint, reader.ReadOrder, reader.FileCount }));
        var mounted = Provider.MountedVfs.Select(reader => reader.Path).ToHashSet(StringComparer.Ordinal);
        // CUE4Parse loads script metadata before skipping readers without a directory index.
        // GlobalData has no source identity, so only credit an unambiguous reader.
        if (Provider.GlobalData != null)
        {
            var globals = Provider.UnloadedVfs.Concat(Provider.MountedVfs).OfType<IoStoreReader>()
                .Where(reader => reader.Name.Equals("global.utoc", StringComparison.OrdinalIgnoreCase) ||
                                 reader.Name.Equals("global_console_win.utoc", StringComparison.OrdinalIgnoreCase))
                .Take(2).ToArray();
            if (globals is [{ HasDirectoryIndex: false, TocResource.ChunkIds: [{ ChunkType: (byte)EIoChunkType5.ScriptObjects }] }])
                mounted.Add(globals[0].Path);
        }
        var unloaded = Provider.UnloadedVfs.ToDictionary(reader => reader.Path, StringComparer.Ordinal);
        var required = Provider.MountedVfs.Concat(Provider.UnloadedVfs)
            .Where(reader => reader.IsEncrypted && reader.CustomEncryption == null).ToArray();
        bool Matched(IAesVfsReader reader) =>
            snapshot.Keys?.ContainsKey(Guid.Parse(reader.EncryptionKeyGuid.ToString())) == true;
        keyCoverage = new(required.Length, required.Count(Matched));
        var ignored = 0;
        foreach (var (stream, source) in registered)
        {
            if (mounted.Contains(stream.Name)) continue;
            if (!unloaded.TryGetValue(stream.Name, out var reader))
            {
                if (source.Reason == "unknown" && IsZip(stream)) ignored++;
                else issues.Add(source);
                continue;
            }
            var missingKey = reader.IsEncrypted && reader.CustomEncryption == null && !Matched(reader);
            issues.Add(source with { Stage = "mount", Reason = missingKey ? "missing_key" :
                !reader.HasDirectoryIndex ? "unsupported" : "unknown" });
        }
        return new MountInfo(Convert.ToHexString(hash.GetHashAndReset()), mounted.Count, issues.Count,
            loose.Count, Provider.MappingsContainer?.MappingsForGame != null)
        {
            ExcludeDirectories = profile.ExcludeDirectories, Excluded = snapshot.Excluded,
            Ignored = ignored, UnavailableRoots = snapshot.Missing,
            GlobalSources = globalConflict ? candidates.Select(source => $"root{source.Number + 1}/{source.File.Name}").ToArray() : []
        };
    }

    // Probe only unregistered sources. Bound directory parsing and never inflate entries.
    private static bool IsZip(FArchive stream)
    {
        try
        {
            if (stream.Length < 22) return false;
            Span<byte> footer = stackalloc byte[22];
            stream.Position = 0;
            stream.ReadExactly(footer[..4]);
            if (!footer[..4].SequenceEqual("PK\x03\x04"u8)) return false;
            stream.Position = stream.Length - footer.Length;
            stream.ReadExactly(footer);
            if (!footer[..4].SequenceEqual("PK\x05\x06"u8)) return false;
            var count = BinaryPrimitives.ReadUInt16LittleEndian(footer[10..]);
            var size = BinaryPrimitives.ReadUInt32LittleEndian(footer[12..]);
            var offset = BinaryPrimitives.ReadUInt32LittleEndian(footer[16..]);
            if (count is 0 or > 4096 || size > 1024 * 1024 || (long)offset + size != stream.Length - footer.Length)
                return false;
            using var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
            return zip.Entries.Count == count;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or NotSupportedException)
        {
            return false;
        }
    }

    private void ResolveSources(Snapshot snapshot, List<GameFile> loose)
    {
        var labels = snapshot.Sources.ToDictionary(source => source.File.FullName,
            source => $"root{source.Number + 1}/{Path.GetRelativePath(source.Root.FullName, source.File.FullName).Replace('\\', '/')}",
            StringComparer.Ordinal);
        string Label(GameFile file) => file switch
        {
            VfsEntry entry => labels.GetValueOrDefault(entry.Vfs.Path, entry.Vfs.Name),
            OsGameFile entry => labels[entry.ActualFile.FullName],
            _ => file.Path
        };

        var files = new Dictionary<string, GameFile>(Provider.PathComparer);
        var ties = new Dictionary<string, string[]>(Provider.PathComparer);
        var all = Provider.MountedVfs.SelectMany(reader => reader.Files.Values).Concat(loose).Distinct().ToArray();
        foreach (var group in all.GroupBy(file => file.Path, Provider.PathComparer))
        {
            var order = group.Max(ResourceIndex.Order);
            var top = group.Where(file => ResourceIndex.Order(file) == order).ToArray();
            if (top.Length == 1)
                files.Add(top[0].Path, top[0]);
            else
                ties.Add(top.Select(file => file.Path).Min(StringComparer.Ordinal)!, top.Select(Label).Order(StringComparer.Ordinal).ToArray());
        }

        string[] extensions = [".uexp", ".ubulk", ".uptnl"];
        foreach (var file in files.Values.Where(file => file.IsUePackage))
        {
            foreach (var extension in extensions)
            {
                var path = file.PathWithoutExtension + extension;
                if (!ties.TryGetValue(path, out var sources)) continue;
                if (extension != ".uptnl" && file is VfsEntry entry && entry.Vfs.Files.ContainsKey(path)) continue;
                ties[file.Path] = sources;
                break;
            }
        }
        // Reject all aliases of a disputed package ID, including older paths.
        var packages = all.OfType<FIoStoreEntry>().Where(file => file.IsPackageData)
            .GroupBy(file => (Id: file.ChunkId.AsPackageId(), file.IsOptionalPackage));
        foreach (var group in packages)
        {
            var highest = group.Max(ResourceIndex.Order);
            var winners = group.Where(file => ResourceIndex.Order(file) == highest).ToArray();
            if (winners.Length == 1 && !ties.ContainsKey(winners[0].Path)) continue;
            var sources = ties.GetValueOrDefault(winners[0].Path) ?? winners.Select(Label).Order(StringComparer.Ordinal).ToArray();
            foreach (var file in group)
                ties[file.Path] = sources;
        }
        foreach (var (path, sources) in ties)
        {
            files.Remove(path);
            if (!GameFile.UePackagePayloadExtensionsSet.Contains(Path.GetExtension(path).TrimStart('.')))
                Conflicts.Add(new SourceConflict(path, sources));
        }
        var optional = files.Values.OfType<FIoStoreEntry>().Where(file => file.IsPackageData && file.IsOptionalPackage)
            .GroupBy(file => file.ChunkId.AsPackageId())
            .ToDictionary(group => group.Key, group => (GameFile)group.MaxBy(ResourceIndex.Order)!);
        var main = files.Values.OfType<FIoStoreEntry>().Where(file => file.IsPackageData && !file.IsOptionalPackage)
            .GroupBy(file => file.ChunkId.AsPackageId())
            .ToDictionary(group => group.Key, group => (GameFile)group.MaxBy(ResourceIndex.Order)!);
        Provider.Files.Clear();
        Provider.Files.AddFiles(files, 0, main, optional);
    }

    // This upstream reader writes ../GeneratedIndex/<stem>.txt relative to the archive name.
    // Give it a cache-relative name while retaining a read-only handle to the real archive.
    private FArchive OpenIndexedPak(LocalProfile profile, FileInfo file)
    {
        var id = Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(file.FullName)));
        var root = Path.Combine(UserStorage.Data(profile.IndexHome), "cache", "indexes", id);
        var generated = Path.Combine(root, "GeneratedIndex");
        profile.CheckDestination(generated);
        if (AssetExport.Linked(Path.Combine(generated, Path.ChangeExtension(file.Name, ".txt"))))
            throw new IOException();
        var stream = new IndexedPak(file.FullName, Path.Combine(root, "Paks", file.Name), profile);
        streams.Add(stream);
        return stream;
    }

    private sealed class IndexedPak(string source, string name, LocalProfile profile)
        : FRandomAccessFileStreamArchive(name, File.OpenHandle(source, FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete, FileOptions.Asynchronous), profile.Versions)
    {
        public override object Clone() => new IndexedPak(source, Name, profile) { Position = Position };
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
