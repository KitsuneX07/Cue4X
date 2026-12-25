using System.Text.Json;
using CUE4Parse.UE4.Assets;

namespace Cue4X.Core;

internal static class PackageMetadata
{
    internal static byte[] Encode(IPackage package, ResourceId id)
    {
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
}
