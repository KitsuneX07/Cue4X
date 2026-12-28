using System.Text.Json;
using System.Text.Json.Serialization;
using Cue4X.Core;

namespace Cue4X.Cli;

internal sealed record ScanPosition(int Input, int Slot, int Nodes)
{
    public string Suffix() => $"/{Input}/{Slot}/{Nodes}";
}

internal sealed record ScanCoverage(int Packages, int Exports, int Failed, bool Truncated)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ScanPosition? Resume { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Hint { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TextCoverage? Text { get; init; }
    public bool Incomplete => Failed > 0 || Truncated || Text is { Unsupported: > 0 };
    public static readonly object Shape = new { packages = "integer", exports = "integer", failed = "integer", truncated = "boolean", incomplete = "boolean", resume = "optional zero-based input, slot and skipped nodes at a budget stop", hint = "optional scope guidance", text = new { visited = "integer", matches = "integer", unsupported = "integer", mappingRequired = "integer", files = "integer", fileBytes = "integer", limit = "files|fileBytes|packages|exports|nodes|depth|null" } };
}

internal sealed record TextCoverage(int Visited, int Matches, int Unsupported, int MappingRequired, string? Limit, int Files, long FileBytes);

internal sealed record ScanOptions(string? Mode, string? Type, string? Property, string? Value, string? Group)
{
    public bool Valid(string kind, string directory, string query)
    {
        if (Group is "directory" or "size")
            return kind is "package" or "file" && Mode == null && Type == null && Property == null && Value == null;
        if (Mode == "text")
            return kind is "package" or "file" or "all" && Type != "" && (Type == null || kind != "file") &&
                query.Length > 0 && Group == null && Property == null && Value == null;
        if (kind != "package" || directory.Length + query.Length == 0 || Type == "" ||
            Group is not (null or "type")) return false;
        if (Mode == "exports") return Property == null && Value == null;
        return Mode == "properties" && !string.IsNullOrEmpty(Property) && Group == null;
    }

    public bool ValidValue()
    {
        if (Value == null) return true;
        try
        {
            return JsonSerializer.Deserialize<JsonElement>(Value).ValueKind is not (JsonValueKind.Array or JsonValueKind.Object);
        }
        catch (JsonException) { return false; }
    }

