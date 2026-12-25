using System.Buffers.Binary;
using Fmod5Sharp;
using Fmod5Sharp.CodecRebuilders;
using Fmod5Sharp.FmodTypes;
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

    internal FmodBank(byte[] bytes) : base(bytes) => Samples(0, bytes.Length);

    private readonly Dictionary<int, int> dspHeaders = new();
    // Fmod5Sharp shares CurrentSample while reading coefficient chunks.
    private static readonly object LoaderLock = new();

    internal override byte[] Read(Entry entry)
    {
        if (entry.Source == "fsb/pcm16") return base.Read(entry);

        if (entry.Source is "fsb/pcm8" or "fsb/pcm32")
        {
            // The pinned PCM rebuilder returns the backing buffer before RIFF finalization.
            using var output = new MemoryStream();
            using (var wave = new NAudio.Wave.WaveFileWriter(output,
                new NAudio.Wave.WaveFormat(entry.Rate!.Value, entry.Source == "fsb/pcm8" ? 8 : 32, entry.Channels!.Value)))
                wave.Write(data, entry.Offset, entry.Bytes);
            var result = output.ToArray();
            if ((entry.Bytes & 1) == 0) return result;
            Array.Resize(ref result, result.Length + 1);
            BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(4), result.Length - 8);
            return result;
        }

        var gc = dspHeaders.TryGetValue(entry.Offset, out var header);
        // Give the plaintext loader one validated sample without names or padding.
        using var stream = new MemoryStream(68 + entry.Bytes);
        using var writer = new BinaryWriter(stream);
        writer.Write("FSB5"u8);
        writer.Write(1);
        writer.Write(1);
        writer.Write(gc ? 58 : 8);
        writer.Write(0);
        writer.Write(entry.Bytes);
        var ima = entry.Source == "fsb/imaadpcm";
        writer.Write((int)(gc ? FmodAudioType.GCADPCM : ima ? FmodAudioType.IMAADPCM : FmodAudioType.FADPCM));
        writer.Write(new byte[32]);
        var frames = entry.Bytes / entry.Channels!.Value / (ima ? 36 : 140);
        var samples = gc ? entry.Bytes / 8 * 14 : frames * (ima ? 64 : 256);
        if (gc)
            writer.Write(data, header, 58);
        else
            writer.Write((ulong)samples << 34 | (uint)(entry.Channels.Value - 1) << 5 |
                (uint)Array.IndexOf(Rates, entry.Rate!.Value) << 1);
        writer.Write(data, entry.Offset, entry.Bytes);
        stream.Position = 0;
        FmodSample sample;
        lock (LoaderLock)
            sample = FsbLoader.LoadFsbFromStream(stream).Samples.Single();
        if (!ima && !gc) return FmodFadPcmRebuilder.Rebuild(sample);

        // Fmod5Sharp 3.1.0 snapshots the ADPCM writer before Dispose finalizes RIFF sizes.
        var wav = gc ? FmodGcadPcmRebuilder.Rebuild(sample) : FmodImaAdPcmRebuilder.Rebuild(sample);
        var pcmBytes = samples * entry.Channels.Value * 2;
        var chunk = wav.Length - pcmBytes - 8;
        Require(chunk >= 12 && wav.AsSpan(chunk, 4).SequenceEqual("data"u8));
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(4), wav.Length - 8);
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(chunk + 4), pcmBytes);
        return wav;
    }

    private static readonly int[] Rates = [4000, 8000, 11000, 12000, 16000, 22050, 24000, 32000, 44100, 48000, 96000];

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
        var codec = (FmodAudioType)Word(start + 24);
        if (Word(start + 4) != 1 || codec is not (FmodAudioType.PCM8 or FmodAudioType.PCM16 or FmodAudioType.PCM32 or
            FmodAudioType.GCADPCM or FmodAudioType.IMAADPCM or FmodAudioType.FADPCM)) throw new SelectionError("unsupported");
        var count = Word(start + 8);
        var headers = Word(start + 12);
        var names = Word(start + 16);
        var size = Word(start + 20);
        Require(60L + headers + names + size == length && headers >= count * 8L);
        var gc = codec == FmodAudioType.GCADPCM;
        var stride = gc ? 58 : 8;
        if (headers != count * (long)stride) throw new SelectionError("unsupported");
        var nameTable = start + 60 + (int)headers;
        Require(names == 0 || names >= count * 4L && data[nameTable + (int)names - 1] == 0);
        var payload = start + length - (int)size;
        var previousEnd = payload;
        for (var i = 0; i < count; i++)
        {
            if (names != 0)
            {
                var name = Word(nameTable + i * 4);
                Require(name >= count * 4L && name < names);
            }
            var header = start + 60 + i * stride;
            var bits = BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(header));
            var rate = (int)(bits >> 1 & 15);
            var channels = 1 + (int)(bits >> 5 & 3);
            if (((bits & 1) != 0) != gc || rate >= Rates.Length || channels > 2) throw new SelectionError("unsupported");
            var offset = payload + (long)(bits >> 7 & 0x7ffffff) * 32;
            var samples = (long)(bits >> 34);
            var source = "fsb/" + codec.ToString().ToLowerInvariant();
            var bytes = samples * channels;
            if (gc)
            {
                // One terminal DSPCOEFF chunk with 16 big-endian coefficients and 14 state bytes.
                if (channels != 1 || Word(header + 8) != (7u << 25 | 46u << 1) ||
                    Word(header + 48) != 0 || samples % 14 != 0)
                    throw new SelectionError("unsupported");
                bytes = samples / 14 * 8;
            }
            else if (codec is FmodAudioType.IMAADPCM or FmodAudioType.FADPCM)
            {
                var ima = codec == FmodAudioType.IMAADPCM;
                var block = ima ? 64 : 256;
                if (samples % block != 0) throw new SelectionError("unsupported");
                bytes = samples / block * channels * (ima ? 36 : 140);
            }
            else if (codec != FmodAudioType.PCM8)
                bytes *= codec == FmodAudioType.PCM16 ? 2 : 4;
            Require(bytes > 0 && offset >= previousEnd && offset + bytes <= start + length);
            if (gc)
            {
                for (var frame = (int)offset; frame < offset + bytes; frame += 8)
                    Require(data[frame] < 128);
                dspHeaders.Add((int)offset, header);
            }
            if (codec == FmodAudioType.IMAADPCM)
            {
                for (var frame = (int)offset; frame < offset + bytes; frame += 36 * channels)
                    for (var channel = 0; channel < channels; channel++)
                        Require(data[frame + channel * 4 + 2] <= 88);
            }
            previousEnd = (int)(offset + bytes);
            Add(new(source, Entries.Count.ToString(System.Globalization.CultureInfo.InvariantCulture), (int)offset, (int)bytes, Rate: Rates[rate], Channels: channels));
        }
    }
}
