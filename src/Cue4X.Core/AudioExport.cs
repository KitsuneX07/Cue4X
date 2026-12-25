using System.Buffers.Binary;
using CUE4Parse.UE4.Assets.Exports.Sound;
using CUE4Parse_Conversion.Sounds;
using NVorbis;

namespace Cue4X.Core;

internal static class AudioExport
{
    internal static byte[] Extract(USoundWave wave, string format)
    {
        if (wave.bStreaming || wave.CompressedFormatData?.Formats.Count > 1)
            throw new NotSupportedException();
        wave.Decode(false, out _, out var data);
        return Convert(data ?? throw new InvalidDataException(), format);
    }

    internal static byte[] Convert(byte[] data, string format)
    {
        if (data.AsSpan().StartsWith("RIFF"u8))
        {
            CheckWave(data);
            return data;
        }
        if (!data.AsSpan().StartsWith("OggS"u8)) throw new NotSupportedException();
        using var reader = new VorbisReader(new MemoryStream(data), true);
        if (reader.Channels is < 1 or > 2 || reader.SampleRate is < 1 or > 384000)
            throw new NotSupportedException();
        var frames = reader.TotalSamples;
        if (frames <= 0 || frames > (int.MaxValue - 44) / (2 * reader.Channels))
            throw new InvalidDataException();
        var length = (int)frames * reader.Channels * 2;
        using var output = new MemoryStream();
        using var writer = new BinaryWriter(output);
        writer.Write("RIFF"u8);
        writer.Write(length + 36);
        writer.Write("WAVEfmt "u8);
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)reader.Channels);
        writer.Write(reader.SampleRate);
        writer.Write(reader.SampleRate * reader.Channels * 2);
        writer.Write((short)(reader.Channels * 2));
        writer.Write((short)16);
        writer.Write("data"u8);
        writer.Write(length);
        var samples = new float[8192];
        int count;
        var remaining = length;
        while ((count = reader.ReadSamples(samples, 0, samples.Length)) > 0)
        {
            remaining -= count * 2;
            if (remaining < 0) throw new InvalidDataException();
            if (format == "audio") continue;
            for (var i = 0; i < count; i++)
                writer.Write((short)Math.Clamp(samples[i] * 32768, short.MinValue, short.MaxValue));
        }
        if (remaining != 0 || reader.Streams.Count != 1) throw new InvalidDataException();
        return format == "audio" ? data : output.ToArray();
    }

    private static void CheckWave(ReadOnlySpan<byte> data)
    {
        if (data.Length < 44 || !data[8..12].SequenceEqual("WAVE"u8) ||
            BinaryPrimitives.ReadInt32LittleEndian(data[4..]) != data.Length - 8)
            throw new InvalidDataException();
        int alignment = 0;
        bool found = false;
        for (var offset = 12; offset < data.Length;)
        {
            var tag = data.Slice(offset, 4);
            var size = BinaryPrimitives.ReadInt32LittleEndian(data[(offset + 4)..]);
            var chunk = data.Slice(offset + 8, size);
            offset = checked(offset + 8 + size + (size & 1));
            if (offset > data.Length) throw new InvalidDataException();
            if (tag.SequenceEqual("fmt "u8))
            {
                if (alignment != 0 || size < 16) throw new InvalidDataException();
                var channels = BinaryPrimitives.ReadUInt16LittleEndian(chunk[2..]);
                if (BinaryPrimitives.ReadUInt16LittleEndian(chunk) != 1 || channels is < 1 or > 2 ||
                    BinaryPrimitives.ReadUInt16LittleEndian(chunk[14..]) != 16)
                    throw new NotSupportedException();
                alignment = channels * 2;
                var rate = BinaryPrimitives.ReadInt32LittleEndian(chunk[4..]);
                if (rate is < 1 or > 384000 || BinaryPrimitives.ReadInt32LittleEndian(chunk[8..]) != rate * alignment ||
                    BinaryPrimitives.ReadUInt16LittleEndian(chunk[12..]) != alignment)
                    throw new InvalidDataException();
            }
            if (tag.SequenceEqual("data"u8))
            {
                if (found || alignment == 0 || size == 0 || size % alignment != 0) throw new InvalidDataException();
                found = true;
            }
        }
        if (!found) throw new InvalidDataException();
    }
}
