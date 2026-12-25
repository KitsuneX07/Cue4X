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
        profile.KeysFile is null ? null : Available(() => CheckKeys(profile.KeysFile)));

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

    private static bool CheckKeys(string file)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(file),
            new JsonDocumentOptions { AllowDuplicateProperties = false });
        var keys = document.RootElement;
        var ids = new HashSet<Guid>();
        bool Add(string id, JsonElement value)
        {
            if (!Guid.TryParse(id, out var guid) || !ids.Add(guid) || value.ValueKind != JsonValueKind.String)
                return false;
            var key = value.GetString()!.AsSpan();
            if (key.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
                key = key[2..];
            return key.Length == 64 && !key.ContainsAnyExcept("0123456789abcdefABCDEF");
        }

        foreach (var entry in keys.EnumerateObject())
        {
            if (entry.NameEquals("mainKey"))
            {
                if (!Add(Guid.Empty.ToString(), entry.Value))
                    return false;
            }
            else if (entry.NameEquals("dynamicKeys"))
            {
                foreach (var item in entry.Value.EnumerateArray())
                {
                    if (!Add(item.GetProperty("guid").GetString()!, item.GetProperty("key")))
                        return false;
                }
            }
            else if (!Add(entry.Name, entry.Value))
                return false;
        }
        return ids.Count > 0;
    }
}
