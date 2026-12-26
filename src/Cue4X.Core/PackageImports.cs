using CUE4Parse.FileProvider;
using CUE4Parse.UE4.Objects.UObject;
using CUE4Parse.UE4.Pak.Objects;
using CUE4Parse.UE4.Readers;
using CUE4Parse.UE4.Versions;
using CUE4Parse.UE4.IO;
using CUE4Parse.UE4.IO.Objects;

namespace Cue4X.Core;

public sealed record PackageImports(IReadOnlyList<ResourceId> Matches, int Scanned, int Skipped, string Scope, int Outside, int Failed, string Source = "live")
{
    public static PackageImports Incoming(ResourceIndex index, string value, GameMount mount, CancellationToken cancellation, string? cache = null)
    {
        var target = index.Resolve(value);
        if (target.File is FPakEntry && target.Slot == null)
        {
            var saved = cache == null ? null : PakIndex.Load(cache, mount.Info.Version);
            if (saved != null)
                return saved.Lookup(target.File.Path, mount.Provider.PathComparer, cancellation);
            return ScanPak(index, target.File.Path, mount.Provider, cancellation, null);
        }
        if (target.File is not FIoStoreEntry { IsPackageData: true } asset || target.Slot != null)
            throw new SelectionError("unsupported");

        var targetId = asset.ChunkId.AsPackageId();
        var matches = new List<ResourceId>();
        var scanned = 0;
        var skipped = index.Conflicts.Count;
        var eligible = false;
        var outside = 0;
        var readers = new Dictionary<IoStoreReader, Dictionary<FPackageId, FFilePackageStoreEntry>>();
        foreach (var entry in index.Entries)
        {
            cancellation.ThrowIfCancellationRequested();
            if (!entry.Id.IsPackage) continue;
            if (entry.File is not FIoStoreEntry { IsPackageData: true } file)
            {
                skipped++;
                outside++;
                continue;
            }

            var reader = file.IoStoreReader;
            if (!readers.TryGetValue(reader, out var stores))
                readers.Add(reader, stores = ReadHeader(reader));
            var id = file.ChunkId.AsPackageId();
            if (!reader.PackageIdIndex.TryGetValue(id, out var source) || source != file ||
                !stores.TryGetValue(id, out var store))
            {
                skipped++;
                continue;
            }
            if (id.Equals(targetId) && file != asset) throw new SelectionError("ambiguous_source");
            if (file == asset) eligible = true;
            scanned++;
            if (store.ImportedPackages.Contains(targetId)) matches.Add(entry.Id);
        }
        if (!eligible) throw new SelectionError("unsupported");
        return new(matches, scanned, skipped, "iostore-imports", outside, skipped - outside - index.Conflicts.Count);
    }

    internal static PackageImports ScanPak(ResourceIndex index, string? target, IFileProvider provider,
        CancellationToken cancellation, Dictionary<string, List<string>>? incoming)
    {
        string Resolve(string name, string extension)
        {
            var split = name.IndexOf('/', 1);
            if (split < 0) return "";
            var root = name[1..split];
            return provider.PathComparer.Equals(root, "Game")
                ? provider.ProjectName + "/Content" + name[split..] + extension
                : provider.PathComparer.Equals(root, "Engine")
                    ? "Engine/Content" + name[split..] + extension
                    : provider.FixPath(name + extension);
        }

        var targets = target == null
            ? index.Entries.Where(e => e.Id.IsPackage && e.File is FPakEntry).Select(e => e.Id.Path).ToHashSet(provider.PathComparer)
            : new HashSet<string>(provider.PathComparer) { target };
        var extensions = targets.Select(path => Path.GetExtension(path)).Distinct().ToArray();
        var matches = new List<ResourceId>();
        var scanned = 0;
        var outside = 0;
        var failed = 0;
        foreach (var entry in index.Entries)
        {
            cancellation.ThrowIfCancellationRequested();
            if (!entry.Id.IsPackage) continue;
            if (entry.File is not FPakEntry file)
            {
                outside++;
                continue;
            }
            try
            {
                var paths = new HashSet<string>(provider.PathComparer);
                foreach (var name in ReadPakImports(file, cancellation))
                    foreach (var extension in extensions)
                    {
                        var path = Resolve(name, extension);
                        if (targets.Contains(path)) paths.Add(path);
                    }
                if (target != null && paths.Contains(target)) matches.Add(entry.Id);
                if (incoming != null)
                {
                    foreach (var path in paths)
                    {
                        if (!incoming.TryGetValue(path, out var sources)) incoming.Add(path, sources = []);
                        sources.Add(entry.Id.ToString());
                    }
                }
                scanned++;
            }
            catch (Exception error) when (error is not OperationCanceledException and not OutOfMemoryException)
            {
                failed++;
            }
        }
        return new(matches, scanned, index.Conflicts.Count + outside + failed, "pak-imports", outside, failed);
    }

