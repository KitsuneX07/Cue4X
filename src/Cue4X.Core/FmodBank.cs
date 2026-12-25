using System.Buffers.Binary;
using CUE4Parse.FileProvider.Objects;
using CUE4Parse.UE4.FMod;
using CUE4Parse.UE4.FMod.Enums;
using CUE4Parse.UE4.FMod.Metadata;

namespace Cue4X.Core;

// Read only plaintext media ranges. FModReader also processes events and shares
// SoundDataInfo across readers. SoundDataNode can enter the decryption path.
internal sealed class FmodBank : MediaBank
{
    internal FmodBank(GameFile file) : base(file)
    {
        if (file.Extension.Equals("fsb", StringComparison.OrdinalIgnoreCase))
            Samples(0, data.Length);
        else
            Container();
        if (Entries.Count == 0) throw new SelectionError("unsupported");
    }

    internal override Inspection Page() => new("", null, "fmod", null, new Inspection.ChildrenList(Entries.Count, i =>
    {
        var entry = Entries[i];
        return new($"/{i}", entry.Id, entry.Source, new
        {
            index = i, offset = entry.Offset, bytes = entry.Bytes, rate = entry.Rate, channels = entry.Channels
        });
    }));

    private void Container()
    {
        Require(data.Length >= 12 && data.AsSpan(0, 4).SequenceEqual("RIFF"u8) &&
            Word(4) == data.Length - 8 && Word(8) == (uint)ERIFFID.FORMID_FEV);
        SoundDataInfo? table = null;
        var index = 0;
        using var reader = new BinaryReader(new MemoryStream(data));
        for (var at = 12; at < data.Length;)
        {
            Require(data.Length - at >= 8);
            var tag = (ERIFFID)Word(at);
            var size = Word(at + 4);
            at += 8;
            Require(size <= data.Length - at);
            var end = at + (int)size;
            if (tag == ERIFFID.CHUNKID_SOUNDDATAHEADER)
            {
                Require(table == null && size >= 2);
                // Bound the variable-length count before upstream allocates the array.
                reader.BaseStream.Position = at;
                var count = FModReader.ReadX16(reader) >> 1;
                if (count == 0) throw new SelectionError("unsupported");
                Require(reader.BaseStream.Position + 2 + count * 8L == end && reader.ReadUInt16() == 8);
                reader.BaseStream.Position = at;
                table = new SoundDataInfo(reader);
            }
            else if (tag == ERIFFID.CHUNKID_SOUNDDATA)
            {
                if (table == null) throw new SelectionError("unsupported");
                Require(index < table.Header.Length);
                var row = table.Header[index++];
                Require(row.FSBOffset >= at && row.Length > 0 && row.FSBOffset + (long)row.Length <= end);
                Samples((int)row.FSBOffset, (int)row.Length);
            }
            at = end;
            if ((size & 1) != 0 && at < data.Length && data[at] == 0) at++;
        }
        Require(index == (table?.Header.Length ?? 0));
    }

    private void Samples(int start, int length)
    {
        Require(length >= 4);
        if (!data.AsSpan(start, 4).SequenceEqual("FSB5"u8)) throw new SelectionError("unsupported");
        Require(length >= 60);
        if (Word(start + 4) != 1 || Word(start + 24) != 2) throw new SelectionError("unsupported");
        var count = Word(start + 8);
        var headers = Word(start + 12);
        var names = Word(start + 16);
        var size = Word(start + 20);
        Require(60L + headers + names + size == length && headers >= count * 8L);
        if (headers != count * 8L) throw new SelectionError("unsupported");
        var nameTable = start + 60 + (int)headers;
        Require(names == 0 || names >= count * 4L && data[nameTable + (int)names - 1] == 0);
        var payload = start + length - (int)size;
        var previousEnd = payload;
        ReadOnlySpan<int> rates = [4000, 8000, 11000, 12000, 16000, 22050, 24000, 32000, 44100, 48000, 96000];
        for (var i = 0; i < count; i++)
        {
            if (names != 0)
            {
                var name = Word(nameTable + i * 4);
                Require(name >= count * 4L && name < names);
            }
            var bits = BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(start + 60 + i * 8));
            var rate = (int)(bits >> 1 & 15);
            var channels = 1 + (int)(bits >> 5 & 3);
            if ((bits & 1) != 0 || rate >= rates.Length || channels > 2) throw new SelectionError("unsupported");
            var offset = payload + (long)(bits >> 7 & 0x7ffffff) * 32;
            var bytes = (long)(bits >> 34) * channels * 2;
            Require(bytes > 0 && offset >= previousEnd && offset + bytes <= start + length);
            previousEnd = (int)(offset + bytes);
            Add(new("fsb/pcm16", Entries.Count.ToString(System.Globalization.CultureInfo.InvariantCulture), (int)offset, (int)bytes, Rate: rates[rate], Channels: channels));
        }
    }
}
