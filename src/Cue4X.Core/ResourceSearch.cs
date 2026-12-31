using System.Text.RegularExpressions;

namespace Cue4X.Core;

public sealed record SearchRow(string Path, string Kind, ResourceId? Id);

public sealed class ResourceSearch
{
    private readonly string prefix;
    private readonly string kind;
    private readonly bool children;
    private readonly string? extension;
    private readonly Func<string, bool> matches;

    public ResourceSearch(string text, string under, string kind, bool children, string? extension, string mode)
    {
        if (under.Length > 0 && !ResourceId.ValidPath(under) ||
            kind is not ("package" or "file" or "directory" or "all") ||
            extension != null && (kind == "directory" || extension.TrimStart('.').Length == 0 ||
                extension.TrimStart('.').IndexOfAny(['.', '/', '\\']) >= 0))
            throw new ArgumentException();
        prefix = under.Length == 0 ? "" : under + "/";
        this.kind = kind;
        this.children = children;
        this.extension = extension == null ? null : "." + extension.TrimStart('.');
        if (mode == "literal")
        {
            matches = path => path.Contains(text, StringComparison.OrdinalIgnoreCase);
            return;
        }
        var pattern = mode switch
        {
            "glob" => @"\A" + Regex.Escape(text).Replace(@"\*", ".*").Replace(@"\?", ".") + @"\z",
            "regex" => text,
            _ => throw new ArgumentException()
        };
        var regex = new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant |
            RegexOptions.NonBacktracking, TimeSpan.FromMilliseconds(100));
        matches = regex.IsMatch;
    }

    public IEnumerable<SearchRow> Find(ResourceIndex index, CancellationToken cancellation = default)
    {
        var directories = new SortedSet<string>(StringComparer.Ordinal);
        if (kind is "directory" or "all" && extension == null)
        {
            foreach (var entry in index.Entries)
            {
                cancellation.ThrowIfCancellationRequested();
                var path = entry.Id.Path;
                if (!path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
                for (var end = path.IndexOf('/', prefix.Length); end >= 0; end = path.IndexOf('/', end + 1))
                {
                    directories.Add(path[..end]);
                    if (children) break;
                }
            }
        }

        using var folders = directories.GetEnumerator();
        var more = folders.MoveNext();
        foreach (var entry in index.Entries)
        {
            cancellation.ThrowIfCancellationRequested();
            var id = entry.Id;
            while (more && string.CompareOrdinal(folders.Current, id.Path) <= 0)
            {
                if (matches(folders.Current))
                    yield return new(folders.Current, "directory", null);
                more = folders.MoveNext();
            }
            if (MatchesEntry(id))
                yield return new(id.Path, id.IsPackage ? "package" : "file", id);
        }
    }

    // Scans consume indexed resources only, even when the requested kind is all.
    public IEnumerable<ResourceEntry> FindEntries(ResourceIndex index, CancellationToken cancellation)
    {
        foreach (var entry in index.Entries)
        {
            cancellation.ThrowIfCancellationRequested();
            if (MatchesEntry(entry.Id)) yield return entry;
        }
    }

    private bool MatchesEntry(ResourceId id)
    {
        var type = id.IsPackage ? "package" : "file";
        return (kind == type || kind == "all") && id.Path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            && (!children || id.Path.IndexOf('/', prefix.Length) < 0)
            && (extension == null || id.Path.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
            && matches(id.Path);
    }
}