    internal static HashSet<string> ReadPakImports(FPakEntry file, CancellationToken cancellation)
    {
        // Pak extraction can materialize the whole entry, even for a header-only query.
        if (file.Size is < 48 or > 64 * 1024 * 1024) throw new InvalidDataException();
        using var data = new MemoryStream(file.Read(), writable: false);
        using var source = new FStreamArchive(file.Path, data, (VersionContainer)file.Vfs.Versions.Clone());
        var summary = new FPackageFileSummary(source);
        var end = summary.TotalHeaderSize;
        if (source.Game < EGame.GAME_UE4_0 || !summary.PackageFlags.HasFlag(EPackageFlags.PKG_Cooked) ||
            end < source.Position || end > source.Length ||
            !summary.PackageFlags.HasFlag(EPackageFlags.PKG_FilterEditorOnly) ||
            summary.NameCount is < 1 or > 1000000 || summary.ImportCount is < 0 or > 1000000 ||
            summary.NameOffset < source.Position || summary.NameOffset > end - 5L * summary.NameCount ||
            summary.ImportCount > 0 && (summary.ImportOffset < source.Position || summary.ImportOffset > end - 28L * summary.ImportCount))
            throw new InvalidDataException();

        var names = new FNameEntrySerialized[summary.NameCount];
        source.Position = summary.NameOffset;
        for (var i = 0; i < names.Length; i++)
        {
            cancellation.ThrowIfCancellationRequested();
            names[i] = new FNameEntrySerialized(source);
            if (source.Position > end) throw new InvalidDataException();
        }

        var packages = new HashSet<string>(StringComparer.Ordinal);
        FName Name()
        {
            var index = source.Read<int>();
            var number = source.Read<int>();
            if ((uint)index >= names.Length || number < 0) throw new InvalidDataException();
            return new FName(names[index], index, number);
        }

        // FAssetArchive without a package owner assumes editor data is present.
        // Read the filtered FObjectImport layout directly to avoid loading exports.
        source.Position = summary.ImportOffset;
        for (var i = 0; i < summary.ImportCount; i++)
        {
            cancellation.ThrowIfCancellationRequested();
            var classPackage = Name();
            var className = Name();
            var outer = source.Read<int>();
            var name = Name();
            if (source.Game >= EGame.GAME_UE5_8) Name();
            if (source.Game == EGame.GAME_RacingMaster) source.Position++;
            if (source.Ver >= EUnrealEngineObjectUE5Version.OPTIONAL_RESOURCES) source.ReadBoolean();
            if (source.Position > end || outer < -summary.ImportCount || outer > summary.ExportCount)
                throw new InvalidDataException();
            if (outer == 0 && className.Text == "Package" && classPackage.Text == "/Script/CoreUObject" &&
                name.Text.StartsWith('/')) packages.Add(name.Text);
        }
        return packages;
    }

    internal static Dictionary<FPackageId, FFilePackageStoreEntry> ReadHeader(IoStoreReader reader)
    {
        try
        {
            var header = reader.ContainerHeader;
            if (header == null || header.PackageIds.Length != header.StoreEntries.Length) return [];
            return header.PackageIds.Zip(header.StoreEntries).ToDictionary(pair => pair.First, pair => pair.Second);
        }
        catch (Exception)
        {
            // A lazy header may fail independently of the directory index.
            return [];
        }
    }
}
