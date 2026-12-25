using System.Text.Json;
using CUE4Parse.UE4.Assets;
using CUE4Parse.UE4.IO.Objects;

namespace Cue4X.Core;

internal static class PackageMetadata
{
    internal static byte[] Encode(IPackage package, ResourceId id)
    {
        if (package is IoPackage io) return EncodeIo(io, id);
        if (package is not Package legacy) throw new SelectionError("unsupported");
        var summary = legacy.Summary;
        return JsonSerializer.SerializeToUtf8Bytes(new
        {
            id = id.ToString(),
            summary = new
            {
                summary.TotalHeaderSize,
                packageFlags = (uint)summary.PackageFlags,
                summary.NameCount,
                summary.ImportCount,
                summary.ExportCount
            },
            imports = legacy.ImportMap.Select((entry, slot) => new
            {
                index = -1 - slot,
                name = entry.ObjectName.Text,
                classPackage = entry.ClassPackage.Text,
                className = entry.ClassName.Text,
                outerIndex = entry.OuterIndex?.Index
            }),
            exports = legacy.ExportMap.Select((entry, slot) => new
            {
                index = slot + 1,
                slot,
                id = id.Object(slot).ToString(),
                name = entry.ObjectName.Text,
                classIndex = entry.ClassIndex.Index,
                superIndex = entry.SuperIndex.Index,
                templateIndex = entry.TemplateIndex.Index,
                outerIndex = entry.OuterIndex?.Index,
                entry.SerialOffset,
                entry.SerialSize
            })
        }, JsonSerializerOptions.Web);
    }

    private static byte[] EncodeIo(IoPackage package, ResourceId id)
    {
        if (package.OptionalSegmentExportCount > 0) throw new SelectionError("unsupported");
        object Reference(FPackageObjectIndex index)
        {
            // Resolving package imports would load the imported packages.
            string? name = index.IsScriptImport ? package.ResolveObjectIndex(index)?.Name.Text
                : index.IsExport && index.Value < (ulong)package.ExportMap.Length
                    ? package.CreateFNameFromMappedName(package.ExportMap[index.Value].ObjectName).Text
                    : null;
            var import = index.AsPackageImportRef;
            var hashes = package.ImportedPublicExportHashes;
            return new
            {
                kind = index.Type.ToString(),
                raw = index.TypeAndId.ToString("X16"),
                name,
                slot = index.IsExport ? (ulong?)index.Value : null,
                importedPackageIndex = index.IsPackageImport && hashes != null ? (uint?)import.ImportedPackageIndex : null,
                hashIndex = index.IsPackageImport && hashes != null ? (uint?)import.ImportedPublicExportHashIndex : null,
                publicExportHash = index.IsPackageImport && hashes != null && import.ImportedPublicExportHashIndex < hashes.Length
                    ? hashes[import.ImportedPublicExportHashIndex].ToString("X16") : null
            };
        }

        var summary = package.Summary;
        return JsonSerializer.SerializeToUtf8Bytes(new
        {
            id = id.ToString(),
            format = "ioStore",
            summary = new
            {
                summary.TotalHeaderSize,
                packageFlags = (uint)summary.PackageFlags,
                summary.NameCount,
                summary.ImportCount,
                summary.ExportCount
            },
            imports = package.ImportMap.Select((entry, slot) => new { slot, reference = Reference(entry) }),
            exports = package.ExportMap.Select((entry, slot) => new
            {
                slot,
                id = id.Object(slot).ToString(),
                name = package.CreateFNameFromMappedName(entry.ObjectName).Text,
                publicExportHash = package.Provider?.Versions.Game >= CUE4Parse.UE4.Versions.EGame.GAME_UE5_0
                    ? entry.PublicExportHash.ToString("X16") : null,
                globalImport = entry.GlobalImportIndex.IsNull ? null : Reference(entry.GlobalImportIndex),
                @class = Reference(entry.ClassIndex),
                super = Reference(entry.SuperIndex),
                template = Reference(entry.TemplateIndex),
                outer = Reference(entry.OuterIndex),
                entry.CookedSerialOffset,
                entry.CookedSerialSize
            })
        }, JsonSerializerOptions.Web);
    }
}
