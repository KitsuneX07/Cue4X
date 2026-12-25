using System.Text.Json;
using CUE4Parse.UE4.Assets.Exports.Texture;
using CUE4Parse.UE4.Objects.Core.Misc;
using CUE4Parse.UE4.Objects.Core.Serialization;
using CUE4Parse.UE4.Versions;

namespace Cue4X.Core;

public sealed class InvalidSetting(string field) : Exception
{
    public string Field { get; } = field;
}

public sealed record LocalProfile(string Root, string Game, VersionContainer Versions, string? Mappings, string? KeysFile)
{
    public static string Resolve(string path, string directory, string field)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Replace('\\', '/').StartsWith("//") ||
            path.Contains("://") || path.Contains('\0') ||
            (OperatingSystem.IsWindows() && Path.IsPathRooted(path) && !Path.IsPathFullyQualified(path)))
            throw new InvalidSetting(field);
        try
        {
            return Path.GetFullPath(path, directory);
        }
        catch (ArgumentException)
        {
            throw new InvalidSetting(field);
        }
    }

    public static LocalProfile Read(string file)
    {
        return Parse(file, File.ReadAllText(file));
    }

    public MappingEndpoint? MappingsEndpoint { get; private init; }

    public MappingEndpoint? KeysEndpoint { get; private init; }
    public string? KeyCache { get; private init; }

    internal AuthorizedCache? Cached { get; init; }
    internal bool HasKeys => KeysFile != null || KeysEndpoint != null;

    internal Dictionary<Guid, string> Keys() => KeysFile != null
        ? ProfileCheck.ReadKeys(KeysFile)
        : (Cached ?? AuthorizedCache.Load(KeyCache!)).Keys;

    internal byte[]? MappingBytes()
    {
        if (Mappings != null)
            return File.ReadAllBytes(Mappings);
        if (MappingsEndpoint == null)
            return null;
        return (Cached ?? AuthorizedCache.Load(KeyCache!)).Mapping ?? throw new InvalidDataException();
    }

    public LocalProfile LocalInputs() => this with
    {
        Mappings = MappingsEndpoint == null ? Mappings : null,
        MappingsEndpoint = null,
        KeysEndpoint = null,
        KeyCache = null
    };

    public static LocalProfile ReadSaved(string file) => Parse(file, File.ReadAllText(file), true);

    public static LocalProfile Parse(string file, string json, bool named = false)
    {
        var directory = Path.GetDirectoryName(file)!;
        using var document = JsonDocument.Parse(json, new JsonDocumentOptions
        {
            AllowDuplicateProperties = false
        });
        var data = document.RootElement;
        Fields(data, "profile", "root", "game", "texturePlatform", "versioning", "mappings", "keysFile", "mappingsEndpoint", "keysEndpoint");
        MappingEndpoint? keys = null;
        if (data.TryGetProperty("keysEndpoint", out var source))
        {
            if (!named || data.TryGetProperty("keysFile", out _) || source.ValueKind != JsonValueKind.Object ||
                source.EnumerateObject().Any(p => p.Name is not ("url" or "path")))
                throw new InvalidSetting("keysEndpoint");
            keys = AuthorizedCache.Endpoint(Text(source, "url"), Text(source, "path"));
        }
        MappingEndpoint? endpoint = null;
        if (data.TryGetProperty("mappingsEndpoint", out var remote))
        {
            if (!named || data.TryGetProperty("mappings", out _) || remote.ValueKind != JsonValueKind.Object ||
                remote.EnumerateObject().Any(p => p.Name is not ("url" or "path")))
                throw new InvalidSetting("mappingsEndpoint");
            endpoint = MappingEndpoint.Create(Text(remote, "url"), Text(remote, "path"));
        }
        string Input(string field) => Resolve(Text(data, field), directory, field);

        var game = Text(data, "game");
        if (!Enum.IsDefined(typeof(EGame), game))
            throw new InvalidSetting("game");
        var platform = data.TryGetProperty("texturePlatform", out _) ? Text(data, "texturePlatform") : "DesktopMobile";
        if (!Enum.IsDefined(typeof(ETexturePlatform), platform))
            throw new InvalidSetting("texturePlatform");

        FCustomVersionContainer? custom = null;
        Dictionary<string, bool>? options = null;
        Dictionary<string, KeyValuePair<string, string>>? maps = null;
        if (data.TryGetProperty("versioning", out var overrides))
        {
            Fields(overrides, "versioning", "customVersions", "options", "mapStructTypes");
            if (overrides.TryGetProperty("customVersions", out var records))
            {
                if (records.ValueKind != JsonValueKind.Array)
                    throw new InvalidSetting("customVersions");
                custom = new FCustomVersionContainer(records.EnumerateArray().Select(CustomVersion));
            }
            options = Overrides(overrides, "options", value => value.ValueKind switch
            {
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                _ => throw new InvalidSetting("options")
            });
            maps = Overrides(overrides, "mapStructTypes", pair =>
            {
                Fields(pair, "mapStructTypes", "Key", "Value");
                return KeyValuePair.Create(Text(pair, "Key"), Text(pair, "Value"));
            });
        }

        var versions = new VersionContainer(Enum.Parse<EGame>(game), Enum.Parse<ETexturePlatform>(platform),
            customVersions: custom, optionOverrides: options, mapStructTypesOverrides: maps);
        var root = Input("root");
        return new LocalProfile(root, game, versions,
            data.TryGetProperty("mappings", out _) ? Input("mappings") : keys != null ? null : endpoint?.Cache(file, root, game),
            data.TryGetProperty("keysFile", out _) ? Input("keysFile") : null)
        {
            MappingsEndpoint = endpoint,
            KeysEndpoint = keys,
            KeyCache = keys == null ? null : AuthorizedCache.Location(file, root, game, keys, endpoint)
        };
    }

    private static Dictionary<string, T>? Overrides<T>(JsonElement settings, string field, Func<JsonElement, T> parse)
    {
        if (!settings.TryGetProperty(field, out var values))
            return null;
        if (values.ValueKind != JsonValueKind.Object)
            throw new InvalidSetting(field);
        var result = new Dictionary<string, T>();
        foreach (var entry in values.EnumerateObject())
        {
            if (string.IsNullOrWhiteSpace(entry.Name))
                throw new InvalidSetting(field);
            result.Add(entry.Name, parse(entry.Value));
        }
        return result;
    }

    private static FCustomVersion CustomVersion(JsonElement record)
    {
        Fields(record, "customVersions", "Key", "Version");
        if (!Guid.TryParse(Text(record, "Key"), out var guid) ||
            !record.TryGetProperty("Version", out var version) || version.ValueKind != JsonValueKind.Number ||
            !version.TryGetInt32(out var number))
            throw new InvalidSetting("customVersions");
        return new FCustomVersion { Key = new FGuid(guid.ToString("N")), Version = number };
    }

    private static string Text(JsonElement data, string field)
    {
        if (!data.TryGetProperty(field, out var value) || value.ValueKind != JsonValueKind.String ||
            string.IsNullOrWhiteSpace(value.GetString()))
            throw new InvalidSetting(field);
        return value.GetString()!;
    }

    private static void Fields(JsonElement data, string field, params string[] allowed)
    {
        if (data.ValueKind != JsonValueKind.Object)
            throw new InvalidSetting(field);
        foreach (var entry in data.EnumerateObject())
        {
            if (!allowed.Contains(entry.Name))
            {
                var safe = entry.Name.Length is > 0 and <= 32 && entry.Name.All(char.IsAsciiLetter);
                throw new InvalidSetting(safe ? entry.Name : field);
            }
        }
    }
}
