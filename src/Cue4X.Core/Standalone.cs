using System.Text;
using System.Text.Json;
using CUE4Parse.FileProvider.Objects;
using CUE4Parse.UE4.Localization;
using CUE4Parse.UE4.Readers;

namespace Cue4X.Core;

internal static class Standalone
{
    private const int MaxBytes = 8 * 1024 * 1024;

    public static Inspection Open(GameFile file)
    {
        if (file.Extension.ToLowerInvariant() is "txt" or "ini" or "csv" or "yaml" or "yml" or "xml")
            return new("", null, "text", Text(Read(file)));
        using var document = Parse(file);
        return Describe(document.RootElement.Clone(), "", null);
    }

    private static Inspection Describe(JsonElement value, string at, string? name)
    {
        if (name?.Length > 256) name = Inspection.Slice(name, 0, 256).Text;
        switch (value.ValueKind)
        {
            case JsonValueKind.Object:
                var properties = value.EnumerateObject().ToArray();
                return new(at, name, "object", null, new Inspection.ChildrenList(properties.Length, i =>
                    Describe(properties[i].Value, $"{at}/{i}", properties[i].Name)));
            case JsonValueKind.Array:
                var elements = value.EnumerateArray().ToArray();
                return new(at, name, "array", null, new Inspection.ChildrenList(elements.Length, i =>
                    Describe(elements[i], $"{at}/{i}", null)));
            case JsonValueKind.String:
                return new(at, name, "string", value.GetString());
            case JsonValueKind.Number:
                if (value.GetRawText().Length > 256) throw new SelectionError("unsupported");
                return new(at, name, "number", value);
            case JsonValueKind.Null:
                return new(at, name, "null", null);
            default:
                return new(at, name, "boolean", value.GetBoolean());
        }
    }

    private static byte[] Read(GameFile file)
    {
        if (file.Size is < 0 or > MaxBytes) throw new SelectionError("unsupported");
        return file.Read();
    }

    private static string Text(byte[] data)
    {
        ReadOnlySpan<byte> bytes = data;
        if (bytes.StartsWith(Encoding.UTF8.Preamble)) bytes = bytes[3..];
        else if (bytes.StartsWith(Encoding.Unicode.Preamble) || bytes.StartsWith(Encoding.BigEndianUnicode.Preamble))
            return new UnicodeEncoding(bytes[0] == 0xfe, false, true).GetString(bytes[2..]);
        var text = new UTF8Encoding(false, true).GetString(bytes);
        if (text.Contains('\0')) throw new InvalidDataException();
        return text;
    }

    public static byte[] Json(GameFile file)
    {
        using var document = Parse(file);
        return JsonSerializer.SerializeToUtf8Bytes(document.RootElement);
    }

    private static JsonDocument Parse(GameFile file)
    {
        var extension = file.Extension.ToLowerInvariant();
        if (extension is not ("json" or "locres" or "locmeta")) throw new SelectionError("unsupported");
        var data = Read(file);
        if (extension == "json")
            return JsonDocument.Parse(Text(data));

        var metadata = extension == "locmeta";
        Validate(data, metadata);
        using var archive = new FByteArchive("localization", data);
        if (metadata)
        {
            var meta = new FTextLocalizationMetaDataResource(archive);
            return JsonSerializer.SerializeToDocument(new
            {
                nativeCulture = meta.NativeCulture, nativeLocRes = meta.NativeLocRes,
                compiledCultures = meta.CompiledCultures, isUGC = meta.bIsUGC
            });
        }
        var resource = new FTextLocalizationResource(archive);
        return JsonSerializer.SerializeToDocument(resource.Entries.Select(ns => new
        {
            @namespace = ns.Key.Str,
            entries = ns.Value.Select(pair => new
            {
                key = pair.Key.Str, sourceStringHash = pair.Value.SourceStringHash,
                translation = pair.Value.LocalizedString
            })
        }));
    }

    // Check lengths, dictionary capacities and lookup indices before the native-style archive reads.
    private static void Validate(byte[] data, bool metadata)
    {
        using var reader = new BinaryReader(new MemoryStream(data));
        var stream = reader.BaseStream;
        int Count()
        {
            var count = reader.ReadInt32();
            if (count is < 0 or > 100_000) throw new InvalidDataException();
            return count;
        }
        void FString()
        {
            var length = reader.ReadInt32();
            if (length == 0) return;
            var bytes = length < 0 ? -2L * length : length;
            if (bytes > stream.Length - stream.Position) throw new InvalidDataException();
            stream.Position += bytes - 1;
            if (reader.ReadByte() != 0 || length < 0 && data[(int)stream.Position - 2] != 0)
                throw new InvalidDataException();
        }

        var magic = metadata ? "4FEE4CA1684855836C4C46BD70DA507C" : "0E147475674A03FC4A15909DC3377F1B";
        var header = reader.ReadBytes(16).AsSpan().SequenceEqual(Convert.FromHexString(magic));
        if (!header) stream.Position = 0;
        var version = header ? reader.ReadByte() : 0;
        if (metadata)
        {
            if (version > 2) throw new SelectionError("unsupported");
            FString();
            FString();
            if (version >= 1)
            {
                var cultures = Count();
                for (var i = 0; i < cultures; i++) FString();
            }
            if (version >= 2 && reader.ReadInt32() is not (0 or 1)) throw new InvalidDataException();
        }
        else
        {
            if (version > 3) throw new SelectionError("unsupported");
            int[] sizes = [];
            long expanded = 0;
            var table = version >= 1 ? reader.ReadInt64() : -1;
            if (table != -1)
            {
                var resume = stream.Position;
                if (table < resume || table >= stream.Length) throw new InvalidDataException();
                stream.Position = table;
                sizes = new int[Count()];
                for (var i = 0; i < sizes.Length; i++)
                {
                    var before = stream.Position;
                    FString();
                    sizes[i] = (int)(stream.Position - before);
                    if (version >= 2) reader.ReadInt32();
                }
                if (stream.Position != stream.Length) throw new InvalidDataException();
                stream.Position = resume;
            }
            if (version >= 2) reader.ReadInt32();
            var namespaces = Count();
            for (var i = 0; i < namespaces; i++)
            {
                if (version >= 2) reader.ReadUInt32();
                FString();
                var keys = Count();
                for (var j = 0; j < keys; j++)
                {
                    if (version >= 2) reader.ReadUInt32();
                    FString();
                    reader.ReadUInt32();
                    if (version == 0) FString();
                    else
                    {
                        var index = reader.ReadInt32();
                        if ((uint)index >= sizes.Length) throw new InvalidDataException();
                        expanded += sizes[index];
                        if (expanded > MaxBytes) throw new SelectionError("unsupported");
                    }
                }
            }
            if (table != -1)
            {
                if (stream.Position != table) throw new InvalidDataException();
                return;
            }
        }
        if (stream.Position != stream.Length) throw new InvalidDataException();
    }
}
