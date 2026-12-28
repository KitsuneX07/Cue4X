using System.Buffers;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Serialization;
using CUE4Parse.FileProvider.Objects;
using SQLitePCL;
using static SQLitePCL.raw;

namespace Cue4X.Core;

public sealed record DatabaseOptions(string? Table = null, string[]? Columns = null, string[]? Where = null,
    string? Find = null, bool BlobStrings = false, string? FindBlob = null);

public sealed record DatabaseColumn([property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("type")] string Type, [property: JsonPropertyName("primaryKey")] int PrimaryKey);
public sealed record DatabaseCoverage(int Tables, int Scanned, int? Next, string? StoppedAt = null,
    string? Reason = null, bool Truncated = false);
public sealed record DatabasePage(Dictionary<string, object?>[] Items, DatabaseCoverage Coverage);

public static class DatabaseInspection
{
    private sealed record DatabaseTable(string Name, DatabaseColumn[] Columns, bool WithoutRowid);

    public const int MaxBytes = 64 * 1024 * 1024;
    private const int MaxRows = 500_000;
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static readonly Lazy<bool> Runtime = new(() =>
    {
        Batteries_V2.Init();
        return true;
    });

    public static bool Supports(string path) =>
        Path.GetExtension(path).ToLowerInvariant() is ".db" or ".db3" or ".sqlite" or ".sqlite3";

    public static (string? Column, HashSet<string> Values) Validate(DatabaseOptions options, int position, int limit)
    {
        if (options.FindBlob is "" or { Length: > 256 } ||
            options.FindBlob != null && (options.Find != null || options.Where != null || options.BlobStrings) ||
            limit is < 1 or > 100 || position < 0 || options.Table is "" || options.Find is "" or { Length: > 256 } ||
            options.Columns is { Length: 0 or > 16 } || options.Columns?.Any(string.IsNullOrEmpty) == true ||
            options.Where != null && (options.Where.Length == 0 || options.Find != null) ||
            options.Table == null && (options.Where != null || options.BlobStrings || options.Columns != null && options.Find == null && options.FindBlob == null))
            throw new SelectionError("invalid_argument");

        string? column = null;
        var values = new HashSet<string>(StringComparer.Ordinal);
        foreach (var filter in options.Where ?? [])
        {
            var separator = filter.IndexOf('=');
            if (separator <= 0 || filter.Length > 1024)
                throw new SelectionError("invalid_argument");
            column ??= filter[..separator];
            if (column != filter[..separator]) throw new SelectionError("invalid_argument");
            values.Add(filter[(separator + 1)..]);
        }

        return (column, values);
    }

    public static DatabasePage Read(GameFile file, DatabaseOptions options, int position, int limit,
        CancellationToken cancellation = default, bool snippets = false)
    {
        if (!Supports(file.Path) || file.IsUePackage) throw new SelectionError("unsupported");
        if (file.Size > MaxBytes) throw new SelectionError("database_too_large");
        if (file.Size < 100) throw new SelectionError("decode_failed");
        var (column, values) = Validate(options, position, limit);

        cancellation.ThrowIfCancellationRequested();
        var image = file.Read();
        if (image.Length != file.Size || !image.AsSpan().StartsWith("SQLite format 3\0"u8))
            throw new SelectionError("decode_failed");
        // A mounted file has no companion WAL. Never ask SQLite to resolve a sidecar.
        if (image[18] != 1 || image[19] != 1) throw new SelectionError("unsupported");
        _ = Runtime.Value;
        var pinned = GCHandle.Alloc(image, GCHandleType.Pinned);
        try
        {
            var status = sqlite3_open(":memory:", out var connection);
            using var db = connection;
            Check(status);
            Check(sqlite3_deserialize(db, "main", pinned.AddrOfPinnedObject(), image.Length, image.Length, SQLITE_DESERIALIZE_READONLY));
            Check(sqlite3_db_config(db, SQLITE_DBCONFIG_DEFENSIVE, 1, out _));
            Check(sqlite3_db_config(db, SQLITE_DBCONFIG_TRUSTED_SCHEMA, 0, out _));
            sqlite3_limit(db, SQLITE_LIMIT_LENGTH, 8 * 1024 * 1024);
            sqlite3_limit(db, SQLITE_LIMIT_COLUMN, 128);
            sqlite3_limit(db, SQLITE_LIMIT_ATTACHED, 0);
            sqlite3_limit(db, SQLITE_LIMIT_EXPR_DEPTH, 64);
            sqlite3_limit(db, SQLITE_LIMIT_SQL_LENGTH, 128 * 1024);
            Check(sqlite3_exec(db, "PRAGMA temp_store=MEMORY; PRAGMA query_only=ON; PRAGMA cell_size_check=ON;"));
            var budget = 30_000;
            sqlite3_progress_handler(db, 1000, _ => cancellation.IsCancellationRequested || --budget <= 0 ? 1 : 0, null);
            return Inspect(db, options, column, values, position, limit, cancellation, snippets);
        }
        finally { pinned.Free(); }
    }

