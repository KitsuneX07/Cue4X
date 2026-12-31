using System.Text;
using CUE4Parse.UE4;
using CUE4Parse.UE4.Objects.Core.Math;
using CUE4Parse.UE4.Objects.Core.Misc;
using CUE4Parse.UE4.Assets.Exports.Engine;
using CUE4Parse.UE4.Assets.Exports.Internationalization;
using CUE4Parse.FileProvider;
using CUE4Parse.UE4.Assets;
using CUE4Parse.UE4.Assets.Objects;
using CUE4Parse.UE4.Assets.Objects.Properties;
using CUE4Parse.UE4.Objects.UObject;

namespace Cue4X.Core;

public sealed record ExportSlot(ResourceId Id);

public sealed record Inspection(string At, string? Name, string? Type, object? Value,
    IReadOnlyList<Inspection>? Children = null)
{
    internal bool NumericDisplay { get; init; }
    public string[]? AudioFormats { get; init; }

    public sealed class Batch
    {
        internal WwiseLookup? Lookup { get; set; }
        internal WwiseBank? Owner { get; set; }
    }

    public static Inspection Open(GameMount mount, ResourceIndex index, ResourceId id, Func<byte[], string>? decodeLua = null, bool crossBank = false, int? entry = null, Batch? batch = null)
    {
        if (!id.IsPackage)
        {
            var file = index.Resolve(id.ToString()).File;
            if (file.Extension.ToLowerInvariant() is "bnk" or "pck")
                return new WwiseBank(file, index, crossBank, batch).Page();
            if (file.Extension.ToLowerInvariant() is "bank" or "fsb" or "awb" or "acb") return MediaBank.Open(file, index, inspect: true).Page();
            return Standalone.Open(file, decodeLua);
        }
        IPackage? loaded = null;
        var target = id.Slot.HasValue
            ? index.ResolveObject(id.ToString(), file => (loaded = mount.Provider.LoadPackage(file)).ExportMapLength)
            : index.Resolve(id.ToString());
        var package = loaded ?? mount.Provider.LoadPackage(target.File);
        return Describe(package, id, target.Slot, entry);
    }

    public static Inspection Describe(IPackage package, ResourceId id, int? selected, int? entry = null)
    {
        if (selected is not int slot)
            return new("", null, "package", null, new ChildrenList(package.ExportMapLength, i =>
            {
                var identity = new ExportSlot(id.Object(i));
                if (package is Package legacy)
                {
                    var entry = legacy.ExportMap[i];
                    var classIndex = entry.ClassIndex.Index;
                    var type = classIndex switch
                    {
                        > 0 when classIndex <= legacy.ExportMap.Length => legacy.ExportMap[classIndex - 1].ObjectName.Text,
                        < 0 when classIndex >= -legacy.ImportMap.Length => legacy.ImportMap[-classIndex - 1].ObjectName.Text,
                        _ => null
                    };
                    return new("", entry.ObjectName.Text, type, identity);
                }
                var export = package.ResolvePackageIndex(new FPackageIndex(package, i + 1));
                return new("", export?.Name.Text, export?.Class?.Name.Text, identity);
            }));
        var obj = Decode(package, slot);
        if (entry is int ordinal)
        {
            if (obj is UStringTable strings && strings.StringTable?.KeysToEntries is { } entries)
            {
                if (ordinal >= entries.Count) throw new SelectionError("not_found");
                var pair = entries.ElementAt(ordinal);
                return new("", null, "entry", null,
                    [new("/0", "key", "string", pair.Key), new("/1", "value", "string", pair.Value)]);
            }
            if (obj is UDataTable data && data.RowMap is { } rows)
            {
                if (ordinal >= rows.Count) throw new SelectionError("not_found");
                var row = rows.ElementAt(ordinal);
                return Properties("", row.Key.Text, "row", row.Value.Properties, id);
            }
            throw new SelectionError("unsupported");
        }
        var description = Properties("", obj.Name, obj.ExportType, obj.Properties, id);
        if (obj is CUE4Parse.UE4.Assets.Exports.Sound.USoundWave { bStreaming: false } wave &&
            wave.CompressedFormatData?.Formats is { Count: > 1 } formats)
            return description with { AudioFormats = formats.Keys.Select(key => key.Text).Order(StringComparer.Ordinal).ToArray() };
        return description;
    }

    public static IPackage Load(GameMount mount, Selection target) => mount.Provider.LoadPackage(target.File);

    public static List<FPropertyTag> Tags(IPackage package, int slot) => Decode(package, slot).Properties;

    public static CUE4Parse.UE4.Assets.Exports.UObject Decode(IPackage package, int slot)
    {
        if (package.HasFlags(EPackageFlags.PKG_UnversionedProperties) && package.Mappings == null)
            throw new SelectionError("mapping_required");
        return package.GetExport(slot) ?? throw new SelectionError("decode_failed");
    }

    internal sealed class ChildrenList(int count, Func<int, Inspection> read) : IReadOnlyList<Inspection>
    {
        public int Count => count;
        public Inspection this[int index] => read(index);
        public IEnumerator<Inspection> GetEnumerator() => Enumerable.Range(0, count).Select(read).GetEnumerator();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    public static Inspection Properties(string at, string? name, string type, List<FPropertyTag> tags,
        ResourceId id) =>
        new(at, name, type, null, new ChildrenList(tags.Count, i =>
        {
            var tag = tags[i];
            return Read($"{at}/{i}", tag.Name.Text, tag.PropertyType.Text, tag.Tag, id, tag.TagData?.StructType);
        }));

    public static Inspection Read(string at, string? name, string type, FPropertyTagType? tag,
        ResourceId id, string? structType = null)
    {
        Inspection Element(int i, FPropertyTagType? element, string? label = null) =>
            Read($"{at}/{i}", label, element?.GetType().Name ?? "null", element, id);

        switch (tag?.GenericValue)
        {
            case FPropertyTagType wrapped:
                return Read(at, name, wrapped.GetType().Name, wrapped, id);
            case UScriptArray array:
                return new(at, name, type, null, new ChildrenList(array.Properties.Count, i => Element(i, array.Properties[i])));
            case UScriptSet set:
                return new(at, name, type, null, new ChildrenList(set.Properties.Count, i => Element(i, set.Properties[i])));
            case UScriptMap map:
                return new(at, name, type, null, new ChildrenList(map.Properties.Count, i =>
                {
                    var pair = map.Properties.ElementAt(i);
                    return new($"{at}/{i}", null, "entry", null,
                        [ElementPair(0, "key", pair.Key), ElementPair(1, "value", pair.Value)]);

                    Inspection ElementPair(int part, string label, FPropertyTagType? item) =>
                        Read($"{at}/{i}/{part}", label, item?.GetType().Name ?? "null", item, id);
                }));
            case FScriptStruct { StructType: FStructFallback structure }:
                return Properties(at, name, type, structure.Properties, id);
            case FScriptStruct { StructType: not null } script:
                return new(at, name, type, StructValue(script.StructType, structType));
            case FSoftObjectPath soft:
                var path = soft.AssetPathName.Text;
                if (!string.IsNullOrEmpty(soft.SubPathString)) path += ":" + soft.SubPathString;
                return new(at, name, type, soft.AssetPathName.IsNone ? null : new { text = path, reason = "soft" });
            case FPackageIndex reference when reference.IsNull:
                return new(at, name, type, null);
            case FPackageIndex reference:
                if (reference.IsImport && reference.Owner is Package owner && reference.Index >= -owner.ImportMap.Length)
                {
                    var import = owner.ImportMap[-reference.Index - 1];
                    return new(at, name, type, new { text = import.ObjectName.Text, index = reference.Index, reason = "import" });
                }
                var value = reference.IsExport && reference.Index <= reference.Owner?.ExportMapLength
                    ? (object)new { id = id.Object(reference.Index - 1).ToString() }
                    : new { text = reference.Index.ToString(), reason = "unresolved" };
                return new(at, name, type, value);
            case CUE4Parse.UE4.Objects.Core.i18N.FText localized:
                return new(at, name, type, localized.Text);
            case FName token:
                return new(at, name, type, token.Text);
            case null when tag == null && type == "null":
                return new(at, name, type, null);
            case null when tag == null:
                throw new SelectionError("decode_failed");
            case double number when !double.IsFinite(number):
                return new(at, name, type, number.ToString(System.Globalization.CultureInfo.InvariantCulture)) { NumericDisplay = true };
            case float single when !float.IsFinite(single):
                return new(at, name, type, single.ToString(System.Globalization.CultureInfo.InvariantCulture)) { NumericDisplay = true };
            case null or string or bool or byte or sbyte or short or ushort or int or uint or long or ulong
                or float or double or decimal:
                return new(at, name, type, tag.GenericValue);
            default:
                return new(at, name, type, new UnsupportedValue());
        }
    }

    private static object StructValue(IUStruct value, string? structType)
    {
        static object[] Components(params object[] values)
        {
            for (var i = 0; i < values.Length; i++)
                if (values[i] is float f && !float.IsFinite(f) || values[i] is double d && !double.IsFinite(d))
                    values[i] = Convert.ToString(values[i], System.Globalization.CultureInfo.InvariantCulture)!;
            return values;
        }
        static object[] Vector(FVector v) => Components(v.X, v.Y, v.Z);
        static object[] Pair(FVector2D v) => Components(v.X, v.Y);
        static object[] Quat(FQuat q) => Components(q.X, q.Y, q.Z, q.W);

        return value switch
        {
            FVector2D v => new { vector = Pair(v) },
            FVector2d v => new { vector = Components(v.X, v.Y) },
            FVector v => new { vector = Vector(v) },
            FVector4 v => new { vector = Components(v.X, v.Y, v.Z, v.W) },
            TIntVector2<float> v => new { vector = Components(v.X, v.Y) },
            TIntVector3<float> v => new { vector = Components(v.X, v.Y, v.Z) },
            TIntVector3<double> v => new { vector = Components(v.X, v.Y, v.Z) },
            TIntVector4<float> v => new { vector = Components(v.X, v.Y, v.Z, v.W) },
            TIntVector4<double> v => new { vector = Components(v.X, v.Y, v.Z, v.W) },
            FIntVector v => new { vector = new[] { v.X, v.Y, v.Z } },
            FRotator r => new { rotator = Components(r.Pitch, r.Yaw, r.Roll) },
            FQuat q => new { quat = Quat(q) },
            FTransform t => new { translation = Vector(t.Translation), rotation = Quat(t.Rotation), scale3D = Vector(t.Scale3D) },
            FBox b => new { min = Vector(b.Min), max = Vector(b.Max), isValid = b.IsValid != 0 },
            FBox2D b => new { min = Pair(b.Min), max = Pair(b.Max), isValid = b.bIsValid != 0 },
            TBox2<float> b => new { min = Components(b.Min.X, b.Min.Y), max = Components(b.Max.X, b.Max.Y), isValid = b.bIsValid != 0 },
            TBox3<float> b => new
            {
                min = Components(b.Min.X, b.Min.Y, b.Min.Z),
                max = Components(b.Max.X, b.Max.Y, b.Max.Z),
                isValid = b.bIsValid != 0
            },
            FGuid g => new { guid = g.ToString() },
            _ => new UnsupportedValue(structType ?? value.GetType().Name)
        };
    }

    public Inspection Select(IEnumerable<int> path)
    {
        var node = this;
        foreach (var index in path)
        {
            if (node.Children == null || index < 0 || index >= node.Children.Count)
                throw new SelectionError("not_found");
            node = node.Children[index];
        }
        return node;
    }

    public static (string Text, int? Next) Slice(string text, int offset, int length)
    {
        var result = new StringBuilder();
        var position = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            if (position < offset)
            {
                position++;
                continue;
            }
            if (position - offset == length) return (result.ToString(), position);
            result.Append(rune);
            position++;
        }
        return (result.ToString(), null);
    }
}
