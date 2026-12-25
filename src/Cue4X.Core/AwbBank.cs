using System.Buffers.Binary;
using System.Globalization;
using CUE4Parse.FileProvider.Objects;
using CUE4Parse.UE4.Criware.Readers;

namespace Cue4X.Core;

internal sealed class AwbBank : MediaBank
{
    internal AwbBank(GameFile file) : base(file) => Parse();

    internal AwbBank(byte[] bytes) : base(bytes) => Parse();

    internal int DirectorySize { get; private set; }

    private void Parse()
    {
        Require(data.Length >= 16);
        if (!data.AsSpan(0, 4).SequenceEqual("AFS2"u8) || data[4] != 1 ||
            data[5] is not (2 or 4) || Short(6) != 2 || Short(14) != 0)
            throw new SelectionError("unsupported");

        var count = Word(8);
        if (count is 0 or > 100000) throw new SelectionError("unsupported");
        int width = data[5];
        var alignment = Short(12);
        var table = 16 + (int)count * 2;
        var header = table + ((int)count + 1) * width;
        DirectorySize = header;
        Require(header <= data.Length && alignment > 0 && (alignment & (alignment - 1)) == 0);
        uint Boundary(int index) => width == 2 ? Short(table + index * width) : Word(table + index * width);

        Require(Boundary(0) >= header && Boundary((int)count) == data.Length);
        // The Stream overload reads the plain directory directly. Upstream aligns
        // both ends, so its intermediate lengths include the next track's padding.
        using var reader = new AwbReader(new MemoryStream(data, writable: false));
        for (var i = 0; i < reader.Waves.Count; i++)
        {
            var wave = reader.Waves[i];
            var end = Boundary(i + 1);
            Require(wave.Offset >= header && wave.Offset < end && end <= data.Length);
            var start = (int)wave.Offset;
            var size = (int)end - start;
            PlainAdx(data.AsSpan(start, size));
            Add(new("awb/adx", wave.WaveId.ToString(CultureInfo.InvariantCulture), start, size));
        }
    }

    private ushort Short(int at) => BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(at));

    private static void PlainAdx(ReadOnlySpan<byte> track)
    {
        // Standard mono/stereo ADX v3 or v4, revision zero (no scrambling).
        if (track.Length < 20 || track[0] != 0x80 || track[1] != 0 ||
            track[4] != 3 || track[5] != 18 || track[6] != 4 || track[7] is not (1 or 2) ||
            track[18] is not (3 or 4) || track[19] != 0)
            throw new SelectionError("unsupported");

        var start = 4 + BinaryPrimitives.ReadUInt16BigEndian(track[2..]);
        var samples = BinaryPrimitives.ReadUInt32BigEndian(track[12..]);
        Require(start >= 26 && start <= track.Length && track[..start].EndsWith("(c)CRI"u8) &&
            BinaryPrimitives.ReadUInt32BigEndian(track[8..]) > 0 && samples > 0 &&
            (samples + 31L) / 32 * 18 * track[7] <= track.Length - start);
    }

    internal override Inspection Page() => new("", null, "awb", null, new Inspection.ChildrenList(Entries.Count, i =>
    {
        var entry = Entries[i];
        return new($"/{i}", entry.Id, entry.Source, new { index = i, offset = entry.Offset, bytes = entry.Bytes });
    }));
}
