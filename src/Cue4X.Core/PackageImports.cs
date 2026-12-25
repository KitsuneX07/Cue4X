using CUE4Parse.UE4.IO;
using CUE4Parse.UE4.IO.Objects;

namespace Cue4X.Core;

public sealed record PackageImports(IReadOnlyList<ResourceId> Matches, int Scanned, int Skipped)
{
    public static PackageImports Incoming(ResourceIndex index, string value)
    {
        var target = index.Resolve(value);
        if (target.File is not FIoStoreEntry { IsPackageData: true } asset || target.Slot != null)
            throw new SelectionError("unsupported");

        var targetId = asset.ChunkId.AsPackageId();
        var matches = new List<ResourceId>();
        var scanned = 0;
        var skipped = index.Conflicts.Count;
        var eligible = false;
        var readers = new Dictionary<IoStoreReader, Dictionary<FPackageId, FFilePackageStoreEntry>>();
        foreach (var entry in index.Entries)
        {
            if (!entry.Id.IsPackage) continue;
            if (entry.File is not FIoStoreEntry { IsPackageData: true } file)
            {
                skipped++;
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
        return new(matches, scanned, skipped);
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
