using System.Text.Json;
using CUE4Parse.MappingsProvider.Usmap;

namespace Cue4X.Core;

public sealed record ConfiguredKeys(bool Main, int Dynamic);

public sealed record ProfileCheck(string Game, bool Root, bool? Mappings, bool? KeysFile)
{
    public ConfiguredKeys? Keys { get; init; }

    public static ConfiguredKeys? CountKeys(LocalProfile profile)
    {
        if (!profile.HasKeys) return null;
        var keys = profile.Keys();
        var main = keys.ContainsKey(Guid.Empty);
        return new(main, keys.Count - (main ? 1 : 0));
    }

    public static ProfileCheck Check(LocalProfile profile)
    {
        ConfiguredKeys? keys = null;
        bool? valid = profile.HasKeys ? Available(() => (keys = CountKeys(profile)) != null) : null;
        return new(profile.Game,
            profile.Roots.All(root => Available(() =>
            {
                using var entries = Directory.EnumerateFileSystemEntries(root).GetEnumerator();
                entries.MoveNext();
                return true;
            })),
            profile.Mappings is null && (profile.KeyCache is null || profile.MappingsEndpoint is null) ? null : Available(() =>
            {
                using var input = new MemoryStream(profile.MappingBytes()!);
                return new UsmapParser(input).Mappings != null;
            }),
            valid) { Keys = keys };
    }

    private static bool Available(Func<bool> read)
    {
        try
        {
            return read();
        }
        catch (Exception)
        {
            // Parser exceptions may contain private input.
            return false;
        }
    }

    internal static Dictionary<Guid, string> ReadKeys(string file)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(file),
            new JsonDocumentOptions { AllowDuplicateProperties = false });
        return ParseKeys(document.RootElement);
    }

    internal static Dictionary<Guid, string> ParseKeys(JsonElement keys)
    {
        var ids = new Dictionary<Guid, string>();
        bool Add(string id, JsonElement value)
        {
            if (!Guid.TryParse(id, out var guid) || value.ValueKind != JsonValueKind.String)
                return false;
            var key = value.GetString()!.AsSpan();
            if (key.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
                key = key[2..];
            return key.Length == 64 && !key.ContainsAnyExcept("0123456789abcdefABCDEF") &&
                ids.TryAdd(guid, key.ToString());
        }

        foreach (var entry in keys.EnumerateObject())
        {
            if (entry.NameEquals("mainKey"))
            {
                if (!Add(Guid.Empty.ToString(), entry.Value))
                    throw new InvalidDataException();
            }
            else if (entry.NameEquals("dynamicKeys"))
            {
                foreach (var item in entry.Value.EnumerateArray())
                {
                    if (!Add(item.GetProperty("guid").GetString()!, item.GetProperty("key")))
                        throw new InvalidDataException();
                }
            }
            else if (!Add(entry.Name, entry.Value))
                throw new InvalidDataException();
        }
        if (ids.Count == 0)
            throw new InvalidDataException();
        return ids;
    }
}
