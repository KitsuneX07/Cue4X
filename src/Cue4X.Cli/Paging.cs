using System.CommandLine;
using System.Security.Cryptography;
using System.Text;
using Cue4X.Core;

namespace Cue4X.Cli;

internal sealed class Paging(string command, string version, string text)
{
    public static (Option<int>, Option<string>) Options()
    {
        var limit = new Option<int>("--limit")
        {
            HelpName = "count",
            Description = "Rows per page, 1 to 100 (default 20).",
            DefaultValueFactory = _ => 20
        };
        var cursor = new Option<string>("--cursor")
        {
            HelpName = "token",
            Description = "Continue the same query with the previous page's next token."
        };
        return (limit, cursor);
    }

    public string? Parse(int limit, string? cursor, out int offset)
    {
        offset = 0;
        if (limit is < 1 or > 100)
            return "invalid_argument";

        if (cursor is not null)
        {
            var parts = cursor.Split('.');
            if (parts.Length != 3 || !int.TryParse(parts[1], out offset) || offset <= 0 ||
                cursor != Cursor(parts[0], text, offset))
                return "invalid_cursor";
            if (parts[0] != version)
                return "stale_cursor";
        }

        return null;
    }

    public int? Validate(int limit, string? cursor, out int offset, bool mounted = false) =>
        Parse(limit, cursor, out offset) switch
        {
            "invalid_argument" => Output.Error(Exit.InvalidRequest, "invalid_argument", "--limit is out of range.",
                "Choose a page size between 1 and 100.", "--limit"),
            "invalid_cursor" => InvalidCursor(),
            "stale_cursor" => StaleCursor(mounted ? new(cursor!.Split('.')[0], version) : null),
            _ => null
        };

    internal static int StaleCursor(MountChange? change) =>
        new ConversionError("stale_cursor", change == null ? "The cursor belongs to another inventory." : "The mount version changed.",
            change == null ? "Restart the query without --cursor." : "Restart without --cursor. " + ConversionError.Refresh,
            MountChange: change, Field: "--cursor").Write(Exit.Conflict);

    public string? Next(bool more, int position) => more ? Cursor(version, text, position) : null;

    public Paging WithSuffix(string suffix) => new(command, version, text + suffix);

    public static int InvalidCursor() =>
        Output.Error(Exit.InvalidRequest, "invalid_cursor", "Cursor does not match this query.",
            "Repeat the original query or omit --cursor.", "--cursor");

    private string Cursor(string version, string text, int offset)
    {
        var key = $"{command}:{version}:{offset}:{text}";
        var digest = SHA256.HashData(Encoding.UTF8.GetBytes(key));
        return $"{version}.{offset}.{Convert.ToHexString(digest.AsSpan(0, 16))}";
    }
}
