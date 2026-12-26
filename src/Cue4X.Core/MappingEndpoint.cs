using System.Security.Cryptography;
using System.Text.Json;
using Newtonsoft.Json.Linq;

namespace Cue4X.Core;

public sealed record MappingEndpoint(Uri Url, string Path)
{
    public static MappingEndpoint Create(string url, string path)
    {
        var uri = Https(url);
        if (uri.Query.Length != 0 || path.Contains("?(") || path.Contains("://"))
            throw new InvalidSetting("mappingsEndpoint");
        try
        {
            _ = new JObject().SelectTokens(path).FirstOrDefault();
        }
        catch (Newtonsoft.Json.JsonException)
        {
            throw new InvalidSetting("mappingsEndpoint");
        }
        return new MappingEndpoint(uri, path);
    }

    private static Uri Https(string? value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
            value.Any(char.IsControl) || uri.UserInfo.Length != 0 || uri.Fragment.Length != 0 || value.Contains('\\'))
            throw new InvalidSetting("mappingsEndpoint");
        return uri;
    }

    public string Cache(string file, string root, string game)
    {
        var identity = JsonSerializer.SerializeToUtf8Bytes(new { file, root, game, Url, Path });
        return UserStorage.Sibling(file, "cache/mappings", Convert.ToHexString(SHA256.HashData(identity)) + ".usmap");
    }

    public static string[] RefreshInputs(LocalProfile profile)
    {
        using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
        {
            Timeout = TimeSpan.FromSeconds(30),
            MaxResponseContentBufferSize = 4 * 1024 * 1024
        };
        using var download = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
        {
            Timeout = TimeSpan.FromSeconds(60),
            MaxResponseContentBufferSize = 128 * 1024 * 1024
        };
        if (profile.KeysEndpoint != null)
            return AuthorizedCache.Refresh(profile, client, download);
        return profile.MappingsEndpoint!.Refresh(profile, client, download) ? ["mappings"] : [];
    }

    internal bool Refresh(LocalProfile profile, HttpClient client, HttpClient download)
    {
        var bytes = Download(client, download);
        var target = profile.Mappings!;
        profile.CheckDestination(System.IO.Path.GetDirectoryName(target)!);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(target)!);
        var temp = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(target)!, System.IO.Path.GetRandomFileName());
        return Install(profile, bytes, target, temp);
    }

    internal byte[] Download(HttpClient client, HttpClient download)
    {
        var json = client.GetStringAsync(Url).GetAwaiter().GetResult();
        using var document = JsonDocument.Parse(json, new JsonDocumentOptions { AllowDuplicateProperties = false });
        // FModel selects the URL first. The optional filename never controls local storage.
        var selected = JToken.Parse(document.RootElement.GetRawText()).SelectTokens(Path).FirstOrDefault();
        if (selected?.Type != JTokenType.String)
            throw new InvalidDataException();

        return download.GetByteArrayAsync(Https((string?)selected)).GetAwaiter().GetResult();
    }

    private static bool Install(LocalProfile profile, byte[] bytes, string target, string temp)
    {
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows())
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        var stream = new FileStream(temp, options);
        try
        {
            using (stream)
                stream.Write(bytes);
            if (ProfileCheck.Check(profile with { Mappings = temp }).Mappings != true)
                throw new InvalidDataException();
            if (File.Exists(target) && bytes.AsSpan().SequenceEqual(File.ReadAllBytes(target)))
                return false;
            File.Move(temp, target, true);
            return true;
        }
        finally
        {
            File.Delete(temp);
        }
    }
}
