using System.CommandLine;
using System.CommandLine.Parsing;
using System.Security.Cryptography;
using System.Text;
using Cue4X.Core;

namespace Cue4X.Cli;

internal static class Games
{
    public const string Example = "cue4x games search Wuthering";

    public static Command Create()
    {
        var text = new Argument<string>("text")
        {
            Arity = ArgumentArity.ZeroOrOne,
            Description = "Literal, case-insensitive preset name substring. Omit to browse."
        };
        var limit = new Option<int>("--limit")
        {
            HelpName = "count",
            Description = "Rows per page, 1 to 100 (default 20).",
            DefaultValueFactory = _ => 20
        };
        var cursor = new Option<string>("--cursor")
        {
            HelpName = "token",
            Description = "Continue the same search with the previous page's next token."
        };
        var search = new CliCommand("search",
            "Find parser presets by name. Use id for the profile's game setting. " +
            "The engine is the base version. Specialized presets include game-specific behavior.", Example,
            new { items = new[] { new { id = "string", engine = "string", specialized = "boolean" } }, next = "string|null" })
        {
            Cost = "Offline catalog only, no profile or mount.",
            Recovery = "Restart without --cursor if the query or catalog changed.",
            Errors = ["invalid_argument", "invalid_cursor", "stale_cursor", "internal"]
        };
        search.Add(text);
        search.Add(limit);
        search.Add(cursor);
        search.SetAction(p =>
        {
            var query = p.GetValue(text) ?? "";
            if (query.StartsWith('-') && p.Tokens.TakeWhile(t => t.Type != TokenType.DoubleDash)
                    .Any(t => t.Value == query))
                return Output.Invalid("Unknown option. Use -- before a literal starting with '-'.");
            return Search(query, p.GetValue(limit), p.GetValue(cursor));
        });

        var games = new Command("games", "Discover parser presets.") { search };
        games.SetAction(_ => Output.Invalid("Specify a games command."));
        return games;
    }

    private static int Search(string text, int limit, string? cursor)
    {
        if (limit is < 1 or > 100)
            return Output.Error(Exit.InvalidRequest, "invalid_argument", "--limit is out of range.",
                "Choose a page size between 1 and 100.", "--limit");

        var offset = 0;
        if (cursor is not null)
        {
            var parts = cursor.Split('.');
            if (parts.Length != 3 || !int.TryParse(parts[1], out offset) || offset <= 0 ||
                cursor != Cursor(parts[0], text, offset))
                return InvalidCursor();
            if (parts[0] != PresetCatalog.Version)
                return Output.Error(Exit.Conflict, "stale_cursor", "The preset catalog changed.",
                    "Restart the search without --cursor.", "--cursor");
        }

        var (items, hasMore) = PresetCatalog.Search(text, offset, limit);
        if (offset > 0 && items.Length == 0)
            return InvalidCursor();

        var next = hasMore ? Cursor(PresetCatalog.Version, text, offset + items.Length) : null;
        return Output.Json(new { items, next });
    }

    private static int InvalidCursor() =>
        Output.Error(Exit.InvalidRequest, "invalid_cursor", "Cursor does not match this search.",
            "Repeat the original query or omit --cursor.", "--cursor");

    private static string Cursor(string version, string text, int offset)
    {
        var key = $"games search:{version}:{offset}:{text}";
        var digest = SHA256.HashData(Encoding.UTF8.GetBytes(key));
        return $"{version}.{offset}.{Convert.ToHexString(digest.AsSpan(0, 16))}";
    }
}
