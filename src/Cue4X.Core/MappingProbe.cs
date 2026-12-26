using CUE4Parse;
using CUE4Parse.FileProvider;
using CUE4Parse.FileProvider.Objects;
using CUE4Parse.UE4.Assets;
using CUE4Parse.UE4.Exceptions;
using CUE4Parse.UE4.Objects.UObject;
using CUE4Parse.UE4.VirtualFileSystem;

namespace Cue4X.Core;

public sealed record MappingSample(string Id, string Reason, int Properties = 0);

public sealed record MappingProbe(string Status, int Scanned, bool Truncated, MappingSample[] Samples)
{
    public string Scope => "effective-packages";
    public string BuildCompatibility => "unknown";
    public int Limit => PackageLimit;
    public int Attempted => Samples.Count(sample => sample.Id.StartsWith("obj:", StringComparison.Ordinal));
    public int Succeeded => Samples.Count(sample => sample.Reason == "emptyTableMissingType");
    private const int PackageLimit = 16;

    public static MountInfo Run(LocalProfile profile, MountInfo info, CancellationToken cancellation)
    {
        if (!info.Mappings)
            return info with { MappingProbe = new("notLoaded", 0, false, []) };

        GameMount Isolated() => GameMount.Open(profile with
        {
            Versions = (CUE4Parse.UE4.Versions.VersionContainer)profile.Versions.Clone()
        }, cancellation);

        try
        {
            using var real = Isolated();
            using var control = Isolated();
            if (real.Info.Version != info.Version || control.Info.Version != info.Version)
                return info with { MappingProbe = new("sourceChanged", 0, false, []) };

            // A null provider rejects the package before the property reader runs.
            control.Provider.MappingsForGame!.Types.Clear();
            var index = new ResourceIndex(real);
            var other = new ResourceIndex(control);
            var packages = index.Entries.Where(entry => entry.Id.IsPackage).Take(PackageLimit + 1).ToArray();
            var samples = new List<MappingSample>();
            var previous = Globals.FatalObjectSerializationErrors;
            try
            {
                Globals.FatalObjectSerializationErrors = true;
                foreach (var entry in packages.Take(PackageLimit))
                {
                    cancellation.ThrowIfCancellationRequested();
                    samples.Add(Compare(real, control, other, entry));
                }
            }
            finally
            {
                Globals.FatalObjectSerializationErrors = previous;
            }
            return info with { MappingProbe = new("sampled", samples.Count, packages.Length > PackageLimit, samples.ToArray()) };
        }
        catch (Exception) when (!cancellation.IsCancellationRequested)
        {
            return info with { MappingProbe = new("probeFailed", 0, false, []) };
        }
    }

    private static string? Source(GameFile file) => file is VfsEntry archive ? archive.Vfs.Path : null;

    private static MappingSample Compare(GameMount real, GameMount control, ResourceIndex other, ResourceEntry entry)
    {
        var id = entry.Id.ToString();
        try
        {
            var package = real.Provider.LoadPackage(entry.File);
            if (!package.HasFlags(EPackageFlags.PKG_UnversionedProperties))
                return new(id, "tagged");
            if (package.ExportMapLength == 0)
                return new(id, "noExport");

            var file = other.Resolve(id).File;
            if (Source(entry.File) != Source(file) || entry.File.Size != file.Size)
                return new(id, "sourceChanged");
            var empty = control.Provider.LoadPackage(file);
            if (empty.ExportMapLength != package.ExportMapLength || !empty.HasFlags(EPackageFlags.PKG_UnversionedProperties))
                return new(id, "sourceChanged");

            var target = package.ResolvePackageIndex(new FPackageIndex(package, 1));
            var baseline = empty.ResolvePackageIndex(new FPackageIndex(empty, 1));
            var type = target?.Class?.Name.Text;
            if (type == null || target?.Name.Text != baseline?.Name.Text || baseline?.Class?.Name.Text != type)
                return new(id, "unresolvedExport");

            id = entry.Id.Object(0).ToString();
            // Match the direct export wrapper and the pinned unversioned reader's
            // exact failure. Nested dependency and generic parser failures do not qualify.
            try
            {
                Inspection.Decode(empty, 0);
                return new(id, "noDifferenceObserved");
            }
            catch (ParserException error) when (MissingType(error, type, target!.Name.Text))
            {
                // The empty table reached the class lookup for this export.
            }

            try
            {
                var obj = Inspection.Decode(package, 0);
                if (obj.Class?.Object?.Value is not UScriptClass || !package.Mappings!.Types.ContainsKey(type) ||
                    obj.ExportType != type || obj.Name != target!.Name.Text || obj.Properties.Count == 0)
                    return new(id, "inconclusive");
                return new(id, "emptyTableMissingType", obj.Properties.Count);
            }
            catch (ParserException error) when (MissingType(error, type, target!.Name.Text))
            {
                return new(id, "missingType");
            }
            catch (ParserException error) when (error.Message == Wrapper(type, target!.Name.Text) &&
                error.InnerException is ParserException inner && inner.Message.StartsWith($"{type}: Unknown property with value ", StringComparison.Ordinal))
            {
                return new(id, "unknownPropertyIndex");
            }
        }
        catch (Exception)
        {
            return new(id, "decodeFailed");
        }
    }

    private static string Wrapper(string type, string name) => $"Could not read {type} named {name} correctly";

    private static bool MissingType(ParserException error, string type, string name) =>
        error.Message == Wrapper(type, name) && error.InnerException is ParserException inner &&
        inner.Message.StartsWith($"Missing prop mappings for type {type}\n", StringComparison.Ordinal);
}