    public Search.Page Run(Search.Filter filter, GameMount mount, ResourceIndex index,
        CancellationToken token, Action<int>? progress)
    {
        var groups = new SortedDictionary<string, (long Count, long Bytes)>(StringComparer.Ordinal);
        var rows = new List<Search.Row>();
        var remaining = filter.Offset;
        var files = 0;
        long fileBytes = 0;
        string? fileLimit = null;
        var packages = 0;
        var exports = 0;
        var failed = 0;
        var truncated = false;
        var start = filter.Resume ?? new ScanPosition(0, 0, 0);
        var text = Mode == "text" ? new TextScan(filter.Query, token, start.Nodes) : null;
        var input = -1;
        var slot = 0;
        var nodes = 0;
        var sqlite = false;
        var mappingRequired = 0;
        var expected = Value == null ? default : JsonSerializer.Deserialize<JsonElement>(Value);

        void Failure(Exception error)
        {
            failed++;
            if (error is SelectionError { Code: "mapping_required" } or CUE4Parse.UE4.Exceptions.MappingException)
                mappingRequired++;
        }

        void Add(string key, long bytes)
        {
            if (!groups.TryGetValue(key, out var total) && groups.Count >= 10000)
            {
                truncated = true;
                return;
            }
            groups[key] = (total.Count + 1, total.Bytes + bytes);
        }

        void Hit(ResourceId id, string type, string? at, TextHit? hit = null)
        {
            if (remaining > 0) remaining--;
            else if (rows.Count <= filter.Size)
                rows.Add(new(id.ToString(), id.Path, "object", type, at, Hit: hit));
        }

        void MatchTags(CUE4Parse.UE4.Assets.IPackage package, int i, ResourceId objectId, string type)
        {
            var tags = Inspection.Tags(package, i);
            if (tags.Count > 4096)
            {
                failed++;
                return;
            }
            for (var j = 0; j < tags.Count; j++)
            {
                token.ThrowIfCancellationRequested();
                var property = tags[j];
                if (property.Name.Text != Property) continue;
                var at = $"/{j}";
                if (Value != null)
                {
                    var tag = Inspection.Read(at, Property, property.PropertyType.Text, property.Tag, objectId);
                    if (tag.Children != null || tag.Value != null && !tag.Value.GetType().IsPrimitive && tag.Value is not string)
                    {
                        failed++;
                        continue;
                    }
                    if (!JsonElement.DeepEquals(expected, JsonSerializer.SerializeToElement(tag.Value))) continue;
                }
                Hit(objectId, type, at);
            }
        }

        foreach (var row in filter.Compile().Find(index, token))
        {
            if (row.Id is not { } id) continue;
            if (++input < start.Input) continue;
            slot = input == start.Input ? start.Slot : 0;
            nodes = input == start.Input ? start.Nodes : 0;
            var target = index.Resolve(id.ToString());
            if (Mode == null)
            {
                var bytes = target.File.Size;
                var key = Group == "directory" ? row.Path[..Math.Max(0, row.Path.LastIndexOf('/'))] :
                    bytes < 1024 ? "<1KiB" : bytes < 1048576 ? "1KiB..<1MiB" : ">=1MiB";
                Add(key, bytes);
                if (truncated) break;
                continue;
            }
            if (text != null && !id.IsPackage)
            {
                var file = target.File;
                if (!TextScan.Candidate(file))
                {
                    sqlite |= DatabaseInspection.Supports(file.Path);
                    continue;
                }
                if (files == 100 || file.Size is >= 0 and <= 8388608 && fileBytes + file.Size > 33554432)
                {
                    fileLimit = files == 100 ? "files" : "fileBytes";
                    truncated = true;
                    break;
                }
                files++;
                var before = text.Visited;
                try
                {
                    if (file.Size is >= 0 and <= 8388608) fileBytes += file.Size;
                    text.ReadFile(file, hit =>
                    {
                        if (remaining > 0) remaining--;
                        else if (rows.Count <= filter.Size)
                            rows.Add(new(id.ToString(), id.Path, "file", At: hit.At, Hit: hit));
                    });
                }
                catch (Exception ex) when (ex is not OperationCanceledException) { Failure(ex); }
                progress?.Invoke(packages + files);
                if (text.Limit == null) continue;
                nodes += text.Visited - before;
                truncated = true;
                break;
            }
            if (packages == 100)
            {
                truncated = true;
                break;
            }
            packages++;
            try
            {
                var package = Inspection.Load(mount, target);
                var slots = Inspection.Describe(package, id, null).Children!;
                for (var i = slot; i < slots.Count; i++)
                {
                    if (slot != i) nodes = 0;
                    slot = i;
                    token.ThrowIfCancellationRequested();
                    if (exports == 10000)
                    {
                        truncated = true;
                        break;
                    }
                    exports++;
                    try
                    {
                        var type = slots[i].Type;
                        if (string.IsNullOrEmpty(type))
                        {
                            failed++;
                            continue;
                        }
                        if (Type != null && type != Type) continue;
                        if (text != null)
                        {
                            var objectId = id.Object(i);
                            var before = text.Visited;
                            text.Read(package, i, objectId, hit => Hit(objectId, type, hit.At, hit));
                            if (text.Limit != null)
                            {
                                nodes += text.Visited - before;
                                truncated = true;
                                break;
                            }
                        }
                        else if (Group == "type") Add(type, 0);
                        else if (Property == null) Hit(id.Object(i), type, null);
                        else MatchTags(package, i, id.Object(i), type);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException) { Failure(ex); }
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { Failure(ex); }
            progress?.Invoke(packages + files);
            if (truncated) break;
        }
        if (Group != null)
            rows.AddRange(groups.Skip(filter.Offset).Take(filter.Size + 1).Select(pair =>
                new Search.Row(null, pair.Key, "group", Count: pair.Value.Count, Bytes: Mode == null ? pair.Value.Bytes : null)));
        return new(rows.ToArray(), index.Conflicts.Count, index.Conflicts.FirstOrDefault()?.Path,
            new(packages, exports, failed, truncated)
            {
                Resume = text != null && truncated && text.Limit != "depth" ? new(input, slot, nodes) : null,
                Hint = sqlite ? "SQLite excluded. Use inspect ID --find TEXT or inspect --ids-file FILE --find TEXT." :
                    text != null && files + packages == 0 ? "No searchable inputs in scope. Check --kind, --under and --ext." : null,
                Text = text == null ? null : new(text.Visited, text.Matches, text.Unsupported, mappingRequired,
                    text.Limit ?? fileLimit ?? (truncated ? exports == 10000 ? "exports" : "packages" : null), files, fileBytes)
            }, Start: filter.Resume);
    }
}
