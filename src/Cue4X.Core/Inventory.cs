using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Cue4X.Core;

public sealed record Inventory(int Format, string Scope, string[] Sources, string Version, Inventory.Entry[] Entries, string Checksum)
{
    public sealed record Entry(string Path, string Digest);
    public sealed record Change(string Path, string ChangeType, string? CurrentId);

    private static readonly JsonSerializerOptions Strict = new()
    {
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow
    };

    private string ComputeChecksum() =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { Format, Scope, Sources, Version, Entries })));

    public static Inventory Load(string file)
    {
        try
        {
            using var input = File.OpenRead(file);
            var data = JsonSerializer.Deserialize<Inventory>(input, Strict);
            if (data is not { Format: 1, Scope: not null, Sources: not null, Version: not null, Entries: not null } ||
                !ResourceId.ValidVersion(data.Scope) || data.Sources.Any(value => value == null || !ResourceId.ValidVersion(value)) ||
                !ResourceId.ValidVersion(data.Version) || data.ComputeChecksum() != data.Checksum)
                throw new SelectionError("invalid_snapshot");
            string? last = null;
            foreach (var row in data.Entries)
            {
                if (row is not { Path: not null, Digest: not null } || !ResourceId.ValidPath(row.Path) ||
                    !ResourceId.ValidVersion(row.Digest) || string.CompareOrdinal(last, row.Path) >= 0)
                    throw new SelectionError("invalid_snapshot");
                last = row.Path;
            }
            return data;
        }
        catch (JsonException) { throw new SelectionError("invalid_snapshot"); }
    }

    public static void CheckOutput(string file, string root)
    {
        AssetExport.CheckDirectory(Path.GetDirectoryName(file)!, root);
        for (var source = new DirectoryInfo(root); source != null; source = source.Parent)
            if (AssetExport.Linked(source.FullName) || source.Name.Contains('~'))
                throw new SelectionError("invalid_argument");
        if (Path.GetFileName(file).Contains('~') || AssetExport.Unsafe(Path.GetFileName(file)) || AssetExport.Linked(file))
            throw new SelectionError("invalid_argument");
        if (File.Exists(file) || Directory.Exists(file)) throw new SelectionError("output_exists");
    }

    public void Save(string file, string root, CancellationToken token)
    {
        CheckOutput(file, root);
        var temporary = Path.Combine(Path.GetDirectoryName(file)!, Path.GetRandomFileName());
        var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        try
        {
            using (output) JsonSerializer.Serialize(output, this);
            token.ThrowIfCancellationRequested();
            CheckOutput(file, root);
            File.Move(temporary, file);
        }
        catch
        {
            File.Delete(temporary);
            throw;
        }
    }

    public static Inventory Capture(GameMount mount, ResourceIndex index,
        CancellationToken token, Action<int> progress)
    {
        if (mount.Info.Partial) throw new SelectionError("partial");
        if (index.Conflicts.Count != 0) throw new SelectionError("ambiguous_source");
        var rows = new List<Entry>();
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var length = new byte[8];
        void Include(byte[] data)
        {
            BinaryPrimitives.WriteInt64LittleEndian(length, data.LongLength);
            hash.AppendData(length);
            const int block = 1024 * 1024;
            for (long start = 0; start < data.LongLength; start += block)
            {
                token.ThrowIfCancellationRequested();
                hash.AppendData(data, (int)start, (int)Math.Min(block, data.LongLength - start));
            }
        }

        foreach (var entry in index.Entries)
        {
            token.ThrowIfCancellationRequested();
            foreach (var member in RawExport.Members(mount.Provider, entry.File))
            {
                token.ThrowIfCancellationRequested();
                if (member.IsUePackagePayload && mount.Provider.Files.TryGetValues(member.Path, out var candidates) &&
                    candidates.Any(other => other != member && ResourceIndex.Order(other) == ResourceIndex.Order(member)))
                    throw new SelectionError("ambiguous_source");
                Include(Encoding.UTF8.GetBytes(member.Path));
                var bytes = member.Read();
                if (bytes.LongLength != member.Size) throw new SelectionError("io_error");
                Include(bytes);
            }
            rows.Add(new(entry.Id.Path, Convert.ToHexString(hash.GetHashAndReset())));
            progress(rows.Count);
        }
        var sources = mount.ArchiveNames.Select(name => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(name))))
            .Order(StringComparer.Ordinal).ToArray();
        var result = new Inventory(1, mount.Scope, sources, index.Version, rows.ToArray(), "");
        return result with { Checksum = result.ComputeChecksum() };
    }

    public IEnumerable<Change> Compare(Inventory after, ResourceIndex? current, CancellationToken token)
    {
        if (Scope != after.Scope) throw new SelectionError("incompatible_snapshot");
        var available = after.Sources.CountBy(name => name).ToDictionary();
        foreach (var (name, count) in Sources.CountBy(name => name))
            if (available.GetValueOrDefault(name) < count) throw new SelectionError("missing_source");
        int left = 0, right = 0;
        while (left < Entries.Length || right < after.Entries.Length)
        {
            token.ThrowIfCancellationRequested();
            var order = left == Entries.Length ? 1 : right == after.Entries.Length ? -1 :
                string.CompareOrdinal(Entries[left].Path, after.Entries[right].Path);
            if (order < 0)
            {
                yield return new(Entries[left++].Path, "removed", null);
                continue;
            }
            var item = after.Entries[right];
            var id = current?.Entries[right].Id.ToString();
            right++;
            if (order > 0) yield return new(item.Path, "added", id);
            else if (Entries[left++].Digest != item.Digest) yield return new(item.Path, "modified", id);
        }
    }
}