    private static void Check(int code)
    {
        if (code == SQLITE_OK) return;
        throw new SelectionError(code is SQLITE_TOOBIG or SQLITE_INTERRUPT ? "unsupported" : "decode_failed");
    }

    private static sqlite3_stmt Prepare(sqlite3 db, string sql)
    {
        Check(sqlite3_prepare_v2(db, sql, out var statement));
        return statement;
    }

    private static bool Step(sqlite3_stmt statement, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var code = sqlite3_step(statement);
        if (code == SQLITE_ROW) return true;
        if (code == SQLITE_INTERRUPT) token.ThrowIfCancellationRequested();
        if (code != SQLITE_DONE) Check(code);
        return false;
    }

    private static string Quote(string identifier) => "\"" + identifier.Replace("\"", "\"\"") + "\"";

    // Convert UTF-16 databases to UTF-8 before taking a length-aware view, including embedded NULs.
    private static ReadOnlySpan<byte> TextBytes(sqlite3_stmt statement, int column)
    {
        _ = sqlite3_column_text(statement, column);
        return sqlite3_column_blob(statement, column);
    }

    private static string Name(sqlite3_stmt statement, int column)
    {
        var bytes = TextBytes(statement, column);
        if (bytes.Length > 256 || bytes.Contains((byte)0)) throw new SelectionError("unsupported");
        return Utf8.GetString(bytes);
    }

    private static DatabaseTable[] Schema(sqlite3 db, CancellationToken token)
    {
        using var tables = Prepare(db, "PRAGMA main.table_list");
        var result = new List<DatabaseTable>();
        var count = 0;
        while (Step(tables, token))
        {
            if (Name(tables, 0) != "main" || Name(tables, 2) != "table") continue;
            var name = Name(tables, 1);
            if (name.StartsWith("sqlite_", StringComparison.OrdinalIgnoreCase)) continue;
            if (result.Count == 256) throw new SelectionError("unsupported");
            using var fields = Prepare(db, $"PRAGMA main.table_xinfo({Quote(name)})");
            var columns = new List<DatabaseColumn>();
            while (Step(fields, token))
            {
                // Only stored, ordinary columns. Generated expressions are untrusted.
                if (sqlite3_column_int(fields, 6) != 0) continue;
                if (++count > 4096) throw new SelectionError("unsupported");
                columns.Add(new(Name(fields, 1), Name(fields, 2), sqlite3_column_int(fields, 5)));
            }
            result.Add(new(name, columns.ToArray(), sqlite3_column_int(tables, 4) != 0));
        }
        return result.OrderBy(t => t.Name, StringComparer.Ordinal).ToArray();
    }

