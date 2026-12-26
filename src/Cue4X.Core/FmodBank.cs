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

    private readonly Dictionary<int, (uint Setup, int Samples)> vorbisHeaders = new();
    private readonly Dictionary<int, (int Header, bool Planar)> dspHeaders = new();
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

        if (entry.Source == "fsb/mpeg")
        {
            var output = new byte[entry.Bytes];
            var length = Mp3Frames(entry.Offset, entry.Offset + entry.Bytes, entry.Rate!.Value, entry.Channels!.Value, output);
            Array.Resize(ref output, length);
            return output;
        }

        if (vorbisHeaders.TryGetValue(entry.Offset, out var vorbis))
            return RebuildVorbis(entry, vorbis.Setup, vorbis.Samples);

        if (!dspHeaders.TryGetValue(entry.Offset, out var dsp))
            return RebuildAdpcm(entry);

        return RebuildDsp(entry, dsp.Header, dsp.Planar);
    }

    private byte[] RebuildDsp(Entry entry, int header, bool planar)
    {
        var channels = entry.Channels!.Value;
        var length = entry.Bytes / channels;
        if (channels == 1) return RebuildAdpcm(entry, data[entry.Offset..(entry.Offset + length)], header + 12);

        const int waveHeader = 46;
        var pcmLength = length / 8 * 28;
        var output = new byte[waveHeader + pcmLength * channels];
        using (var writer = new NAudio.Wave.WaveFileWriter(new MemoryStream(output),
            new NAudio.Wave.WaveFormat(entry.Rate!.Value, 16, channels)))
        {
            var pcm = output.AsSpan(waveHeader);
            var mono = new byte[length];
            for (var channel = 0; channel < channels; channel++)
            {
                for (var at = 0; at < length; at += 2)
                {
                    var source = planar ? channel * length + at : at * channels + channel * 2;
                    data.AsSpan(entry.Offset + source, 2).CopyTo(mono.AsSpan(at));
                }
                var wav = RebuildAdpcm(entry, mono, header + 12 + channel * 46);
                Require(wav.Length == waveHeader + pcmLength);
                for (var at = 0; at < pcmLength; at += 2)
                    wav.AsSpan(waveHeader + at, 2).CopyTo(pcm[(at * channels + channel * 2)..]);
            }
            writer.Write(output, waveHeader, pcm.Length);
        }
        return output;
    }

    private byte[] RebuildAdpcm(Entry entry, byte[]? mono = null, int coefficients = 0)
    {
        var gc = mono != null;
        var length = mono?.Length ?? entry.Bytes;
        // Give the plaintext loader one validated sample without names or padding.
        using var stream = new MemoryStream((gc ? 118 : 68) + length);
        using var writer = new BinaryWriter(stream);
        writer.Write("FSB5"u8);
        writer.Write(1);
        writer.Write(1);
        writer.Write(gc ? 58 : 8);
        writer.Write(0);
        writer.Write(length);
        var ima = entry.Source == "fsb/imaadpcm";
        writer.Write((int)(gc ? FmodAudioType.GCADPCM : ima ? FmodAudioType.IMAADPCM : FmodAudioType.FADPCM));
        writer.Write(new byte[32]);
        var frames = entry.Bytes / entry.Channels!.Value / (ima ? 36 : 140);
        var samples = gc ? length / 8 * 14 : frames * (ima ? 64 : 256);
        if (gc)
        {
            writer.Write((ulong)samples << 34 | (uint)Array.IndexOf(Rates, entry.Rate!.Value) << 1 | 1u);
            writer.Write(7u << 25 | 46u << 1);
            writer.Write(data, coefficients, 46);
            writer.Write(mono!);
        }
        else
        {
            writer.Write((ulong)samples << 34 | (uint)(entry.Channels.Value - 1) << 5 |
                (uint)Array.IndexOf(Rates, entry.Rate!.Value) << 1);
            writer.Write(data, entry.Offset, entry.Bytes);
        }
        stream.Position = 0;
        FmodSample sample;
        lock (LoaderLock)
            sample = FsbLoader.LoadFsbFromStream(stream).Samples.Single();
        if (!ima && !gc) return FmodFadPcmRebuilder.Rebuild(sample);

        // Fmod5Sharp 3.1.0 snapshots the ADPCM writer before Dispose finalizes RIFF sizes.
        var wav = gc ? FmodGcadPcmRebuilder.Rebuild(sample) : FmodImaAdPcmRebuilder.Rebuild(sample);
        var pcmBytes = samples * (gc ? 1 : entry.Channels.Value) * 2;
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
            FmodAudioType.GCADPCM or FmodAudioType.IMAADPCM or FmodAudioType.FADPCM or FmodAudioType.MPEG or FmodAudioType.VORBIS)) throw new SelectionError("unsupported");
        var count = Word(start + 8);
        var headers = Word(start + 12);
        var names = Word(start + 16);
        var size = Word(start + 20);
        Require(60L + headers + names + size == length && headers >= count * 8L);
        var gc = codec == FmodAudioType.GCADPCM;
        // vgmstream src/meta/fsb5.c, format 0x06: two-byte interleave or whole channel planes.
        var planar = gc && (Word(start + 32) & 2) != 0;
        const int stride = 8;
        var vorbis = codec == FmodAudioType.VORBIS;
        if (!gc && !vorbis && headers != count * (long)stride) throw new SelectionError("unsupported");
        var nameTable = start + 60 + (int)headers;
        Require(names == 0 || names >= count * 4L && data[nameTable + (int)names - 1] == 0);
        var payload = start + length - (int)size;
        var previousEnd = payload;
        var header = start + 60;
        for (var i = 0; i < count; i++)
        {
            if (names != 0)
            {
                var name = Word(nameTable + i * 4);
                Require(name >= count * 4L && name < names);
            }
            Require(header <= nameTable - 8);
            var bits = BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(header));
            var rate = (int)(bits >> 1 & 15);
            var channels = 1 + (int)(bits >> 5 & 3);
            if (gc) channels = channels switch { 3 => 6, 4 => 8, _ => channels };
            if (((bits & 1) != 0) != (gc || vorbis) || rate >= Rates.Length || (!gc && channels > 2)) throw new SelectionError("unsupported");
            var offset = payload + (long)(bits >> 7 & 0x7ffffff) * 32;
            var samples = (long)(bits >> 34);
            var source = "fsb/" + codec.ToString().ToLowerInvariant();
            var bytes = samples * channels;
            if (vorbis || codec == FmodAudioType.MPEG)
            {
                Require(samples > 0 && offset >= previousEnd && offset < start + length);
                uint setup = 0;
                if (vorbis)
                {
                    Require(header <= nameTable - 16);
                    var chunk = Word(header + 8);
                    var lengthBytes = (int)(chunk >> 1 & 0xffffff);
                    if (chunk >> 25 != 11 || (chunk & 1) != 0) throw new SelectionError("unsupported");
                    Require(lengthBytes >= 4 && lengthBytes <= nameTable - header - 12);
                    setup = Word(header + 12);
                    header += 12 + lengthBytes;
                }
                else header += stride;
                var end = start + length;
                if (i + 1 < count)
                {
                    Require(header <= nameTable - 8);
                    var next = BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(header));
                    var limit = payload + (long)(next >> 7 & 0x7ffffff) * 32;
                    Require(limit > offset && limit < end);
                    end = (int)limit;
                }
                if (vorbis)
                {
                    bytes = VorbisBytes((int)offset, end);
                    vorbisHeaders.Add((int)offset, (setup, (int)samples));
                }
                else
                {
                    bytes = end - offset;
                    Mp3Frames((int)offset, end, Rates[rate], channels, null);
                }
            }
            else if (gc)
            {
                // One terminal DSPCOEFF chunk with 16 big-endian coefficients and 14 state bytes.
                Require(header <= nameTable - 12 - 46 * channels);
                if (Word(header + 8) != (7u << 25 | (uint)(46 * channels) << 1) || samples % 14 != 0)
                    throw new SelectionError("unsupported");
                for (var channel = 0; channel < channels; channel++)
                    if (Word(header + 48 + channel * 46) != 0) throw new SelectionError("unsupported");
                bytes = samples / 14 * 8 * channels;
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
                var nextHeader = header + 12 + 46 * channels;
                if (planar && channels > 1)
                {
                    var end = (long)start + length;
                    if (i + 1 < count)
                    {
                        Require(nextHeader <= nameTable - 8);
                        var next = BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(nextHeader));
                        end = payload + (long)(next >> 7 & 0x7ffffff) * 32;
                    }
                    if (end != offset + bytes) throw new SelectionError("unsupported");
                }
                var step = planar || channels == 1 ? 8 : 8 * channels;
                for (var frame = (int)offset; frame < offset + bytes; frame += step)
                    for (var word = 0; word < step / 8; word++)
                        Require(data[frame + word * 2] < 128);
                dspHeaders.Add((int)offset, (header, planar));
                header = nextHeader;
            }
            if (codec == FmodAudioType.IMAADPCM)
            {
                for (var frame = (int)offset; frame < offset + bytes; frame += 36 * channels)
                    for (var channel = 0; channel < channels; channel++)
                        Require(data[frame + channel * 4 + 2] <= 88);
            }
            if (!gc && !vorbis && codec != FmodAudioType.MPEG) header += stride;
            previousEnd = (int)(offset + bytes);
            Add(new(source, Entries.Count.ToString(System.Globalization.CultureInfo.InvariantCulture), (int)offset, (int)bytes, Rate: Rates[rate], Channels: channels));
        }
        Require(header == nameTable);
    }

    // vgmstream fsb5.c and mpeg_custom_utils.c (MPEG_FSB): one stream,
    // each Layer III frame independently rounded up to four bytes.
    private int Mp3Frames(int start, int end, int rate, int channels, byte[]? output)
    {
        ReadOnlySpan<int> high = [0, 32, 40, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320];
        ReadOnlySpan<int> low = [0, 8, 16, 24, 32, 40, 48, 56, 64, 80, 96, 112, 128, 144, 160];
        ReadOnlySpan<int> rates = [44100, 48000, 32000];
        var at = start;
        var written = 0;
        while (at < end)
        {
            if (end - at < 32 && !data.AsSpan(at, end - at).ContainsAnyExcept((byte)0))
            {
                Require(written > 0);
                return written;
            }
            Require(end - at >= 4);
            var header = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(at));
            var version = (int)(header >> 19 & 3);
            var bitrate = (int)(header >> 12 & 15);
            var frequency = (int)(header >> 10 & 3);
            Require(header >> 21 == 0x7ff && version != 1 && bitrate != 15 && frequency != 3 && (header & 3) != 2);
            if ((header >> 17 & 3) != 1 || bitrate == 0) throw new SelectionError("unsupported");
            var divisor = version switch { 3 => 1, 2 => 2, _ => 4 };
            var hz = rates[frequency] / divisor;
            Require((hz == rate || hz == 11025 && rate == 11000) && ((header >> 6 & 3) == 3 ? 1 : 2) == channels);
            var size = (version == 3 ? 144000 * high[bitrate] : 72000 * low[bitrate]) / hz + (int)(header >> 9 & 1);
            Require(size <= end - at);
            if (output != null) data.AsSpan(at, size).CopyTo(output.AsSpan(written));
            written += size;
            at += size;
            if (at < end) at += (-size & 3);
        }
        Require(at == end && written > 0);
        return written;
    }

    private int VorbisBytes(int start, int end)
    {
        var at = start;
        var packets = 0;
        while (true)
        {
            Require(end - at >= 2);
            var length = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(at));
            at += 2;
            if (length is 0 or ushort.MaxValue) break;
            Require(length <= end - at && (data[at] & 1) == 0);
            at += length;
            if (++packets > 100000) throw new SelectionError("unsupported");
        }
        Require(packets >= 2 && end - at < 32 && !data.AsSpan(at, end - at).ContainsAnyExcept((byte)0));
        return at - start;
    }

    private byte[] RebuildVorbis(Entry entry, uint setup, int samples)
    {
        // Normalize to one VORBISDATA CRC, excluding seek data and alignment.
        using var stream = new MemoryStream(76 + entry.Bytes);
        using var writer = new BinaryWriter(stream);
        writer.Write("FSB5"u8);
        writer.Write(1);
        writer.Write(1);
        writer.Write(16);
        writer.Write(0);
        writer.Write(entry.Bytes);
        writer.Write((int)FmodAudioType.VORBIS);
        writer.Write(new byte[32]);
        writer.Write((ulong)samples << 34 | (uint)(entry.Channels!.Value - 1) << 5 |
            (uint)Array.IndexOf(Rates, entry.Rate!.Value) << 1 | 1u);
        writer.Write(11u << 25 | 4u << 1);
        writer.Write(setup);
        writer.Write(data, entry.Offset, entry.Bytes);
        stream.Position = 0;
        byte[] ogg;
        lock (LoaderLock)
        {
            var sample = FsbLoader.LoadFsbFromStream(stream).Samples.Single();
            ogg = FmodVorbisRebuilder.RebuildOggFile(sample);
        }

        // The rebuilder stops when it reaches the declared frame count, even
        // before the final packet. Require a complete stream at that granule.
        var page = 0;
        var next = 0;
        while (next < ogg.Length)
        {
            page = next;
            next += 27 + ogg[page + 26];
            foreach (var segment in ogg.AsSpan(page + 27, ogg[page + 26]))
                next += segment;
        }
        Require(next == ogg.Length && (ogg[page + 5] & 4) != 0 &&
            BinaryPrimitives.ReadInt64LittleEndian(ogg.AsSpan(page + 6)) == samples);
        return ogg;
    }
}
