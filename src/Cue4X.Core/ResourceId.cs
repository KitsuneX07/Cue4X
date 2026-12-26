using System.Text;

namespace Cue4X.Core;

public sealed record MountChange(string PreviousVersion, string CurrentVersion);

public sealed class SelectionError(string code, IReadOnlyList<string>? sources = null) : Exception(code)
{
    public MountChange? MountChange { get; init; }
    public string Code { get; } = code;
    public IReadOnlyList<string> Sources { get; } = sources ?? [];
}

public sealed record ResourceId
{
    public string Version { get; }
    public string Path { get; }
    public bool IsImageFile => !IsPackage && System.IO.Path.GetExtension(Path).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" or ".bmp" or ".svg";
    public bool IsPackage { get; }
    public int? Slot { get; }

    internal ResourceId(string version, string path, bool isPackage, int? slot = null)
    {
        if (!ValidVersion(version) || !ValidPath(path) || slot < 0 || (!isPackage && slot != null))
            throw new SelectionError("invalid_argument");
        Version = version;
        Path = path;
        IsPackage = isPackage;
        Slot = slot;
    }

    public ResourceId Object(int slot) => new(Version, Path, IsPackage, slot);

    public static bool ValidVersion(string version) =>
        version.Length == 64 && version.All(char.IsAsciiHexDigitUpper);

    public static bool ValidPath(string path) =>
        !path.Contains('\\') && !path.Contains('\0') &&
        !(path.Length >= 2 && char.IsAsciiLetter(path[0]) && path[1] == ':') &&
        path.Split('/').All(part => part is not ("" or "." or "..")) &&
        WellFormed(path);

    private static bool WellFormed(string path)
    {
        for (var i = 0; i < path.Length;)
        {
            if (!Rune.TryGetRuneAt(path, i, out var rune))
                return false;
            i += rune.Utf16SequenceLength;
        }
        return true;
    }

    private static string Encode(string path)
    {
        var result = new StringBuilder(path.Length);
        foreach (var c in path)
        {
            if (c is '%' or '#' or ':' || char.IsControl(c))
                result.Append(Uri.EscapeDataString(c.ToString()));
            else
                result.Append(c);
        }
        return result.ToString();
    }

    public override string ToString()
    {
        var prefix = Slot.HasValue ? "obj" : IsPackage ? "pkg" : "file";
        var id = $"{prefix}:{Version}:{Encode(Path)}";
        return Slot.HasValue ? FormattableString.Invariant($"{id}#{Slot.Value}") : id;
    }

    public static ResourceId Parse(string value)
    {
        var parts = value.Split(':', 3);
        if (parts.Length != 3 || parts[0] is not ("pkg" or "obj" or "file"))
            throw new SelectionError("invalid_argument");

        var path = parts[2];
        int? slot = null;
        if (parts[0] == "obj")
        {
            var separator = path.LastIndexOf('#');
            if (separator < 0 || !int.TryParse(path.AsSpan(separator + 1),
                    System.Globalization.NumberStyles.None, null, out var number))
                throw new SelectionError("invalid_argument");
            slot = number;
            path = path[..separator];
        }

        var id = new ResourceId(parts[1], Uri.UnescapeDataString(path), parts[0] != "file", slot);
        if (id.ToString() != value)
            throw new SelectionError("invalid_argument");
        return id;
    }
}