    private static DatabasePage Inspect(sqlite3 db, DatabaseOptions query, string? column, HashSet<string> filterValues,
        int position, int limit, CancellationToken token, bool snippets)
    {
        var tables = Schema(db, token);
        if (query.Table != null)
            tables = [tables.SingleOrDefault(t => t.Name == query.Table) ?? throw new SelectionError("not_found")];
        if (query.Table == null && query.Find == null && query.FindBlob == null)
        {
            if (position > 0 && position >= tables.Length) throw new SelectionError("invalid_cursor");
            var rows = tables.Skip(position).Take(limit).Select(t => new Dictionary<string, object?>
                { ["table"] = t.Name, ["columns"] = t.Columns, ["withoutRowid"] = t.WithoutRowid }).ToArray();
            var end = position + rows.Length;
            return new(rows, new(tables.Length, rows.Length, end < tables.Length ? end : null));
        }

        var needle = query.FindBlob == null ? null : Encoding.UTF8.GetBytes(query.FindBlob);
        var names = query.Columns;
        if (names != null && (names.Distinct(StringComparer.Ordinal).Count() != names.Length ||
            names.Any(n => !tables.Any(t => t.Columns.Any(c => c.Name == n)))))
            throw new SelectionError("invalid_field");
        if (names != null) tables = tables.Where(t => t.Columns.Any(c => names.Contains(c.Name))).ToArray();
        var items = new List<Dictionary<string, object?>>();
        var scanned = 0;
        var ordinal = 0;
        long bytes = 0;
        var truncated = false;
        foreach (var table in tables)
        {
            var columns = table.Columns.Select(c => c.Name).Where(n => names == null || names.Contains(n)).ToArray();
            if (columns.Length == 0) continue;
            if (names != null) columns = names.Where(columns.Contains).ToArray();
            if (column != null && !table.Columns.Any(c => c.Name == column)) throw new SelectionError("invalid_field");
            var filterIndex = column == null ? -1 : Array.IndexOf(columns, column);
            var projection = columns.Take(16).ToArray();
            var missingColumns = projection.Length < columns.Length;
            if (column != null && filterIndex < 0)
            {
                filterIndex = columns.Length;
                columns = [.. columns, column];
            }
            // The immutable primary b-tree gives rowid or WITHOUT ROWID primary-key order.
            // Only identifiers from table_xinfo enter the statement. Values are compared as data.
            var sql = $"SELECT {string.Join(",", columns.Select(Quote))} FROM main.{Quote(table.Name)} NOT INDEXED";
            using var statement = Prepare(db, sql);
            while (Step(statement, token))
            {
                if (ordinal < position) { ordinal++; continue; }
                if (items.Count == limit || scanned == MaxRows || bytes >= 128L * 1024 * 1024)
                    return new(items.ToArray(), new(tables.Length, scanned, ordinal, table.Name,
                        items.Count == limit ? "page" : "budget", truncated));
                scanned++;
                ordinal++;
                if (column != null && !EqualsValue(statement, filterIndex, filterValues, ref bytes))
                    continue;
                if (needle != null)
                {
                    var hits = new List<object>();
                    for (var i = 0; i < columns.Length; i++)
                    {
                        if (sqlite3_column_type(statement, i) != SQLITE_BLOB) continue;
                        var blob = sqlite3_column_blob(statement, i);
                        bytes += blob.Length;
                        var start = 0;
                        while (start <= blob.Length - needle.Length)
                        {
                            var relative = blob[start..].IndexOf(needle);
                            if (relative < 0) break;
                            if (hits.Count == 8) { truncated = true; break; }
                            var offset = start + relative;
                            var contextOffset = Math.Max(0, offset - 16);
                            var end = Math.Min(blob.Length, offset + needle.Length + 16);
                            hits.Add(new { column = columns[i], offset, contextOffset,
                                hex = Convert.ToHexString(blob[contextOffset..end]) });
                            start = offset + 1;
                        }
                    }
                    if (hits.Count > 0)
                        items.Add(new() { ["table"] = table.Name, ["row"] = ordinal - 1, ["blobMatches"] = hits });
                    continue;
                }
                List<string>? matches = null;
                if (query.Find != null)
                {
                    Dictionary<string, string>? excerpts = snippets ? new() : null;
                    for (var i = 0; i < columns.Length; i++)
                    {
                        if (sqlite3_column_type(statement, i) != SQLITE_TEXT) continue;
                        var text = Text(statement, i, ref bytes);
                        var at = text.IndexOf(query.Find, StringComparison.OrdinalIgnoreCase);
                        if (at < 0) continue;
                        (matches ??= []).Add(columns[i]);
                        if (excerpts is { Count: < 4 })
                        {
                            var start = Math.Max(0, at - 32);
                            var end = Math.Min(text.Length, at + query.Find.Length + 32);
                            if (char.IsLowSurrogate(text[start])) start--;
                            if (char.IsHighSurrogate(text[end - 1])) end++;
                            excerpts.Add(columns[i], text[start..end]);
                        }
                    }
                    if (matches == null) continue;
                    if (excerpts != null)
                    {
                        items.Add(new() { ["table"] = table.Name, ["row"] = ordinal - 1,
                            ["matches"] = matches, ["snippets"] = excerpts });
                        continue;
                    }
                }
                var values = new Dictionary<string, object?>();
                for (var i = 0; i < projection.Length; i++)
                    values.Add(projection[i], Preview(statement, i, query.BlobStrings, ref truncated));
                truncated |= missingColumns;
                var row = new Dictionary<string, object?> { ["table"] = table.Name, ["row"] = ordinal - 1, ["values"] = values };
                if (query.Find != null) row["matches"] = matches;
                items.Add(row);
            }
        }
        if (position > 0 && position >= ordinal) throw new SelectionError("invalid_cursor");
        return new(items.ToArray(), new(tables.Length, scanned, null, Truncated: truncated));
    }

