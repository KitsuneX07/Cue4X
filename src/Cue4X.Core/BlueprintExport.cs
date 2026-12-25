using System.Text;
using CUE4Parse;
using CUE4Parse.UE4.Assets;
using CUE4Parse.UE4.Objects.UObject;
using CUE4Parse.UE4.Objects.UObject.BlueprintDecompiler;
using CUE4Parse.UE4.Objects.UObject.Editor;

namespace Cue4X.Core;

internal static class BlueprintExport
{
    // The upstream decompiler shares mappings and the current function across packages.
    private static readonly object Gate = new();

    internal static byte[] Encode(IPackage package, ResourceId id)
    {
        lock (Gate)
        {
            var fatal = Globals.FatalObjectSerializationErrors;
            var mappings = BlueprintDecompilerUtils.Mappings;
            var function = BlueprintDecompilerUtils.Function;
            try
            {
                Globals.FatalObjectSerializationErrors = true;
                var slots = Inspection.Describe(package, id, null).Children!;
                var classes = new List<UClass>();
                var metadata = new List<UClassCookedMetaData>();
                for (var i = 0; i < slots.Count; i++)
                {
                    if (slots[i].Type == "ClassCookedMetaData")
                        metadata.Add((UClassCookedMetaData)Inspection.Decode(package, i));
                    else if ((id.Slot == null || id.Slot == i) && slots[i].Type is string name &&
                             ObjectTypeRegistry.GetClass(name)?.IsAssignableTo(typeof(UClass)) == true)
                        classes.Add((UClass)Inspection.Decode(package, i));
                }
                return Join(classes.Select(type => type.DecompileBlueprintToPseudo(
                    MetadataFor(type, metadata))));
            }
            finally
            {
                Globals.FatalObjectSerializationErrors = fatal;
                BlueprintDecompilerUtils.Mappings = mappings;
                BlueprintDecompilerUtils.Function = function;
            }
        }
    }

    internal static UClassCookedMetaData? MetadataFor(UClass type, IEnumerable<UClassCookedMetaData> metadata) =>
        metadata.SingleOrDefault(item => ReferenceEquals(item.Outer?.Object?.Value, type));

    internal static byte[] Join(IEnumerable<string> declarations)
    {
        var parts = declarations.ToArray();
        if (parts.Length == 0) throw new SelectionError("unsupported");
        if (parts.Any(string.IsNullOrWhiteSpace)) throw new SelectionError("decode_failed");
        return Encoding.UTF8.GetBytes("// Blueprint pseudocode\n\n" + string.Join("\n\n", parts) + "\n");
    }
}
