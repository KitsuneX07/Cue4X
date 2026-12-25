using CUE4Parse.UE4.Objects.Engine;
using CUE4Parse.UE4.Assets;
using CUE4Parse.UE4.IO;
using CUE4Parse.UE4.IO.Objects;
using CUE4Parse.UE4.Objects.UObject;

namespace Cue4X.Core;

internal sealed class ObjectDependency(GameMount mount, ResourceIndex index)
{
    private readonly Dictionary<IoStoreReader, Dictionary<FPackageId, FFilePackageStoreEntry>> headers = new();
    private readonly Lazy<ILookup<FPackageId, string>> packagesById = new(() =>
        mount.Provider.Files.Values.OfType<FIoStoreEntry>().Where(file => file.IsPackageData)
            .ToLookup(file => file.ChunkId.AsPackageId(), file => file.Path));

    internal (string Id, UWorld World) ResolveWorld(string asset)
    {
        var parts = asset.Split('.');
        if (parts.Length != 2 || !parts[0].StartsWith('/') || parts[1].Length == 0)
            throw new SelectionError("unsupported");
        var resource = new ResourceId(index.Version, mount.Provider.FixPath(parts[0] + ".umap"), true);
        var package = mount.Provider.LoadPackage(index.Resolve(resource.ToString()).File);
        var slots = Enumerable.Range(0, package.ExportMapLength).Where(i =>
        {
            var export = package.ResolvePackageIndex(new FPackageIndex(package, i + 1));
            return export?.Name.Text == parts[1] && export.Outer is null or ResolvedPackageObject;
        }).Take(2).ToArray();
        if (slots.Length != 1) throw new SelectionError(slots.Length == 0 ? "not_found" : "ambiguous_source");
        var world = Inspection.Decode(package, slots[0]) as UWorld
            ?? throw new SelectionError("unsupported");
        return (resource.Object(slots[0]).ToString(), world);
    }

    internal (string Id, IPackage Package, int Slot) ResolveAsset(FPackageIndex pointer, string source)
    {
        if (!pointer.IsImport || pointer.Owner is not IoPackage io) return Resolve(pointer, source);
        var import = io.ImportMap[-pointer.Index - 1];
        if (!import.IsPackageImport || io.ImportedPublicExportHashes is not { } hashes)
            throw new SelectionError("unsupported");
        var reference = import.AsPackageImportRef;
        if (index.Resolve(source).File is not FIoStoreEntry file) throw new SelectionError("unsupported");
        if (!headers.TryGetValue(file.IoStoreReader, out var stores))
            headers.Add(file.IoStoreReader, stores = PackageImports.ReadHeader(file.IoStoreReader));
        if (!stores.TryGetValue(file.ChunkId.AsPackageId(), out var store) ||
            reference.ImportedPackageIndex >= store.ImportedPackages.Length ||
            reference.ImportedPublicExportHashIndex >= hashes.Length)
            throw new SelectionError("not_found");

        var packageId = store.ImportedPackages[reference.ImportedPackageIndex];
        var targets = packagesById.Value[packageId].Distinct(mount.Provider.PathComparer).Take(2).ToArray();
        if (targets.Length == 0) throw new SelectionError("not_found");
        if (targets.Length > 1) throw new SelectionError("ambiguous_source");
        var resource = new ResourceId(index.Version, targets[0], true);
        var target = index.Resolve(resource.ToString()).File;
        if (target is not FIoStoreEntry entry || !entry.ChunkId.AsPackageId().Equals(packageId))
            throw new SelectionError("not_found");
        if (mount.Provider.LoadPackage(target) is not IoPackage package)
            throw new SelectionError("unsupported");
        var hash = hashes[reference.ImportedPublicExportHashIndex];
        if (hash == 0) throw new SelectionError("not_found");
        var slots = Enumerable.Range(0, package.ExportMap.Length)
            .Where(i => package.ExportMap[i].PublicExportHash == hash).Take(2).ToArray();
        if (slots.Length == 0) throw new SelectionError("not_found");
        if (slots.Length > 1) throw new SelectionError("ambiguous_source");
        if (!package.ExportMap[slots[0]].OuterIndex.IsNull) throw new SelectionError("unsupported");
        return (resource.Object(slots[0]).ToString(), package, slots[0]);
    }

    internal (string Id, IPackage Package, int Slot) Resolve(FPackageIndex pointer, string source)
    {
        if (pointer.IsExport && pointer.Owner is { } owner && pointer.Index <= owner.ExportMapLength)
            return (ResourceId.Parse(source).Object(pointer.Index - 1).ToString(), owner, pointer.Index - 1);
        if (!pointer.IsImport || pointer.Owner is not Package legacy) throw new SelectionError("not_found");
        var import = legacy.ImportMap[-pointer.Index - 1];
        if (import.OuterIndex?.IsImport != true) throw new SelectionError("not_found");
        var outer = legacy.ImportMap[-import.OuterIndex.Index - 1];
        if (outer.OuterIndex?.IsNull != true) throw new SelectionError("unsupported");
        var resource = new ResourceId(index.Version, mount.Provider.FixPath(outer.ObjectName.Text), true);
        var file = index.Resolve(resource.ToString()).File;
        var package = mount.Provider.LoadPackage(file);
        if (package is not Package dependency) throw new SelectionError("unsupported");
        var matches = Enumerable.Range(0, package.ExportMapLength)
            .Where(i => dependency.ExportMap[i].OuterIndex?.IsNull == true &&
                dependency.ExportMap[i].ObjectName.Text.Equals(import.ObjectName.Text, StringComparison.OrdinalIgnoreCase))
            .Take(2).ToArray();
        if (matches.Length != 1) throw new SelectionError(matches.Length == 0 ? "not_found" : "ambiguous_source");
        return (resource.Object(matches[0]).ToString(), package, matches[0]);
    }
}
