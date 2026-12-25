using System.Text.Json;
using CUE4Parse.MappingsProvider.Usmap;

namespace Cue4X.Core;

public sealed record ProfileCheck(string Game, bool Root, bool? Mappings, bool? KeysFile)
{
    public static ProfileCheck Check(LocalProfile profile) => new(profile.Game,
        Available(() =>
        {
            using var entries = Directory.EnumerateFileSystemEntries(profile.Root).GetEnumerator();
            entries.MoveNext();
            return true;
        }),
        profile.Mappings is null ? null : Available(() =>
        {
            using var input = File.OpenRead(profile.Mappings);
            return new UsmapParser(input).Mappings != null;
        }),
        profile.KeysFile is null ? null : Available(() => ReadKeys(profile.KeysFile).Count > 0));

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
        var keys = document.RootElement;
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
