using System.Text.Json;
using CUE4Parse;
using CUE4Parse.UE4.Assets;
using CUE4Parse.UE4.Assets.Exports.Engine;
using CUE4Parse.UE4.Assets.Exports.Internationalization;
using CUE4Parse.UE4.Assets.Objects;

namespace Cue4X.Core;

internal static class JsonExport
{
    internal static byte[] Encode(IPackage package, ResourceId id)
    {
        if (package.ExportMapLength == 0) throw new SelectionError("unsupported");
        IEnumerable<int> slots = id.Slot is int selected ? [selected] : Enumerable.Range(0, package.ExportMapLength);
        var document = new { id = id.ToString(), objects = slots.Select(Export) };
        // CUE4Parse otherwise logs a failed deserialize and returns a partially populated object.
        var previous = Globals.FatalObjectSerializationErrors;
        try
        {
            Globals.FatalObjectSerializationErrors = true;
            return JsonSerializer.SerializeToUtf8Bytes(document, new JsonSerializerOptions
            {
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                MaxDepth = 256
            });
        }
        finally
        {
            Globals.FatalObjectSerializationErrors = previous;
        }

        object Export(int slot)
        {
            var obj = Inspection.Decode(package, slot);
            object? table = obj switch
            {
                UDataTable data when data.RowMap != null => new
                {
                    data.RowStructName,
                    rows = data.RowMap.Select(row => new
                    {
                        name = row.Key.Text,
                        properties = Properties(row.Value.Properties)
                    })
                },
                UStringTable strings when strings.StringTable?.KeysToEntries != null => new
                {
                    strings.StringTable.TableNamespace,
                    entries = strings.StringTable.KeysToEntries.Select(pair => new { pair.Key, pair.Value }),
                    metadata = strings.StringTable.KeysToMetaData?.Select(pair => new
                    {
                        pair.Key,
                        values = pair.Value.Select(item => new { key = item.Key.Text, item.Value })
                    })
                },
                UDataTable or UStringTable => throw new SelectionError("decode_failed"),
                _ when obj.ExportType is "DataTable" or "StringTable" => throw new SelectionError("unsupported"),
                _ => null
            };
            return new
            {
                id = id.Object(slot).ToString(),
                slot,
                obj.Name,
                type = obj.ExportType,
                properties = Properties(obj.Properties),
                table
            };
        }

        IReadOnlyList<Inspection> Properties(List<FPropertyTag> tags) =>
            Inspection.Properties("", null, "", tags, id).Children!;
    }
}
