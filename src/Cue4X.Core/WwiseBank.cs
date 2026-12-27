using System.Buffers.Binary;
using CUE4Parse.FileProvider.Objects;

namespace Cue4X.Core;

// Follow the pinned WwiseReader layouts, retaining ordinals instead of keying by AudioPath.
internal sealed class WwiseBank : MediaBank
{
    private long scanned;
    private readonly WwiseLookup? lookup;
    internal readonly List<(uint Id, int Offset, uint? Folder, WwiseEvents Graph)> Banks = [];

    private readonly Dictionary<int, (WwiseEvents Graph, WwiseEvents.Node Root)> events = [];
    private readonly ResourceIndex? mount;
    private readonly bool inspect;
    private ILookup<string, WwiseEvents.Link>? streams;
    private readonly WwiseBank? streamOwner;
    private ILookup<string, WwiseEvents.Link>? mountedStreams;

    internal WwiseBank(GameFile file, WwiseBank owner) : base(file)
    {
        inspect = true;
        streamOwner = owner;
        Parse(file.Extension);
    }

    private IEnumerable<WwiseEvents.Link> MountedStreams(string id)
    {
        if (streamOwner != null) return streamOwner.MountedStreams(id);
        if (mount == null) return [];
        mountedStreams ??= mount.Entries.Where(row => row.Id.Path.EndsWith(".wem", StringComparison.OrdinalIgnoreCase))
            .Select(row => (Name: Path.GetFileNameWithoutExtension(row.Id.Path), Link: new WwiseEvents.Link("matched", fileId: row.Id.ToString())))
            .Concat(mount.Conflicts.Where(row => row.Path.EndsWith(".wem", StringComparison.OrdinalIgnoreCase))
                .Select(row => (Name: Path.GetFileNameWithoutExtension(row.Path), Link: new WwiseEvents.Link("ambiguous", path: row.Path))))
            .ToLookup(pair => pair.Name, pair => pair.Link);
        return mountedStreams[id];
    }
    private int records;
    internal int RecordCount => records;

    internal WwiseBank(GameFile file, ResourceIndex? index = null, bool crossBank = false, Inspection.Batch? batch = null) : base(file)
    {
        mount = index;
        streamOwner = batch?.Owner;
        inspect = index != null;
        Parse(file.Extension);
        if (crossBank) lookup = batch?.Lookup ?? new WwiseLookup(index!, file, this, batch != null);
        if (batch != null)
        {
            batch.Owner ??= this;
            batch.Lookup ??= lookup;
        }
    }

    internal WwiseBank(byte[] bytes) : base(bytes)
    {
        inspect = true;
        Parse("bnk");
    }

    private void Parse(string extension)
    {
        if (extension.Equals("pck", StringComparison.OrdinalIgnoreCase))
            Package();
        else
            Bank(0, data.Length, "bank");
    }

    internal override Inspection Page() => new("", null, "wwise", null, new Inspection.ChildrenList(Entries.Count, i =>
    {
        var entry = Entries[i];
        if (events.TryGetValue(i, out var item))
            return new($"/{i}", entry.Id, entry.Source, new { index = i, offset = entry.Offset, bytes = entry.Bytes,
                folder = entry.Folder, association = item.Graph.Resolve(item.Root, data, Streams, lookup) });
        return new($"/{i}", entry.Id, entry.Source, new { index = i, offset = entry.Offset, bytes = entry.Bytes, folder = entry.Folder });
    }));

    internal IEnumerable<WwiseEvents.Link> Candidates(WwiseEvents graph, uint target, WwiseEvents.Link edge)
    {
        foreach (var link in graph.Candidates(target, edge, data, Streams))
            yield return link.index is int i ? link with { folder = Entries[i].Folder } : link;
    }

    private IEnumerable<WwiseEvents.Link> Streams(uint id)
    {
        if (streams == null)
        {
            var files = Entries.Select((entry, i) => (entry, i)).Where(pair => pair.entry.Source == "stream")
                .Select(pair => (pair.entry.Id, new WwiseEvents.Link("matched", index: pair.i)));
            streams = files.ToLookup(pair => pair.Item1, pair => pair.Item2);
        }
        var matches = streams[id.ToString()].Concat(MountedStreams(id.ToString()));
        if (!matches.Any()) yield return new("missingMedia");
        else if (matches.Skip(1).Any())
            foreach (var match in matches) yield return match with { status = "ambiguous" };
        else yield return matches.First();
    }

