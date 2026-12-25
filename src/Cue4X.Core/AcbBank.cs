using System.Buffers.Binary;
using CUE4Parse.FileProvider.Objects;
using CUE4Parse.UE4.Criware.Readers;

namespace Cue4X.Core;

internal sealed class AcbBank : MediaBank
{
    private readonly byte[]? external;

    internal override byte[] Read(Entry entry) =>
        (external ?? data).AsSpan(entry.Offset, entry.Bytes).ToArray();

    internal string? Owner { get; }

    internal AcbBank(GameFile file, ResourceIndex index) : base(file)
    {
        // Validate section arithmetic before UtfTable allocates its buffers.
        Require(data.Length >= 32 && data.AsSpan(0, 4).SequenceEqual("@UTF"u8));
        ushort Short(int at) => BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(at));
        uint Big(int at) => BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(at));
        var row = Short(10) + 8;
        var strings = Big(12) + 8L;
        var payload = Big(16) + 8L;
        Require(Big(4) == data.Length - 8 && row >= 32 && row <= ushort.MaxValue &&
            row + Short(26) <= strings && strings < payload && payload <= data.Length &&
            Big(20) < payload - strings && data[(int)payload - 1] == 0 && Big(28) == 1 &&
            Short(24) is > 0 and <= 512);

        using var stream = new MemoryStream(data, writable: false);
        var table = new UtfTable(stream, 0);
        Require(table.TableName == "Header");
        var names = new HashSet<string>();
        var schema = 32;
        foreach (var column in table.Schema)
        {
            if (!names.Add(column.Name)) throw new SelectionError("ambiguous_source");
            Require(schema <= row - 5 && Big(schema + 1) < payload - strings);
            schema += 5;
            var width = column.Type switch
            {
                ColumnType.Byte or ColumnType.SByte => 1,
                ColumnType.UInt16 or ColumnType.Int16 => 2,
                ColumnType.UInt32 or ColumnType.Int32 or ColumnType.Single or ColumnType.String => 4,
                _ => 8
            };
            if (column.Flag == (ColumnFlag.Name | ColumnFlag.Default)) schema += width;
            else if (column.Flag == (ColumnFlag.Name | ColumnFlag.Row))
                Require(column.Offset + width <= Short(26));
            else Require(column.Flag == ColumnFlag.Name);
            Require(schema <= row);
        }

        VLData Field(string name)
        {
            var column = table.GetColumn(name);
            if (column < 0 || table.Schema[column].Flag == ColumnFlag.Name) return default;
            Require(table.Query(0, column, out VLData value));
            Require(value.Offset >= payload && value.Offset <= data.Length && value.Size <= data.Length - value.Offset);
            return value;
        }

        var memory = Field("AwbFile");
        var header = Field("StreamAwbAfs2Header");
        AwbBank bank;
        var start = (int)memory.Offset;
        if (memory.Size > 0)
        {
            if (header.Size > 0 || Field("StreamAwbHash").Size > 0) throw new SelectionError("unsupported");
            bank = new AwbBank(data.AsSpan(start, (int)memory.Size).ToArray());
        }
        else
        {
            if (header.Size < 16) throw new SelectionError("unsupported");
            var sibling = Path.ChangeExtension(file.Path, "awb").Replace('\\', '/');
            bool Matches(string path) => string.Equals(path, sibling, StringComparison.OrdinalIgnoreCase);
            var candidates = index.Entries.Where(item => Matches(item.File.Path)).Take(2).ToArray();
            if (index.Conflicts.Any(item => Matches(item.Path)) || candidates.Length > 1)
                throw new SelectionError("ambiguous_source");
            if (candidates.Length == 0) throw new SelectionError("not_found");
            var target = candidates[0];
            if (target.File.Size > 64 * 1024 * 1024) throw new SelectionError("unsupported");
            var bytes = target.File.Read();
            bank = new AwbBank(bytes);
            Require(header.Size == bank.DirectorySize &&
                bytes.AsSpan(0, bank.DirectorySize).SequenceEqual(data.AsSpan((int)header.Offset, bank.DirectorySize)));
            external = bytes;
            Owner = target.Id.ToString();
            start = 0;
        }
        foreach (var entry in bank.Entries)
            Add(entry with { Source = "acb/adx", Offset = start + entry.Offset });
    }

    internal override Inspection Page() => new("", null, "acb", null, new Inspection.ChildrenList(Entries.Count, i =>
    {
        var entry = Entries[i];
        return new($"/{i}", entry.Id, entry.Source, new { index = i, offset = entry.Offset, bytes = entry.Bytes, owner = Owner });
    }));
}
