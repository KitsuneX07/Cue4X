using System.Buffers.Binary;
using CUE4Parse.FileProvider.Objects;

namespace Cue4X.Core;

// Follow the pinned WwiseReader layouts, retaining ordinals instead of keying by AudioPath.
internal sealed class WwiseBank
{
    internal record Entry(string Source, string Id, int Offset, int Bytes, uint? Folder = null);
    internal readonly List<Entry> Entries = [];
    private readonly byte[] data;
    private long scanned;

    internal WwiseBank(GameFile file)
    {
        if (file.Size > 64 * 1024 * 1024) throw new SelectionError("unsupported");
        data = file.Read();
        if (file.Extension.Equals("pck", StringComparison.OrdinalIgnoreCase))
            Package();
        else
            Bank(0, data.Length, "bank");
    }

    internal Inspection Page() => new("", null, "wwise", null, new Inspection.ChildrenList(Entries.Count, i =>
    {
        var entry = Entries[i];
        return new($"/{i}", entry.Id, entry.Source, new { index = i, offset = entry.Offset, bytes = entry.Bytes, folder = entry.Folder });
    }));

    internal byte[] Read(Entry entry) => data.AsSpan(entry.Offset, entry.Bytes).ToArray();

    private static void Require(bool valid)
    {
        if (!valid) throw new SelectionError("decode_failed");
    }

    private uint Word(int at)
    {
        Require(at >= 0 && at <= data.Length - 4);
        return BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(at));
    }

    private void Add(Entry entry)
    {
        if (Entries.Count >= 100000) throw new SelectionError("unsupported");
        Entries.Add(entry);
    }

    private void Bank(int start, int size, string source)
    {
        // Multiple package rows can address the same bank. Bound repeated parsing too.
        scanned += size;
        if (scanned > 64 * 1024 * 1024) throw new SelectionError("unsupported");
        var end = start + size;
        Require(size >= 16 && data.AsSpan(start, 4).SequenceEqual("BKHD"u8));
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
                    if (data[cursor] == 4)
                        Add(new($"{source}/unresolvedEvent", Word(cursor + 5).ToString(), cursor, 0));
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
                    Bank((int)offset, (int)bytes, $"bank/{folder}/{id}");
                else
                    Add(new(external ? "external" : "stream", id.ToString(), (int)offset, (int)bytes, folder));
            }
        }
    }
}
