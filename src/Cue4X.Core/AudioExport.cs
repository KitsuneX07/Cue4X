using System.Buffers.Binary;
using CUE4Parse.UE4.Assets.Exports.Sound;
using CUE4Parse_Conversion.Sounds;
using NVorbis;

namespace Cue4X.Core;

internal static class AudioExport
{
    private static bool Compressed(string codec) =>
        codec is "wem" or "binka" or "rada" or "flac" or "at9" or "xvag" or "hca" or "adx" or "opus";

    internal static bool Supports(string codec) => codec is "wav" or "ogg" || Compressed(codec);

    internal static byte[] Extract(USoundWave wave, string format, int? durationMs = null, string? audioFormat = null)
    {
        if (!wave.bStreaming && wave.CompressedFormatData?.Formats is { Count: > 1 } formats)
        {
            if (audioFormat == null) throw new SelectionError("ambiguous_source");
            foreach (var (name, bulk) in formats)
            {
                if (name.Text != audioFormat) continue;
                if (durationMs != null && bulk.GetDataSize() > 64 * 1024 * 1024)
                    throw new NotSupportedException();
                var payload = bulk.Data;
                if (payload is not { Length: > 0 }) throw new InvalidDataException();
                return Convert(payload, format, durationMs, name.Text.Split('_')[0].ToLowerInvariant());
            }
            throw new SelectionError("not_found");
        }
        if (audioFormat != null) throw new SelectionError("not_found");
        if (wave.bStreaming)
        {
            var platform = wave.RunningPlatformData ?? throw new InvalidDataException();
            if (platform.NumChunks <= 0 || platform.Chunks.Length != platform.NumChunks)
                throw new InvalidDataException();
            if (platform.Chunks.Sum(chunk => (long?)chunk?.AudioDataSize) > int.MaxValue)
                throw new InvalidDataException();
            foreach (var chunk in platform.Chunks)
            {
                if (chunk == null || chunk.AudioDataSize <= 0 || chunk.AudioDataSize > chunk.DataSize ||
                    chunk.BulkData.Data is not { } bytes || bytes.Length < chunk.AudioDataSize)
                    throw new InvalidDataException();
            }
            if (platform.AudioFormat.Text.Split('_')[0] is not ("BINKA" or "RADA" or "OPUS" or "OGG") &&
                !platform.Chunks[0].BulkData.Data.AsSpan().StartsWith("RIFF"u8))
                throw new NotSupportedException();
        }
        wave.Decode(false, out var codec, out var data);
        return Convert(data ?? throw new InvalidDataException(), format, durationMs, codec.Split('_')[0].ToLowerInvariant());
    }

    internal static byte[] Convert(byte[] data, string format, int? durationMs = null, string codec = "")
    {
        if (Compressed(codec))
        {
            if (data.Length == 0) throw new InvalidDataException();
            if (format == "audio") return data;
            data = codec switch
            {
                "hca" => CUE4Parse.UE4.Criware.Decoders.HCA.HcaWaveStream.ConvertHcaToWav([.. data, 0, 0], 0),
                "adx" => new VGAudio.Containers.Wave.WaveWriter().GetFile(new VGAudio.Containers.Adx.AdxReader().Read(data)),
                _ => AudioTools.Decode(data, codec)
            };
            if (!data.AsSpan().StartsWith("RIFF"u8)) throw new InvalidDataException();
        }
        if (data.AsSpan().StartsWith("RIFF"u8))
        {
            var wave = CheckWave(data);
            if (durationMs is int ms)
            {
                var clipFrames = Limit(wave.Length / (wave.Channels * 2), wave.Rate, ms);
                using var clip = new MemoryStream();
                using var header = new BinaryWriter(clip);
                WriteHeader(header, wave.Channels, wave.Rate, clipFrames * wave.Channels * 2);
                header.Write(data.AsSpan(wave.Offset, clipFrames * wave.Channels * 2));
                return clip.ToArray();
            }
            return data;
        }
        if (!data.AsSpan().StartsWith("OggS"u8)) throw new NotSupportedException();
        using var reader = new VorbisReader(new MemoryStream(data), true);
        if (reader.Channels is < 1 or > 2 || reader.SampleRate is < 1 or > 384000)
            throw new NotSupportedException();
        var frames = reader.TotalSamples;
        if (frames <= 0 || frames > (int.MaxValue - 44) / (2 * reader.Channels))
            throw new InvalidDataException();
        var target = durationMs is int msLimit ? Limit((int)frames, reader.SampleRate, msLimit) : (int)frames;
        var length = target * reader.Channels * 2;
        using var output = new MemoryStream();
        using var writer = new BinaryWriter(output);
        WriteHeader(writer, reader.Channels, reader.SampleRate, length);
        var samples = new float[8192];
        int count;
        var remaining = length;
        while (remaining > 0 && (count = reader.ReadSamples(samples, 0, Math.Min(samples.Length, remaining / 2))) > 0)
        {
            remaining -= count * 2;
            if (remaining < 0) throw new InvalidDataException();
            if (format == "audio") continue;
            for (var i = 0; i < count; i++)
                writer.Write((short)Math.Clamp(samples[i] * 32768, short.MinValue, short.MaxValue));
        }
        if (target == frames && reader.ReadSamples(samples, 0, samples.Length) != 0)
            throw new InvalidDataException();
        if (remaining != 0 || reader.Streams.Count != 1) throw new InvalidDataException();
        return format == "audio" ? data : output.ToArray();
    }

    private static int Limit(int frames, int rate, int milliseconds)
    {
        var count = Math.Min(frames, (long)rate * milliseconds / 1000);
        if (count < 1) throw new SelectionError("invalid_argument");
        return (int)count;
    }

    private static void WriteHeader(BinaryWriter writer, int channels, int rate, int length)
    {
        writer.Write("RIFF"u8);
        writer.Write(length + 36);
        writer.Write("WAVEfmt "u8);
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)channels);
        writer.Write(rate);
        writer.Write(rate * channels * 2);
        writer.Write((short)(channels * 2));
        writer.Write((short)16);
        writer.Write("data"u8);
        writer.Write(length);
    }

    private static (int Channels, int Rate, int Offset, int Length) CheckWave(ReadOnlySpan<byte> data)
    {
        if (data.Length < 44 || !data[8..12].SequenceEqual("WAVE"u8) ||
            BinaryPrimitives.ReadInt32LittleEndian(data[4..]) != data.Length - 8)
            throw new InvalidDataException();
        int alignment = 0;
        int rate = 0, start = 0, length = 0;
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
                rate = BinaryPrimitives.ReadInt32LittleEndian(chunk[4..]);
                if (rate is < 1 or > 384000 || BinaryPrimitives.ReadInt32LittleEndian(chunk[8..]) != rate * alignment ||
                    BinaryPrimitives.ReadUInt16LittleEndian(chunk[12..]) != alignment)
                    throw new InvalidDataException();
            }
            if (tag.SequenceEqual("data"u8))
            {
                if (start != 0 || alignment == 0 || size == 0 || size % alignment != 0) throw new InvalidDataException();
                start = offset - size;
                length = size;
            }
        }
        if (start == 0) throw new InvalidDataException();
        return (alignment / 2, rate, start, length);
    }
}
