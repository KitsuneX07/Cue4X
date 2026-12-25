using System.Security.Cryptography;
using System.Text;
using CUE4Parse.UE4.Versions;

namespace Cue4X.Core;

public sealed record ParserPreset(string Id, string Engine, bool Specialized);

public static class PresetCatalog
{
    private static readonly ParserPreset[] Presets = Enum.GetNames<EGame>()
        .Order(StringComparer.Ordinal)
        .Select(Describe)
        .ToArray();

    public static string Version { get; } = CatalogVersion();

    private static string CatalogVersion()
    {
        var entries = Presets.Select(p => $"{p.Id}:{(uint)Enum.Parse<EGame>(p.Id)}");
        var digest = SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', entries)));
        return Convert.ToHexString(digest.AsSpan(0, 8));
    }

    public static (ParserPreset[] Items, bool HasMore) Search(string text, int offset, int limit)
    {
        var matches = Presets.Where(p => p.Id.Contains(text, StringComparison.OrdinalIgnoreCase))
            .Skip(offset).Take(limit + 1).ToArray();
        return matches.Length > limit ? (matches[..limit], true) : (matches, false);
    }

    private static ParserPreset Describe(string id)
    {
        var game = Enum.Parse<EGame>(id);
        var version = game.GetEngineVersion();
        var engine = $"GAME_UE{version.Major}_{version.Minor}";
        return new ParserPreset(id, engine, game != Enum.Parse<EGame>(engine));
    }
}
