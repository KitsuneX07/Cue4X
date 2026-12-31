using CUE4Parse;
using CUE4Parse.UE4.Assets;
using CUE4Parse.UE4.Assets.Exports.Engine;
using CUE4Parse.UE4.Assets.Exports.Internationalization;

namespace Cue4X.Core;

public sealed record TextHit(string Source, string Context, string? At, int? Index, int? Offset = null);

public sealed class TextScan(string query, CancellationToken token, int skipNodes = 0)
{
    private bool replay;
    public int Visited { get; private set; }
    public int Matches { get; private set; }
    public int Unsupported { get; private set; }
    public string? Limit { get; private set; }

    public void Read(IPackage package, int slot, ResourceId id, Action<TextHit> emit)
    {
        // The parser otherwise returns partially deserialized exports as successes.
        var previous = Globals.FatalObjectSerializationErrors;
        try
        {
            Globals.FatalObjectSerializationErrors = true;
            var obj = Inspection.Decode(package, slot);
            Visit(Inspection.Properties("", null, obj.ExportType, obj.Properties, id), emit);
            if (Limit != null) return;
            var index = 0;
            switch (obj)
            {
                case UStringTable strings when strings.StringTable?.KeysToEntries != null:
                    foreach (var pair in strings.StringTable.KeysToEntries)
                    {
                        if (!Step()) break;
                        Match(pair.Key, "stringTable.key", null, index, emit);
                        Match(pair.Value, "stringTable.value", null, index++, emit);
                    }
                    break;
                case UDataTable data when data.RowMap != null:
                    foreach (var row in data.RowMap)
                    {
                        if (!Step()) break;
                        Match(row.Key.Text, "dataTable.name", null, index, emit);
                        Visit(Inspection.Properties("", null, "row", row.Value.Properties, id), emit, index++);
                    }
                    break;
                default:
                    if (obj.ExportType is "DataTable" or "StringTable") Unsupported++;
                    break;
            }
        }
        finally
        {
            Globals.FatalObjectSerializationErrors = previous;
        }
    }

    public static bool Candidate(CUE4Parse.FileProvider.Objects.GameFile file) => Standalone.Searchable(file);

    public void ReadFile(CUE4Parse.FileProvider.Objects.GameFile file, Action<TextHit> emit)
    {
        token.ThrowIfCancellationRequested();
        var root = Standalone.Open(file);
        var extension = file.Extension.ToLowerInvariant();
        void Walk(Inspection node, int depth)
        {
            if (!Step()) return;
            if (node.Children is { } children)
            {
                if (depth >= 32 && children.Count > 0) Limit = "depth";
                for (var i = 0; i < children.Count && Limit == null; i++)
                    Walk(children[i], depth + 1);
            }
            else if (node.Value is string value)
            {
                var source = extension switch
                {
                    "locres" or "locmeta" => $"{extension}.{node.Name ?? "compiledCultures"}",
                    "json" => "json.string",
                    _ => "text"
                };
                Match(value, source, node.At, null, emit);
            }
        }
        Walk(root, 0);
    }

    private bool Step()
    {
        token.ThrowIfCancellationRequested();
        if (Limit != null) return false;
        // Re-enter the current tree without counting or emitting its visited prefix.
        replay = skipNodes > 0;
        if (replay)
        {
            skipNodes--;
            return true;
        }
        if (Visited == 100000)
        {
            Limit = "nodes";
            return false;
        }
        Visited++;
        return true;
    }

    internal void Visit(Inspection node, Action<TextHit> emit, int? row = null, int depth = 0)
    {
        if (node.Children is { } children)
        {
            if (depth >= 32 && children.Count > 0) Limit = "depth";
            for (var i = 0; i < children.Count && Step(); i++)
                Visit(children[i], emit, row, depth + 1);
        }
        else if (node.Value is string value && !node.NumericDisplay)
            Match(value, row == null ? "property" : "dataTable.field", node.At, row, emit);
        else if (!replay && node.Value is UnsupportedValue)
            Unsupported++;
    }

    private void Match(string value, string source, string? at, int? index, Action<TextHit> emit)
    {
        if (replay) return;
        var start = value.IndexOf(query, StringComparison.OrdinalIgnoreCase);
        if (start < 0) return;
        Matches++;
        int? offset = source == "text" ? System.Text.Encoding.UTF32.GetByteCount(value.AsSpan(0, start)) / 4 : null;
        var left = Math.Max(0, start - 24);
        if (left > 0 && char.IsLowSurrogate(value[left])) left--;
        var (snippet, next) = Inspection.Slice(value[left..Math.Min(value.Length, left + 256)], 0, 96);
        emit(new(source, (left > 0 ? "…" : "") + snippet + (next != null ? "…" : ""), at, index, offset));
    }
}

internal sealed record UnsupportedValue(string? structType = null)
{
    public string reason => "unsupported";
}
