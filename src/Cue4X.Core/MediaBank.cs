using System.Buffers.Binary;
using CUE4Parse.FileProvider.Objects;

namespace Cue4X.Core;

internal abstract class MediaBank
{
    internal record Entry(string Source, string Id, int Offset, int Bytes, uint? Folder = null,
        int? Rate = null, int? Channels = null);
    internal readonly List<Entry> Entries = [];
    protected readonly byte[] data;

    internal static MediaBank Open(GameFile file, ResourceIndex index, bool inspect = false) => file.Extension.ToLowerInvariant() switch
    {
        "bnk" or "pck" => new WwiseBank(file, inspect ? index : null),
        "acb" => new AcbBank(file, index),
        "awb" => new AwbBank(file),
        "bank" or "fsb" => new FmodBank(file),
        _ => throw new SelectionError("unsupported")
    };

    protected MediaBank(GameFile file)
    {
        if (file.Size > 64 * 1024 * 1024) throw new SelectionError("unsupported");
        data = file.Read();
    }

    protected MediaBank(byte[] bytes) => data = bytes;

    internal abstract Inspection Page();

    internal virtual byte[] Read(Entry entry) => data.AsSpan(entry.Offset, entry.Bytes).ToArray();

    protected static void Require(bool valid)
    {
        if (!valid) throw new SelectionError("decode_failed");
    }

    protected uint Word(int at)
    {
        Require(at >= 0 && at <= data.Length - 4);
        return BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(at));
    }

    protected void Add(Entry entry)
    {
        if (Entries.Count >= 100000) throw new SelectionError("unsupported");
        Entries.Add(entry);
    }
}
