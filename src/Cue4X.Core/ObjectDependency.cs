using CUE4Parse.UE4.Assets;
using CUE4Parse.UE4.Objects.UObject;

namespace Cue4X.Core;

internal sealed class ObjectDependency(GameMount mount, ResourceIndex index)
{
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