    private void Bank(int start, int size, string source, uint? folder = null)
    {
        // Multiple package rows can address the same bank. Bound repeated parsing too.
        scanned += size;
        if (scanned > 64 * 1024 * 1024) throw new SelectionError("unsupported");
        var end = start + size;
        Require(size >= 16 && data.AsSpan(start, 4).SequenceEqual("BKHD"u8));
        WwiseEvents? graph = null;
        int? index = null, payload = null;
        var count = 0;
        var length = 0;
        for (var at = start; at < end;)
        {
            Require(end - at >= 8);
            var tag = data.AsSpan(at, 4);
            var bytes = Word(at + 4);
            at += 8;
            Require(bytes <= end - at);
            if (at == start + 8)
            {
                Require(bytes >= 8);
                if (Word(at) <= 125) throw new SelectionError("unsupported");
                if (inspect)
                {
                    graph = new WwiseEvents(Word(at), Word(at + 4));
                    Banks.Add((Word(at + 4), start, folder, graph));
                }
            }
            else if (tag.SequenceEqual("BKHD"u8)) throw new SelectionError("decode_failed");
            else if (tag.SequenceEqual("DIDX"u8))
            {
                Require(index == null && bytes % 12 == 0);
                index = at;
                count = (int)bytes / 12;
            }
            else if (tag.SequenceEqual("DATA"u8))
            {
                Require(payload == null);
                payload = at;
                length = (int)bytes;
            }
            else if (tag.SequenceEqual("HIRC"u8))
            {
                Require(bytes >= 4);
                var cursor = at + 4;
                var objects = Word(at);
                for (var i = 0; i < objects; i++)
                {
                    Require(at + bytes - cursor >= 5);
                    var record = Word(cursor + 1);
                    Require(record >= 4 && record <= at + bytes - cursor - 5);
                    var node = new WwiseEvents.Node(data[cursor], Word(cursor + 5), cursor + 9, (int)record - 4);
                    if (graph != null)
                    {
                        if (++records <= 100000) graph.Record(node);
                        else graph.Limit();
                    }
                    if (node.Type == 4)
                    {
                        if (graph != null) events.Add(Entries.Count, (graph, node));
                        Add(new($"{source}/unresolvedEvent", node.Id.ToString(), cursor, 0));
                    }
                    cursor += 5 + (int)record;
                }
                Require(cursor == at + bytes);
            }
            at += (int)bytes;
        }
        Require(index.HasValue == payload.HasValue && (length == 0 || count > 0));
        for (var i = 0; i < count; i++)
        {
            var row = index!.Value + i * 12;
            var offset = Word(row + 4);
            var bytes = Word(row + 8);
            Require(bytes > 0 && offset + (long)bytes <= length);
            graph?.Media(Word(row), Entries.Count);
            Add(new(source, Word(row).ToString(), payload!.Value + (int)offset, (int)bytes));
        }
    }

    private void Package()
    {
        Require(data.Length >= 28 && data.AsSpan(0, 4).SequenceEqual("AKPK"u8));
        if (Word(8) != 1) throw new SelectionError("unsupported");
        var end = 8L + Word(4);
        var start = 28L + Word(12);
        Require(end <= data.Length && start + Word(16) + Word(20) + Word(24) == end);
        // Language names are untrusted and unnecessary for addressing a byte range.
        for (var section = 16; section <= 24; section += 4)
        {
            var length = Word(section);
            if (length == 0) continue;
            var at = (int)start;
            start += length;
            var external = section == 24;
            var stride = external ? 24 : 20;
            Require(length >= 4 && 4L + Word(at) * (long)stride == length);
            for (var row = at + 4; row < start; row += stride)
            {
                var id = external ? BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(row)) : Word(row);
                var fields = row + stride - 16;
                var offset = Word(fields) * (ulong)Word(fields + 8);
                var bytes = Word(fields + 4);
                var folder = Word(fields + 12);
                Require(offset >= (ulong)end && offset <= (ulong)data.Length && bytes > 0 && offset + bytes <= (ulong)data.Length);
                if (section == 16)
                    Bank((int)offset, (int)bytes, $"bank/{folder}/{id}", folder);
                else
                    Add(new(external ? "external" : "stream", id.ToString(), (int)offset, (int)bytes, folder));
            }
        }
    }
}
