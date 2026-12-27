using CUE4Parse.UE4.IO;
using CUE4Parse.FileProvider;
using CUE4Parse.FileProvider.Objects;
using CUE4Parse.UE4.IO.Objects;

namespace Cue4X.Core;

internal static class RawExport
{
    private static IEnumerable<GameFile> Part(IFileProvider provider, GameFile file)
    {
        yield return file;
        if (!file.IsUePackage) yield break;
        provider.Files.FindPayloads(file, out var exports, out var bulk, out var optional, true);
        if (exports != null) yield return exports;
        foreach (var payload in bulk.Concat(optional).OrderBy(item => item.Path, StringComparer.Ordinal))
            yield return payload;
    }

    internal static IEnumerable<GameFile> Members(IFileProvider provider, GameFile file)
    {
        var files = Part(provider, file);
        if (file is FIoStoreEntry entry && entry.IsUePackage &&
            provider.Files.TryGetOptionalSegmentPackage(entry.ChunkId.AsPackageId(), out var segment) &&
            segment is FIoStoreEntry)
            files = files.Concat(Part(provider, segment));
        return files;
    }

    internal static Func<Artifact>[] Plan(IFileProvider provider, ResourceIndex index, string[] ids,
        string directory, string root, bool overwrite, HashSet<string> paths, CancellationToken token, Dictionary<string, string> owners)
    {
        var plans = new List<(string Id, Output[] Members)>();
        foreach (var id in ids)
        {
            var selection = index.Resolve(id);
            if (selection.Slot != null || selection.File.IsUePackagePayload ||
                selection.File is FIoStoreEntry { IsOptionalSegmentPackage: true } or FIoStoreEntry { IsOptionalPackage: true })
                throw new SelectionError("invalid_argument");
            var members = new List<Output>();
            foreach (var file in Members(provider, selection.File))
            {
                var name = file.Name;
                if (string.IsNullOrWhiteSpace(name) || AssetExport.Unsafe(name, 255) || name.Contains('~') ||
                    name.Contains('\\') || name.Contains(':'))
                    throw new SelectionError("invalid_argument");
                var path = Path.Combine(directory, name);
                if (!owners.TryAdd(path, id)) throw new SelectionError("invalid_argument", [owners[path], id, path]);
                if (!paths.Add(path) || AssetExport.Linked(path)) throw new SelectionError("invalid_argument");
                members.Add(new Output(path, () => file.Read()));
            }
            plans.Add((id, members.ToArray()));
        }
        return plans.Select(plan => (Func<Artifact>)(() => Publish(plan.Id, plan.Members, directory, root, overwrite, token))).ToArray();
    }

    internal sealed record Output(string Path, Func<byte[]> Read, string Role = "companion", int? Mip = null, int? Slice = null, int? Index = null, string? Source = null);

    internal static Artifact Publish(string id, Output[] members, string directory, string root, bool overwrite, CancellationToken token)
    {
        var published = new List<MemberReceipt>();
        var staged = new List<string>();
        var target = directory;
        try
        {
            Directory.CreateDirectory(directory);
            AssetExport.CheckDirectory(directory, root);
            foreach (var member in members)
            {
                target = member.Path;
                if (Directory.Exists(member.Path)) throw new IOException();
                if (!overwrite && File.Exists(member.Path)) throw new SelectionError("output_exists");
            }
            foreach (var member in members)
            {
                token.ThrowIfCancellationRequested();
                var temp = Path.Combine(directory, Path.GetRandomFileName());
                using var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                staged.Add(temp);
                stream.Write(member.Read());
            }
            // Publish the primary last so a failed companion never commits a new primary.
            foreach (var i in Enumerable.Range(1, members.Length - 1).Append(0))
            {
                var path = members[i].Path;
                target = path;
                AssetExport.CheckDirectory(directory, root);
                if (AssetExport.Linked(path)) throw new IOException();
                var size = new FileInfo(staged[i]).Length;
                token.ThrowIfCancellationRequested();
                try { File.Move(staged[i], path, overwrite); }
                catch (IOException) when (!overwrite && File.Exists(path)) { throw new SelectionError("output_exists"); }
                staged[i] = "";
                published.Add(new MemberReceipt(i == 0 ? "primary" : members[i].Role, path, size, Index: members[i].Index, Mip: members[i].Mip, Slice: members[i].Slice, Source: members[i].Source));
            }
            var primary = published[^1];
            return new Artifact(id, true, primary.Path, primary.Bytes,
                Artifacts: published.Count == 1 && primary.Mip == null && primary.Source == null ? null : [primary, .. published.SkipLast(1)]);
        }
        catch (Exception error)
        {
            var hint = error switch
            {
                PathTooLongException => $"Path too long at {target}. Shorten --output or the mounted path.",
                SelectionError { Code: "output_exists" } => $"File {target} exists. Choose a fresh --output or use --overwrite.",
                _ => null
            };
            return new Artifact(id, false, Hint: hint, Code: error is OperationCanceledException ? "canceled" : error is SelectionError failure ? failure.Code : "io_error",
                Artifacts: published.Count == 0 ? null : published.ToArray());
        }
        finally
        {
            foreach (var path in staged)
            {
                if (path.Length == 0) continue;
                try { File.Delete(path); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }
}