    private static string Text(sqlite3_stmt statement, int i, ref long bytes)
    {
        var data = TextBytes(statement, i);
        bytes += data.Length;
        return Utf8.GetString(data);
    }

    private static bool EqualsValue(sqlite3_stmt statement, int index, HashSet<string> expected, ref long bytes) =>
        sqlite3_column_type(statement, index) switch
        {
            SQLITE_TEXT => expected.Contains(Text(statement, index, ref bytes)),
            SQLITE_INTEGER => expected.Contains(sqlite3_column_int64(statement, index).ToString(CultureInfo.InvariantCulture)),
            SQLITE_FLOAT => expected.Contains(sqlite3_column_double(statement, index).ToString("R", CultureInfo.InvariantCulture)),
            _ => false
        };

    private static object? Preview(sqlite3_stmt statement, int i, bool strings, ref bool truncated)
    {
        switch (sqlite3_column_type(statement, i))
        {
            case SQLITE_NULL: return null;
            case SQLITE_INTEGER: return sqlite3_column_int64(statement, i);
            case SQLITE_FLOAT:
                var number = sqlite3_column_double(statement, i);
                return double.IsFinite(number) ? number : number.ToString(CultureInfo.InvariantCulture);
            case SQLITE_TEXT:
                var data = TextBytes(statement, i);
                var text = Encoding.UTF8.GetString(data[..Math.Min(data.Length, 1024)]);
                var slice = Inspection.Slice(text, 0, 256);
                if (slice.Next == null && data.Length <= 1024) return slice.Text;
                truncated = true;
                return new { text = slice.Text, truncated = true, bytes = data.Length };
            default:
                var blob = sqlite3_column_blob(statement, i);
                var length = Math.Min(blob.Length, 64);
                truncated |= blob.Length > length;
                return new { bytes = blob.Length, hex = Convert.ToHexString(blob[..length]), truncated = blob.Length > length,
                    heuristicStrings = strings ? Strings(blob) : null };
        }
    }

    private static object[] Strings(ReadOnlySpan<byte> blob)
    {
        var data = blob[..Math.Min(1024, blob.Length)];
        var result = new List<object>();
        var start = 0;
        var end = 0;
        var count = 0;
        for (var i = 0; result.Count < 8;)
        {
            var status = Rune.DecodeFromUtf8(data[i..], out var rune, out var consumed);
            if (status == OperationStatus.Done && Rune.GetUnicodeCategory(rune) is not
                (UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator or
                 UnicodeCategory.ParagraphSeparator or UnicodeCategory.OtherNotAssigned or UnicodeCategory.PrivateUse))
            {
                i += consumed;
                if (++count <= 64) end = i;
                continue;
            }

            // A partial scalar at the scan boundary is not evidence of a terminator.
            var boundary = status == OperationStatus.NeedMoreData;
            if (i - start >= 4)
                result.Add(new { offset = start, text = Utf8.GetString(data[start..end]),
                    truncated = count > 64 || boundary && data.Length < blob.Length });
            if (boundary) break;
            i += consumed;
            start = i;
            count = 0;
        }
        return result.ToArray();
    }
}
