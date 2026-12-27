using CUE4Parse.FileProvider;
using CUE4Parse.FileProvider.Objects;
using CUE4Parse.UE4.VirtualFileSystem;

namespace Cue4X.Core;

public sealed record ResourceEntry(ResourceId Id, GameFile File);
public sealed record SourceConflict(string Path, IReadOnlyList<string> Sources);
public sealed record Selection(GameFile File, int? Slot);
public sealed record PathCheck(string Input, string Status, string? Path = null, string? Id = null,
    string? Kind = null, IReadOnlyList<string>? Sources = null);

public sealed class ResourceIndex
{
    private readonly Dictionary<string, ResourceEntry> entries;
    private readonly Dictionary<string, SourceConflict> conflicts;
    public string Version { get; }
    public IReadOnlyList<ResourceEntry> Entries { get; }
    public IReadOnlyList<SourceConflict> Conflicts { get; }

    public ResourceIndex(GameMount mount) : this(mount.Info.Version, mount.Provider, mount.Conflicts) { }

    public ResourceIndex(string version, IFileProvider provider) : this(version, provider, []) { }

    private ResourceIndex(string version, IFileProvider provider, IEnumerable<SourceConflict> rejected)
    {
        if (!ResourceId.ValidVersion(version))
            throw new SelectionError("invalid_argument");
        Version = version;
        entries = new(provider.PathComparer);
        conflicts = new(provider.PathComparer);
        foreach (var conflict in rejected) conflicts.Add(conflict.Path, conflict);
        var visible = provider.Files.Values.Where(file => !file.IsUePackagePayload);
        foreach (var group in visible.GroupBy(file => file.Path, provider.PathComparer))
        {
            if (group.Count() == 1)
            {
                Add(group.First());
                continue;
            }
            var highest = group.Max(Order);
            var winners = group.Where(file => Order(file) == highest).Distinct().ToArray();
            if (winners.Length > 1)
            {
                var path = winners.Select(file => file.Path).Min(StringComparer.Ordinal)!;
                var sources = winners.Select(file => file is VfsEntry entry ? entry.Vfs.Name : file.Path)
                    .Order(StringComparer.Ordinal).ToArray();
                conflicts.Add(path, new SourceConflict(path, sources));
                continue;
            }
            Add(winners[0]);
        }
        Entries = entries.Values.OrderBy(entry => entry.Id.Path, StringComparer.Ordinal).ToArray();
        Conflicts = conflicts.Values.OrderBy(item => item.Path, StringComparer.Ordinal).ToArray();
    }

    private void Add(GameFile file)
    {
        var id = new ResourceId(Version, file.Path, file.IsUePackage);
        entries.Add(file.Path, new ResourceEntry(id, file));
    }

    internal static long Order(GameFile file) => file is VfsEntry entry ? entry.Vfs.ReadOrder : 0;

    public void ValidateCursorVersion(string version)
    {
        if (!ResourceId.ValidVersion(version))
            throw new SelectionError("invalid_cursor");
        if (version != Version)
            throw new SelectionError("stale_cursor") { MountChange = new(version, Version) };
    }

    public PathCheck[] CheckPaths(IEnumerable<string> paths, bool partial, CancellationToken cancellation = default)
    {
        var results = new List<PathCheck>();
        var missing = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in paths)
        {
            if (!ResourceId.ValidPath(path))
                results.Add(new(path, "invalid_argument"));
            else if (conflicts.TryGetValue(path, out var conflict))
                results.Add(new(path, "ambiguous_source", conflict.Path, Sources: conflict.Sources));
            else if (entries.TryGetValue(path, out var row) && row.Id.Path == path)
                results.Add(new(path, "found", path, row.Id.ToString(), row.Id.IsPackage ? "package" : "file"));
            else
            {
                results.Add(new(path, partial ? "unknown" : "not_found"));
                missing.TryAdd(path, null);
            }
        }
        if (missing.Count == 0) return results.ToArray();

        // Only keep case alternatives for this page. Two spellings cannot identify a unique candidate.
        foreach (var path in entries.Keys.Concat(conflicts.Keys))
        {
            cancellation.ThrowIfCancellationRequested();
            if (missing.TryGetValue(path, out var seen))
                missing[path] = seen == null && !conflicts.ContainsKey(path) ? path : "";
        }
        return results.Select(result =>
            result.Status is "not_found" or "unknown" && missing[result.Input] is { Length: > 0 } candidate
                ? result with { Status = "candidate", Path = candidate }
                : result).ToArray();
    }

    public Selection Resolve(string value)
    {
        var id = ResourceId.Parse(value);
        if (id.Version != Version)
            throw new SelectionError("stale_id") { MountChange = new(id.Version, Version) };
        if (conflicts.TryGetValue(id.Path, out var conflict))
            throw new SelectionError("ambiguous_source", conflict.Sources);
        if (!entries.TryGetValue(id.Path, out var entry) || entry.Id.Path != id.Path ||
            entry.Id.IsPackage != id.IsPackage)
            throw new SelectionError("not_found");
        return new Selection(entry.File, id.Slot);
    }

    public Selection ResolveObject(string value, Func<GameFile, int> exportCount)
    {
        var selection = Resolve(value);
        if (selection.Slot == null)
            throw new SelectionError("invalid_argument");
        if (selection.Slot >= exportCount(selection.File))
            throw new SelectionError("not_found");
        return selection;
    }
}
