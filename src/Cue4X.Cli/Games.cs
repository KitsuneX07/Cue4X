using System.CommandLine;
using System.CommandLine.Parsing;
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
        var (limit, cursor) = Paging.Options();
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
        var paging = new Paging("games search", PresetCatalog.Version, text);
        if (paging.Validate(limit, cursor, out var offset) is int error)
            return error;

        var (items, hasMore) = PresetCatalog.Search(text, offset, limit);
        if (offset > 0 && items.Length == 0)
            return Paging.InvalidCursor();

        var next = paging.Next(hasMore, offset + items.Length);
        return Output.Json(new { items, next });
    }
}
