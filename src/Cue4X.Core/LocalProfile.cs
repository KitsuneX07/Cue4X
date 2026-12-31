using System.Text.Json;
using CUE4Parse.UE4.Assets.Exports.Texture;
using CUE4Parse.UE4.Objects.Core.Misc;
using CUE4Parse.UE4.Objects.Core.Serialization;
using CUE4Parse.UE4.Versions;

namespace Cue4X.Core;

public sealed class InvalidSetting(string field, string? hint = null) : Exception
{
    public string? Hint { get; } = hint;
    public string Field { get; } = field;
}

public sealed record LocalProfile(string Root, string Game, VersionContainer Versions, string? Mappings, string? KeysFile)
{
    public IReadOnlyList<string> Roots { get; private init; } = [Root];
    public string[] ExcludeDirectories { get; private init; } = [];
    public string IndexHome { get; init; } = UserStorage.ConfigHome;

    public void CheckDestination(string directory)
    {
        foreach (var root in Roots)
            AssetExport.CheckDirectory(directory, root);
    }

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
        return (Cached ?? AuthorizedCache.Load(KeyCache!)).ReadMapping(KeyCache!);
    }

    public void RemoveAuthorizedCache()
    {
        if (KeyCache != null) AuthorizedCache.Remove(KeyCache);
    }

    public LocalProfile LocalInputs() => this with
    {
        Mappings = MappingsEndpoint == null ? Mappings : null,
        MappingsEndpoint = null,
        KeysEndpoint = null,
        KeyCache = null
    };

    public static LocalProfile ReadSaved(string file) => Parse(file, File.ReadAllText(file), true);

    public static IReadOnlyDictionary<string, string> InputFields { get; } = new Dictionary<string, string>
    {
        ["roots"] = "nonempty ordered array of local directories, exclusive with root",
        ["excludeDirectories"] = "array of literal directory paths relative to each root, e.g. [\"Video/Cache\"]. No empty, dot or parent segments.",
        ["root"] = "string (local directory)",
        ["game"] = "string (exact preset ID)",
        ["texturePlatform"] = "string (exact platform ID, default DesktopMobile)",
        ["versioning"] = "object",
        ["mappings"] = "string (local .usmap path)",
        ["keysFile"] = "string (private local path)",
        ["keysEndpoint"] = "object",
        ["mappingsEndpoint"] = "object"
    }.AsReadOnly();

    public static IReadOnlyDictionary<string, string> EndpointFields { get; } = new Dictionary<string, string>
    {
        ["keysEndpoint"] = "keysFile",
        ["mappingsEndpoint"] = "mappings"
    }.AsReadOnly();

    public static LocalProfile Parse(string file, string json, bool named = false, string? savedFile = null)
    {
        var directory = Path.GetDirectoryName(file)!;
        using var document = JsonDocument.Parse(json, new JsonDocumentOptions
        {
            AllowDuplicateProperties = false
        });
        var data = document.RootElement;
        Fields(data, "profile", InputFields.Keys.ToArray());
        MappingEndpoint? keys = null;
        MappingEndpoint? endpoint = null;
        foreach (var (field, local) in EndpointFields)
        {
            if (!data.TryGetProperty(field, out var remote))
                continue;
            if (!named)
                throw new InvalidSetting(field, "Use profile create NAME --from FILE or profile update NAME --from FILE offline, then profile check NAME.");
            if (data.TryGetProperty(local, out _))
                throw new InvalidSetting(field, $"Choose either {local} or {field}. Remove the other field.");
            if (remote.ValueKind != JsonValueKind.Object ||
                remote.EnumerateObject().Any(p => p.Name is not ("url" or "path")))
                throw new InvalidSetting(field, "Supply an object containing only url and path strings.");
            var url = Text(remote, "url", field);
            var path = Text(remote, "path", field);
            if (field == "keysEndpoint")
                keys = AuthorizedCache.Endpoint(url, path);
            else
                endpoint = MappingEndpoint.Create(url, path);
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
        string[] roots;
        if (data.TryGetProperty("roots", out var paths))
        {
            if (data.TryGetProperty("root", out _) || paths.ValueKind != JsonValueKind.Array || paths.GetArrayLength() == 0)
                throw new InvalidSetting("roots");
            roots = paths.EnumerateArray().Select(path => path.ValueKind == JsonValueKind.String
                ? Resolve(path.GetString()!, directory, "roots") : throw new InvalidSetting("roots")).ToArray();
        }
        else
            roots = [Input("root")];
        var root = roots[0];
        var identity = roots.Length == 1 ? root : JsonSerializer.Serialize(roots);
        savedFile ??= file;
        return new LocalProfile(root, game, versions,
            data.TryGetProperty("mappings", out _) ? Input("mappings") : keys != null ? null : endpoint?.Cache(savedFile, identity, game),
            data.TryGetProperty("keysFile", out _) ? Input("keysFile") : null)
        {
            Roots = roots,
            ExcludeDirectories = Exclusions(data),
            MappingsEndpoint = endpoint,
            KeysEndpoint = keys,
            KeyCache = keys == null ? null : AuthorizedCache.Location(savedFile, identity, game, keys, endpoint)
        };
    }

    private static string[] Exclusions(JsonElement data)
    {
        const string field = "excludeDirectories";
        if (!data.TryGetProperty(field, out var paths)) return [];
        if (paths.ValueKind != JsonValueKind.Array) throw new InvalidSetting(field);
        var rules = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var item in paths.EnumerateArray())
        {
            var path = item.ValueKind == JsonValueKind.String ? item.GetString()?.Replace('\\', '/') : null;
            if (string.IsNullOrWhiteSpace(path) || path.IndexOfAny([':', '*', '?', '\0']) >= 0 ||
                path.Split('/').Any(part => string.IsNullOrWhiteSpace(part) || part is "." or ".."))
                throw new InvalidSetting(field, "Use literal relative directories such as Video/Cache under each root.");
            rules.Add(path);
        }
        return rules.ToArray();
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

    private static string Text(JsonElement data, string field, string? parent = null)
    {
        if (!data.TryGetProperty(field, out var value))
            throw new InvalidSetting(parent ?? field, $"Add the required nonblank string {field}.");
        if (value.ValueKind != JsonValueKind.String ||
            string.IsNullOrWhiteSpace(value.GetString()))
            throw new InvalidSetting(parent ?? field, $"Supply a nonblank string for {field}. Omit optional fields instead of using null.");
        return value.GetString()!;
    }

    private static void Fields(JsonElement data, string field, params string[] allowed)
    {
        if (data.ValueKind != JsonValueKind.Object)
            throw new InvalidSetting(field, "Supply a JSON object.");
        foreach (var entry in data.EnumerateObject())
        {
            if (!allowed.Contains(entry.Name))
            {
                var safe = entry.Name.Length is > 0 and <= 32 && entry.Name.All(char.IsAsciiLetter);
                throw new InvalidSetting(safe ? entry.Name : field, "Remove the unknown field. See schema profile check or schema profile create for exact names.");
            }
        }
    }
}
