using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using CUE4Parse.MappingsProvider.Usmap;

namespace Cue4X.Core;

internal sealed record AuthorizedCache(Dictionary<Guid, string> Keys, string? MappingId)
{
    internal static MappingEndpoint Endpoint(string url, string path)
    {
        if (!url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
            !Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != "https" ||
            url.Any(char.IsWhiteSpace) || url.Any(char.IsControl) || url.IndexOfAny(['?', '#', '@', '\\']) >= 0 ||
            !Regex.IsMatch(path, @"\A\$(?:\.[\w-]+|\[(?:[0-9]{1,9}|'[\w-]+')\])*\z"))
            throw new InvalidSetting("keysEndpoint");
        return new MappingEndpoint(uri, path);
    }

    internal static string Location(string file, string root, string game, MappingEndpoint keys, MappingEndpoint? mappings)
    {
        var identity = JsonSerializer.SerializeToUtf8Bytes(new { file, root, game, keys, mappings });
        return UserStorage.Sibling(file, "secrets", Convert.ToHexString(SHA256.HashData(identity)) + ".dpapi");
    }

    private static string MappingFile(string file, string id) =>
        id.Length == 64 && id.All(char.IsAsciiHexDigit)
            ? UserStorage.Sibling(file, "cache/mappings", id + ".usmap")
            : throw new InvalidDataException();

    internal byte[] ReadMapping(string file) =>
        File.ReadAllBytes(MappingFile(file, MappingId ?? throw new InvalidDataException()));

    private static void DeleteMapping(string file, string id)
    {
        var path = MappingFile(file, id);
        if (File.Exists(path)) File.Delete(path);
    }

    internal static void Remove(string file)
    {
        var stored = TryLoad(file);
        File.Delete(file);
        if (stored?.MappingId is { } id) DeleteMapping(file, id);
    }

    private static AuthorizedCache? TryLoad(string file)
    {
        try { return Load(file); }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException or CryptographicException or JsonException)
        {
            return null;
        }
    }

    internal static AuthorizedCache Load(string file)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException();
        var bytes = ProtectedData.Unprotect(File.ReadAllBytes(file), Entropy(file), DataProtectionScope.CurrentUser);
        return JsonSerializer.Deserialize<AuthorizedCache>(bytes) ?? throw new InvalidDataException();
    }

    private static byte[] Entropy(string file) => SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(file.ToUpperInvariant()));

    internal static string[] Refresh(LocalProfile profile, HttpClient client, HttpClient download)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException();
        var endpoint = profile.KeysEndpoint!;
        var target = profile.KeyCache!;
        using var result = client.GetAsync(endpoint.Url).GetAwaiter().GetResult();
        if (result.StatusCode != System.Net.HttpStatusCode.OK)
            throw new InvalidDataException();
        var response = result.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult();
        using var document = JsonDocument.Parse(response, new JsonDocumentOptions { AllowDuplicateProperties = false });
        var selected = document.RootElement;
        foreach (Match part in Regex.Matches(endpoint.Path, @"\.([\w-]+)|\['([\w-]+)'\]|\[([0-9]+)\]"))
        {
            selected = part.Groups[3].Success ? selected[int.Parse(part.Groups[3].Value)]
                : selected.GetProperty(part.Groups[1].Value + part.Groups[2].Value);
        }
        var keys = ProfileCheck.ParseKeys(selected);
        var mapping = profile.MappingsEndpoint?.Download(client, download);
        if (mapping != null)
        {
            using var input = new MemoryStream(mapping);
            if (new UsmapParser(input).Mappings == null)
                throw new InvalidDataException();
        }

        var old = TryLoad(target);
        var directory = Path.GetDirectoryName(target)!;
        profile.CheckDestination(directory);
        Directory.CreateDirectory(directory);
        var changed = new List<string>();
        // Publishing a different mapping first keeps the old pair usable until the record switches.
        string? mappingId = null;
        if (mapping != null)
        {
            mappingId = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
                new { target, hash = SHA256.HashData(mapping) })));
            var path = MappingFile(target, mappingId);
            if (mappingId != old?.MappingId || !File.Exists(path) || !mapping.AsSpan().SequenceEqual(File.ReadAllBytes(path)))
            {
                var cache = Path.GetDirectoryName(path)!;
                profile.CheckDestination(cache);
                Directory.CreateDirectory(cache);
                AssetExport.Publish(cache, path, mapping, true);
                changed.Add("mappings");
            }
        }
        if (old == null || !keys.OrderBy(x => x.Key).SequenceEqual(old.Keys.OrderBy(x => x.Key)))
            changed.Add("keysFile");
        if (changed.Count == 0)
            return [];

        var payload = JsonSerializer.SerializeToUtf8Bytes(new AuthorizedCache(keys, mappingId));
        var encrypted = ProtectedData.Protect(payload, Entropy(target), DataProtectionScope.CurrentUser);
        var temp = Path.Combine(Path.GetDirectoryName(target)!, Path.GetRandomFileName());
        try
        {
            using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write))
                output.Write(encrypted);
            File.Move(temp, target, true);
        }
        finally
        {
            File.Delete(temp);
        }
        if (old?.MappingId is { } prior && prior != mappingId) DeleteMapping(target, prior);
        return changed.ToArray();
    }
}
