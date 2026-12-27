using System.Text.Json;
using Xunit;
using Cue4X.Core;
using NAudio.Wave;

namespace Cue4X.Tests;

public sealed class BankTests(CliHost host) : CliTestBase(host)
{
    [Fact]
    public async Task BankDiscovery()
    {
        var exportSchema = await Success("schema", "export");
        var schema = JsonLine(exportSchema);
        Assert.Contains("media", schema.GetProperty("conversions").EnumerateArray().Select(value => value.GetString()));
        Assert.Contains("--media-index", exportSchema);
        Assert.Contains("mediaId", schema.ToString());
        Assert.Contains("fsb/pcm8", exportSchema);
        Assert.Contains("fsb/pcm32", exportSchema);
        Assert.Contains("fsb/gcadpcm", exportSchema);
        Assert.Contains("fsb/pcm16", exportSchema);
        Assert.Contains("fsb/mpeg", exportSchema);
        Assert.Contains("fsb/vorbis", exportSchema);
        Assert.Contains("fsb/fadpcm", exportSchema);
        Assert.Contains("awb/adx", exportSchema);
        var exportHelp = await Success("help", "export");
        Assert.Contains("PCM16", exportHelp);
        Assert.Contains("IMA ADPCM", exportHelp);
        Assert.Contains("BNK", exportHelp);
        var inspectHelp = await Success("help", "inspect");
        Assert.Contains("awb", inspectHelp);
        Assert.Contains("fsb", inspectHelp);
        Assert.Contains("bnk", inspectHelp);
        var inspectSchema = await Success("schema", "inspect");
        Assert.Contains("channels", inspectSchema);
        Assert.Contains("bank row", inspectSchema);
        Assert.Contains("association", inspectSchema);
    }

    // Two synthetic 48 kHz mono blocks with different predictors and nonzero alignment fill.
    private static void WriteStereoBlocks(byte[] block, bool ima, int value)
    {
        for (var frame = 0; frame < 2; frame++)
        {
            var level = value + 2 * frame;
            if (ima)
            {
                // Two predictor headers, then alternating four-byte channel groups.
                block[frame * 72] = (byte)level;
                block[frame * 72 + 4] = (byte)(level + 10);
                for (var group = 0; group < 8; group++)
                {
                    Array.Fill(block, (byte)0x11, frame * 72 + 8 + group * 8, 4);
                    Array.Fill(block, (byte)0x99, frame * 72 + 12 + group * 8, 4);
                }
            }
            else
            {
                // Whole channel blocks alternate. Zero coefficients and shifts give signed unit scale.
                Array.Fill(block, (byte)(level * 17), frame * 280 + 12, 128);
                Array.Fill(block, (byte)((16 - level) * 17), frame * 280 + 152, 128);
            }
        }
    }

    private static byte[] Blocks(bool ima, bool stereo = false)
    {
        var size = (ima ? 36 : 140) * (stereo ? 4 : 1);
        var stride = (size + 31) & ~31;
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write("FSB5"u8);
        writer.Write(1);
        writer.Write(2);
        writer.Write(16);
        writer.Write(0);
        writer.Write(stride + size);
        writer.Write(ima ? 7 : 16);
        writer.Write(new byte[32]);
        var header = (ima ? 64UL : 256UL) * (stereo ? 2UL : 1UL) << 34 | (stereo ? 50UL : 18UL);
        writer.Write(header);
        writer.Write(header | (ulong)stride << 2);
        foreach (var value in new byte[] { 1, 2 })
        {
            var block = new byte[size];
            if (stereo) WriteStereoBlocks(block, ima, value);
            else if (ima) block[0] = value;
            else Array.Fill(block, (byte)(value * 17), 12, 128);
            writer.Write(block);
            if (value == 1) writer.Write(Enumerable.Repeat((byte)255, stride - size).ToArray());
        }
        return stream.ToArray();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void StereoCompressedBlocks(bool ima)
    {
        var bank = new FmodBank(Blocks(ima, stereo: true));
        var bytes = bank.Read(bank.Entries[1]);
        using var reader = new WaveFileReader(new MemoryStream(bytes));
        Assert.Equal(48000, reader.WaveFormat.SampleRate);
        Assert.Equal(2, reader.WaveFormat.Channels);
        Assert.Equal(16, reader.WaveFormat.BitsPerSample);
        var frames = ima ? 64 : 256;
        Assert.Equal(2L * frames, reader.SampleCount);
        foreach (var level in new[] { 2, 4 })
        {
            for (var i = 0; i < frames; i++)
            {
                // IMA index zero stays at step 7. Codes 1 and 9 move by +1 and -1 after the predictor.
                var left = ima ? level + i : level;
                var right = ima ? level + 10 - i : -level;
                Assert.Equal(new[] { left / 32768f, right / 32768f }, reader.ReadNextSampleFrame());
            }
        }
    }

    private static void Wave(byte[] bytes, int count, int value)
    {
        using var reader = new WaveFileReader(new MemoryStream(bytes));
        Assert.Equal(48000, reader.WaveFormat.SampleRate);
        Assert.Equal(1, reader.WaveFormat.Channels);
        Assert.Equal(16, reader.WaveFormat.BitsPerSample);
        Assert.Equal((long)count, reader.SampleCount);
        for (var i = 0; i < count; i++)
            Assert.Equal(value / 32768f, Assert.Single(reader.ReadNextSampleFrame()!));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void CompressedBlocks(bool ima)
    {
        var bytes = Blocks(ima);
        var bank = new FmodBank(bytes);
        Assert.Equal(2, bank.Entries.Count);
        for (var i = 0; i < 2; i++)
        {
            var entry = bank.Entries[i];
            Assert.Equal(ima ? 36 : 140, entry.Bytes);
            Assert.Equal(76 + i * (ima ? 64 : 160), entry.Offset);
            Wave(bank.Read(entry), ima ? 64 : 256, i + 1);
        }
        void Reject(string code) => Assert.Equal(code, Assert.Throws<SelectionError>(() => new FmodBank(bytes)).Code);
        bytes[69] = 0;
        Reject("decode_failed");
        bytes[69] = 255;
        Reject("decode_failed");
        if (ima)
        {
            bytes[69] = 1;
            bytes[78] = 89;
            Reject("decode_failed");
        }
        bytes[24] = 99;
        Reject("unsupported");
        Assert.Throws<SelectionError>(() => new FmodBank(bytes[..20]));
    }

    // Three short-mode packets with absent floors synthesize silence.
    private static byte[] Silence() => [
        .. "FSB5"u8, 1,0,0,0, 1,0,0,0, 16,0,0,0, 0,0,0,0, 11,0,0,0, 15,0,0,0,
        .. new byte[32], 19,0,0,0,0,4,0,0, 8,0,0,22, 182,163,11,7,
        1,0,0, 1,0,0, 1,0,0, 0,0
    ];

    // Zero side information and main data encode silence. MPEG-1 mono
    // 128/160 kbps (second frame padded), then MPEG-2 stereo 64 kbps.
    private static readonly byte[] First = [0xff, 0xfb, 0x90, 0xc0, .. new byte[413]];
    private static readonly byte[] Second = [0xff, 0xfb, 0xa2, 0xc0, .. new byte[519]];
    private static readonly byte[] Stereo = [0xff, 0xf3, 0x84, 0, .. new byte[188]];

    private static byte[] Mpeg()
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write("FSB5"u8);
        writer.Write(1);
        writer.Write(2);
        writer.Write(16);
        writer.Write(0);
        writer.Write(960 + Stereo.Length);
        writer.Write(11);
        writer.Write(new byte[32]);
        writer.Write(2304UL << 34 | 16UL);
        writer.Write(576UL << 34 | 30UL << 7 | 44UL);
        writer.Write(First);
        writer.Write(new byte[] { 255, 251, 144 });
        writer.Write(Second);
        writer.Write((byte)255);
        writer.Write(new byte[16]);
        writer.Write(Stereo);
        return stream.ToArray();
    }

    [Fact]
    public void MpegFrames()
    {
        var bank = new FmodBank(Mpeg());
        Assert.Equal(960, bank.Entries[0].Bytes);
        Assert.Equal(1036, bank.Entries[1].Offset);
        Assert.Equal(First.Concat(Second).ToArray(), bank.Read(bank.Entries[0]));
        Assert.Equal(Stereo, bank.Read(bank.Entries[1]));

        void Reject(int index, byte value, string code = "decode_failed")
        {
            var bytes = Mpeg();
            bytes[index] = value;
            Assert.Equal(code, Assert.Throws<SelectionError>(() => new FmodBank(bytes)).Code);
        }
        Reject(60, 80, "unsupported");
        Reject(68, 172);
        Reject(76, 0);
        Reject(77, 0xfd, "unsupported");
        Reject(78, 0xf0);
        Reject(79, 0);
        Reject(496, 0);
        Reject(498, 0xe2);
        Reject(1020, 1);
        Reject(1038, 0x94);
    }

    [Fact]
    public void VorbisSilence()
    {
        var bank = new FmodBank(Silence());
        var ogg = bank.Read(Assert.Single(bank.Entries));
        var packets = new List<byte[]>();
        var packet = new List<byte>();
        for (var page = 0; page < ogg.Length;)
        {
            Assert.Equal("OggS"u8.ToArray(), ogg[page..(page + 4)]);
            var body = page + 27 + ogg[page + 26];
            foreach (var length in ogg.AsSpan(page + 27, ogg[page + 26]))
            {
                packet.AddRange(ogg[body..(body + length)]);
                body += length;
                if (length == 255) continue;
                packets.Add(packet.ToArray());
                packet.Clear();
            }
            Assert.Equal(body == ogg.Length, (ogg[page + 5] & 4) != 0);
            page = body;
        }
        Assert.Empty(packet);
        Assert.Equal(6, packets.Count);
        for (var i = 0; i < 3; i++)
        {
            Assert.Equal(1 + 2 * i, packets[i][0]);
            Assert.Equal("vorbis"u8.ToArray(), packets[i][1..7]);
            Assert.Equal(new byte[] { 0 }, packets[i + 3]);
        }

        using var reader = new NVorbis.VorbisReader(new MemoryStream(ogg), true);
        Assert.Equal(48000, reader.SampleRate);
        Assert.Equal(1, reader.Channels);
        var pcm = new float[512];
        Assert.Equal(256, reader.ReadSamples(pcm, 0, pcm.Length));
        Assert.All(pcm, value => Assert.Equal(0f, value));
    }

    [Fact]
    public void VorbisBoundaries()
    {
        var one = Silence();
        byte[] pair = [.. one[..76], .. one[60..76], .. one[76..], .. new byte[21], .. one[76..]];
        pair[8] = 2;
        pair[12] = 32;
        pair[20] = 43;
        pair[76] |= 128;
        var bank = new FmodBank(pair);
        Assert.Equal(124, bank.Entries[1].Offset);
        Assert.Equal(11, bank.Entries[0].Bytes);
        foreach (var at in new[] { 68, 92, 94, 101, 123 })
        {
            var invalid = pair.ToArray();
            invalid[at] = 127;
            Assert.Throws<SelectionError>(() => new FmodBank(invalid));
        }
        pair[92] = 32; // The packet would consume the next track's length.
        Assert.Throws<SelectionError>(() => new FmodBank(pair));
    }

    private static byte[] Dsp() => [
        .. "FSB5"u8, 1,0,0,0, 1,0,0,0, 58,0,0,0, 0,0,0,0, 8,0,0,0, 6,0,0,0,
        .. new byte[32], 19,0,0,0,56,0,0,0, 92,0,0,14,
        4,0, .. new byte[44], 0,0x48, .. new byte[6]
    ];

    private static byte[] Pulses(int channels, bool planar)
    {
        var mode = Array.IndexOf(new[] { 1, 2, 6, 8 }, channels);
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write("FSB5"u8);
        writer.Write(1);
        writer.Write(1);
        writer.Write(12 + 46 * channels);
        writer.Write(0);
        writer.Write(16 * channels);
        writer.Write(6);
        writer.Write(0);
        writer.Write(planar ? 2 : 0);
        writer.Write(new byte[24]);
        writer.Write(28UL << 34 | (uint)mode << 5 | 19u);
        writer.Write(7 << 25 | 46 * channels << 1);
        var planes = new List<byte[]>();
        for (var channel = 0; channel < channels; channel++)
        {
            writer.Write((byte)(8 - channel));
            writer.Write(new byte[45]);
            planes.Add([0, .. new byte[6], (byte)(7 - channel), 0, (byte)((channel + 1) << 4), .. new byte[6]]);
        }
        if (planar)
            foreach (var plane in planes) writer.Write(plane);
        else
            for (var at = 0; at < 16; at += 2)
                foreach (var plane in planes) writer.Write(plane, at, 2);
        return stream.ToArray();
    }

    private static void CheckPulses(byte[] wav, int channels)
    {
        Assert.Equal(46 + 56 * channels, wav.Length);
        Assert.Equal(wav.Length - 8, BitConverter.ToInt32(wav, 4));
        using var wave = new WaveFileReader(new MemoryStream(wav));
        Assert.Equal(48000, wave.WaveFormat.SampleRate);
        Assert.Equal(channels, wave.WaveFormat.Channels);
        Assert.Equal(16, wave.WaveFormat.BitsPerSample);
        Assert.Equal(28, wave.SampleCount);
        var previous = new int[channels];
        for (var frame = 0; frame < 28; frame++)
        {
            var actual = wave.ReadNextSampleFrame()!;
            for (var channel = 0; channel < channels; channel++)
            {
                // The last channel's second impulse is the signed nibble 0x8.
                var pulse = frame switch { 13 => 7 - channel, 14 => channel == 7 ? -8 : channel + 1, _ => 0 };
                previous[channel] = pulse + ((previous[channel] * (8 - channel) + 4) >> 3);
                Assert.Equal(previous[channel], (int)(actual[channel] * 32768));
            }
        }
    }

    [Theory]
    [InlineData(2)]
    [InlineData(6)]
    [InlineData(8)]
    public void DspChannels(int channels)
    {
        foreach (var planar in new[] { false, true })
        {
            var bytes = Pulses(channels, planar);
            var bank = new FmodBank(bytes);
            var track = Assert.Single(bank.Entries);
            Assert.Equal(channels, track.Channels);
            Assert.Equal(16 * channels, track.Bytes);
            CheckPulses(bank.Read(track), channels);
            var truncated = bytes[..^1];
            truncated[20]--;
            Assert.Throws<SelectionError>(() => new FmodBank(truncated));
            foreach (var at in new[] { 68, 108 + 46 * (channels - 1), bytes.Length - (planar ? 8 : 6 * channels + 2) })
            {
                var invalid = bytes.ToArray();
                invalid[at] = 128;
                Assert.Throws<SelectionError>(() => new FmodBank(invalid));
            }
        }
        var ambiguous = Pulses(channels, true);
        ambiguous[20] += 16;
        Assert.Throws<SelectionError>(() => new FmodBank([.. ambiguous, .. new byte[16]]));
    }

    [Fact]
    public void DspCoefficients()
    {
        var bytes = Dsp();
        var bank = new FmodBank(bytes);
        var track = Assert.Single(bank.Entries);
        Assert.Equal("fsb/gcadpcm", track.Source);
        Assert.Equal(118, track.Offset);
        using var wave = new WaveFileReader(new MemoryStream(bank.Read(track)));
        Assert.Equal(14, wave.SampleCount);
        // Predictor 0 adds half the preceding sample, rounding toward positive infinity on ties.
        Assert.Equal(new short[] { 4, -6, -3, -1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 },
            Enumerable.Range(0, 14).Select(_ => (short)(wave.ReadNextSampleFrame()![0] * 32768)));
        bytes[118] = 128;
        Assert.Throws<SelectionError>(() => new FmodBank(bytes));
        bytes[68] = 90;
        Assert.Throws<SelectionError>(() => new FmodBank(bytes));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task BankMedia(bool independent)
    {
        var directory = Directory.CreateTempSubdirectory();
        var profile = Path.Combine(directory.FullName, "demo.json");
        var config = directory.CreateSubdirectory("config").FullName;
        var root = directory.CreateSubdirectory("data");
        var output = Path.Combine(directory.FullName, "out");
        async Task<JsonElement> Check(int exit, string? code, params string[] args)
        {
            var result = await Run(independent ? [.. args, "--no-daemon"] : args, directory.FullName, config, profile);
            Assert.True(result.Exit == exit, result.Stderr);
            if (code == null) Assert.Empty(result.Stderr);
            else Assert.Equal(code, JsonLine(result.Stderr).GetProperty("code").GetString());
            if (exit is 0 or 6) return JsonLine(result.Stdout).GetProperty("items");
            Assert.Empty(result.Stdout);
            return default;
        }
        try
        {
            File.WriteAllText(profile, """{"game":"GAME_UE4_27","root":"data"}""");
            var pak = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Audio.pak"));
            File.WriteAllBytes(Path.Combine(root.FullName, "Audio.pak"), pak);
            byte[] first = [1, 3, 5];
            byte[] second = [2, 4];
            byte[] bank = [
                .. "BKHD"u8, 8,0,0,0, 140,0,0,0, 1,0,0,0,
                .. "DIDX"u8, 24,0,0,0, 42,0,0,0, 0,0,0,0, 3,0,0,0,
                42,0,0,0, 3,0,0,0, 2,0,0,0,
                .. "DATA"u8, 5,0,0,0, .. first, .. second,
                .. "HIRC"u8, 14,0,0,0, 1,0,0,0, 4,5,0,0,0, 7,0,0,0, 0
            ];
            byte[] pack = [
                .. "AKPK"u8, 80,0,0,0, 1,0,0,0, 4,0,0,0, 4,0,0,0, 24,0,0,0, 28,0,0,0,
                0,0,0,0, 0,0,0,0,
                1,0,0,0, 9,0,0,0, 2,0,0,0, 3,0,0,0, 44,0,0,0, 0,0,0,0,
                1,0,0,0, 5,0,0,0, 1,0,0,0, 1,0,0,0, 2,0,0,0, 91,0,0,0, 0,0,0,0,
                .. first, .. second
            ];
            byte[] nested = [
                .. "AKPK"u8, 52,0,0,0, 1,0,0,0, 4,0,0,0, 24,0,0,0, 4,0,0,0, 0,0,0,0,
                0,0,0,0, 1,0,0,0, 10,0,0,0, 1,0,0,0, (byte)bank.Length,0,0,0, 60,0,0,0,
                3,0,0,0, 0,0,0,0, .. bank
            ];
            File.WriteAllBytes(Path.Combine(root.FullName, "Nested.pck"), nested);
            File.WriteAllBytes(Path.Combine(root.FullName, "Missing.pck"), pack[..91]);
            File.WriteAllBytes(Path.Combine(root.FullName, "Toolbox.bnk"), bank);
            File.WriteAllBytes(Path.Combine(root.FullName, "Streams.pck"), pack);
            File.WriteAllBytes(Path.Combine(root.FullName, "Damaged.bnk"), bank[..50]);
            // FSB5 v1, PCM16 mono at 48 kHz. Two equal names, offsets 0 and 32.
            byte[] pulse = [0, 0, 0, 64, 0, 0, 0, 192];
            byte[] solo = [
                .. "FSB5"u8, 1,0,0,0, 1,0,0,0, 8,0,0,0, 0,0,0,0, 8,0,0,0, 2,0,0,0,
                .. new byte[32], 18,0,0,0,16,0,0,0, .. pulse
            ];
            byte[] pair = [
                .. "FSB5"u8, 1,0,0,0, 2,0,0,0, 16,0,0,0, 12,0,0,0, 36,0,0,0, 2,0,0,0,
                .. new byte[32], 18,0,0,0,16,0,0,0, 146,0,0,0,8,0,0,0,
                8,0,0,0,10,0,0,0, .. "a\0a\0"u8, .. pulse, .. new byte[24], 1,0,255,255
            ];
            byte[] studio = [
                .. "RIFF"u8, 156,0,0,0, .. "FEV SNDH"u8, 12,0,0,0, 2,0,8,0,
                40,0,0,0, 124,0,0,0, .. "SND "u8, 124,0,0,0, .. pair
            ];
            void Save(string name, byte[] content) => File.WriteAllBytes(Path.Combine(root.FullName, name), content);
            Save("Question.bnk", independent ? WwiseTests.Modern([8,0,0,0], WwiseTests.ModernPlay(2)) : WwiseTests.Bank([8,0,0,0], WwiseTests.Play(8, 10, 2), WwiseTests.Sound(10, 42)));
            var answer = independent ? WwiseTests.Modern([], WwiseTests.ModernSound()) : WwiseTests.Bank([], WwiseTests.Sound(10, 42));
            answer[12] = 2;
            answer[^1] = 73;
            Save("Answer.bnk", answer);
            Save("Links.bnk", WwiseTests.Bank([8,0,0,0, 9,0,0,0], WwiseTests.Play(8, 10), WwiseTests.Play(9, 11),
                WwiseTests.Sound(10, 42), WwiseTests.Sound(11, 43, 2)));
            Save("43.wem", [0,0]);
            Save("Pulse.fsb", solo);
            Save("Frames.fsb", Mpeg());
            var damaged = Mpeg();
            damaged[496] = 0;
            Save("Gap.fsb", damaged);
            Save("Silence.fsb", Silence());
            var unknownSetup = Silence();
            unknownSetup[72] ^= 1;
            Save("Unknown.fsb", unknownSetup);
            var brokenPacket = Silence();
            brokenPacket[82] = 4;
            Save("Broken.fsb", brokenPacket);
            byte[] quiet = [
                .. "RIFF"u8, 120,0,0,0, .. "FEV SNDH"u8, 12,0,0,0, 2,0,8,0,
                40,0,0,0, 87,0,0,0, .. "SND "u8, 87,0,0,0, .. Silence(), 0
            ];
            Save("Quiet.bank", quiet);
            var wide = solo.ToArray();
            wide[24] = 4;
            wide[60] = 50; // Stereo, one frame, signed min and max.
            wide[64] = 4;
            byte[] extremes = [0,0,0,128, 255,255,255,127];
            extremes.CopyTo(wide, 68);
            Save("Wide.fsb", wide);
            wide[64] = 8;
            Save("ShortWide.fsb", wide);
            var narrow = solo.ToArray();
            narrow[24] = 1;
            narrow[64] = 12;
            narrow[68] = 0;
            narrow[69] = 128;
            narrow[70] = 255;
            Save("Narrow.fsb", narrow);
            Save("PulsePair.fsb", Pulses(2, false));
            Save("CutPair.fsb", Pulses(2, true)[..^1]);
            Save("Blocks.fsb", Blocks(true));
            Save("Cut.fsb", Blocks(false)[..^1]);
            Save("Pair.bank", studio);
            Save("Empty.bank", "RIFF\u0004\0\0\0FEV "u8.ToArray());
            Save("Short.bank", studio[..^1]);
            studio[24] = 41;
            Save("Range.bank", studio);
            solo[24] = 15;
            Save("Codec.fsb", solo);
            pair[68] = 18;
            Save("Overlap.fsb", pair);
            // AFS2 duplicate IDs, 16-byte alignment. Raw ends are 100 and 180.
            byte[] adx = [
                128,0,0,28, 3,18,4,1, 0,0,187,128, 0,0,0,32, 1,244,3,0,
                .. new byte[6], .. "(c)CRI"u8, .. new byte[18], 128,1,0,14, .. new byte[14]
            ];
            var other = adx.ToArray();
            other[34] = 17;
            byte[] waves = [
                .. "AFS2"u8, 1,4,2,0, 2,0,0,0, 16,0,0,0, 7,0,7,0,
                32,0,0,0, 100,0,0,0, 180,0,0,0, .. adx, .. new byte[12], .. other
            ];
            using (var reader = new CUE4Parse.UE4.Criware.Readers.AwbReader(new MemoryStream(waves)))
            {
                using var firstStream = reader.GetWaveSubfileStream(reader.Waves[0]);
                using var copy = new MemoryStream();
                firstStream.CopyTo(copy);
                Assert.Equal(waves[32..112], copy.ToArray());
                Assert.Equal(112, reader.Waves[1].Offset);
                Assert.Equal(other.Length, reader.Waves[1].Length);
            }
            static byte[] Sheet(string field, byte[] content)
            {
                byte[] names = System.Text.Encoding.UTF8.GetBytes($"Header\0{field}\0");
                var start = 45 + names.Length;
                byte[] sheet = [
                    .. "@UTF"u8, 0,0,0,0, 0,1,0,29, 0,0,0,37, 0,0,0,(byte)(start - 8),
                    0,0,0,0, 0,1,0,8, 0,0,0,1, 0x5b,0,0,0,7,
                    0,0,0,0, 0,0,0,(byte)content.Length, .. names, .. content
                ];
                System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(sheet.AsSpan(4), sheet.Length - 8);
                return sheet;
            }
            var embedded = Sheet("AwbFile", waves);
            var streamed = Sheet("StreamAwbAfs2Header", waves[..32]);
            Save("Memory.acb", embedded);
            Save("Voices.acb", streamed);
            Save("Absent.acb", streamed);
            Save("Mismatch.acb", streamed);
            Save("Mismatch.awb", [.. waves[..16], 9, .. waves[17..]]);
            Save("Mixed.awb", waves);
            Save("Mixed.acb", Sheet("StreamAwbAfs2Header", [.. waves[..32], .. waves[..32]]));
            byte[] duplicate = [
                .. streamed[..24], 0,2,0,16, 0,0,0,1, .. streamed[32..37], .. streamed[32..45], .. streamed[37..]
            ];
            duplicate[7] += 13;
            duplicate[11] += 5;
            duplicate[15] += 13;
            duplicate[19] += 13;
            Save("Duplicate.acb", duplicate);
            Save("Empty.acb", Sheet("AwbFile", []));
            Save("Short.acb", embedded[..^1]);
            var invalid = embedded.ToArray();
            invalid[40] = 1;
            Save("Range.acb", invalid);
            Save("Voices.awb", waves);
            Save("Cut.awb", waves[..^1]);
            Save("Zero.awb", new byte[16]);
            waves[24] = 31;
            Save("Invalid.awb", waves);
            waves[24] = 100;
            var unknown = other.ToArray();
            unknown[19] = 1;
            Save("Unknown.awb", [.. waves[..112], .. unknown]);
            var files = await Check(0, null, "search", ".", "--kind", "file", "--limit", "100");
            string Track(string name) => files.EnumerateArray()
                .Single(file => Path.GetFileName(file.GetProperty("path").GetString()) == name)
                .GetProperty("id").GetString()!;

            var links = (await Check(0, null, "inspect", Track("Links.bnk")))[0].GetProperty("value").GetProperty("association");
            var wwise = JsonLine(await Success("schema", "inspect")).GetProperty("result").GetProperty("modes").GetProperty("wwise");
            AssertRequired(wwise, links);
            foreach (var link in links.GetProperty("links").EnumerateArray())
                AssertRequired(wwise, link, "linkRequired");
            Assert.Equal("matched", links.GetProperty("status").GetString());
            Assert.Equal(1, links.GetProperty("links")[0].GetProperty("index").GetInt32());
            Assert.Equal(Track("43.wem"), links.GetProperty("links")[1].GetProperty("fileId").GetString());
            var question = Track("Question.bnk");
            var basic = (await Check(0, null, "inspect", question))[0].GetProperty("value").GetProperty("association");
            Assert.Equal("crossBank", basic.GetProperty("links")[0].GetProperty("status").GetString());
            var evidence = (await Check(0, null, "inspect", question, "--cross-bank"))[0].GetProperty("value").GetProperty("association");
            Assert.False(evidence.GetProperty("complete").GetBoolean()); // Damaged.bnk
            var hit = Assert.Single(evidence.GetProperty("links").EnumerateArray());
            Assert.Equal("candidate", hit.GetProperty("status").GetString());
            Assert.Equal(Track("Answer.bnk"), hit.GetProperty("targetFileId").GetString());
            var manifest = Path.Combine(directory.FullName, "inspect.txt");
            File.WriteAllLines(manifest, [Track("Links.bnk"), question, Track("Damaged.bnk"), question, Track("43.wem")]);
            var inspected = await Check(6, "partial", "inspect", "--ids-file", manifest, "--cross-bank");
            Assert.True(JsonElement.DeepEquals(links, inspected[0].GetProperty("result").GetProperty("items")[0].GetProperty("value").GetProperty("association")));
            Assert.True(JsonElement.DeepEquals(evidence, inspected[1].GetProperty("result").GetProperty("items")[0].GetProperty("value").GetProperty("association")));
            Assert.Equal("decode_failed", inspected[2].GetProperty("error").GetProperty("code").GetString());
            Assert.True(JsonElement.DeepEquals(inspected[1], inspected[3]));
            Assert.True(inspected[4].TryGetProperty("error", out _));
            var extracted = (await Check(0, null, "export", hit.GetProperty("targetFileId").GetString()!,
                "--format", "media", "--output", "answer"))[0].GetProperty("artifacts")[0];
            Assert.Equal(hit.GetProperty("index").GetInt32(), extracted.GetProperty("index").GetInt32());
            Assert.Equal(2, extracted.GetProperty("bytes").GetInt32());
            Assert.Equal(new byte[] { 0, 73 }, File.ReadAllBytes(extracted.GetProperty("path").GetString()!));
            await Check(2, "invalid_argument", "inspect", Track("43.wem"), "--cross-bank");
            var toolbox = Track("Toolbox.bnk");
            var streams = Track("Streams.pck");
            var broken = Track("Damaged.bnk");
            var missing = Track("Missing.pck");
            var packaged = Track("Nested.pck");
            var page = await Run(["inspect", toolbox, "--limit", "1", .. independent ? new[] { "--no-daemon" } : Array.Empty<string>()],
                directory.FullName, config, profile);
            Assert.Empty(page.Stderr);
            Assert.Equal(0, page.Exit);
            var response = JsonLine(page.Stdout);
            var rows = response.GetProperty("items");
            Assert.Single(rows.EnumerateArray());
            var next = response.GetProperty("next").GetString()!;
            await Check(2, "invalid_cursor", "inspect", toolbox, "--cursor", next, "--cross-bank");
            var more = await Check(0, null, "inspect", toolbox, "--cursor", next);
            Assert.Equal("/1", more[0].GetProperty("at").GetString());
            Assert.Equal("7", rows[0].GetProperty("name").GetString());
            rows = await Check(0, null, "inspect", toolbox);
            Assert.Equal("42", rows[1].GetProperty("name").GetString());
            Assert.Equal(56, rows[1].GetProperty("value").GetProperty("offset").GetInt32());
            Assert.Equal("noActions", rows[0].GetProperty("value").GetProperty("association").GetProperty("status").GetString());
            Assert.Equal("bank/unresolvedEvent", rows[0].GetProperty("type").GetString());
            string[] options = ["--format", "media", "--output", "out"];
            File.WriteAllLines(Path.Combine(directory.FullName, "one.txt"), [toolbox]);
            await Check(2, "invalid_argument", ["export", "--ids-file", "one.txt", "--media-index", "1", .. options]);
            await Check(2, "invalid_argument", ["export", "--folder", "data", "--media-index", "1", .. options]);
            foreach (var badIndex in new[] { "-1", "0", "3" })
                await Check(2, "invalid_argument", ["export", toolbox, "--media-index", badIndex, .. options]);
            await Check(2, "invalid_argument", ["export", toolbox, streams, "--media-index", "1", .. options]);
            await Check(2, "invalid_argument", ["export", toolbox, "--format", "raw", "--media-index", "1", "--output", "out"]);
            await Check(2, "invalid_argument", ["export", Track("PulsePair.fsb"), "--media-index", "0", .. options]);
            await Check(5, "decode_failed", ["export", broken, .. options]);
            await Check(5, "decode_failed", "inspect", broken);
            await Check(5, "decode_failed", ["export", missing, .. options]);
            await Check(4, "stale_id", ["export", toolbox[..5] + new string('0', 64) + toolbox[69..], .. options]);
            Assert.False(Directory.Exists(output));
            var pulseId = Track("PulsePair.fsb");
            var info = (await Check(0, null, "inspect", pulseId))[0].GetProperty("value");
            Assert.Equal(2, info.GetProperty("channels").GetInt32());
            Assert.Equal(32, info.GetProperty("bytes").GetInt32());
            Assert.Equal(164, info.GetProperty("offset").GetInt32());
            var receipt = (await Check(0, null, "export", pulseId, "--format", "media", "--output", "pulses"))[0].GetProperty("artifacts")[0];
            Assert.Equal("fsb/gcadpcm", receipt.GetProperty("source").GetString());
            Assert.Equal(164, receipt.GetProperty("offset").GetInt32());
            Assert.Equal(158, receipt.GetProperty("bytes").GetInt32());
            CheckPulses(File.ReadAllBytes(receipt.GetProperty("path").GetString()!), 2);
            await Check(5, "decode_failed", ["export", Track("CutPair.fsb"), .. options]);
            var compressedTracks = (await Check(0, null, "export", Track("Blocks.fsb"), "--format", "media", "--output", "compressedTracks"))[0].GetProperty("artifacts");
            Assert.Equal(2, compressedTracks.GetArrayLength());
            for (var i = 0; i < 2; i++)
            {
                Assert.Equal("fsb/imaadpcm", compressedTracks[i].GetProperty("source").GetString());
                var path = compressedTracks[i].GetProperty("path").GetString()!;
                Assert.EndsWith($".{i}.wav", path);
                Wave(File.ReadAllBytes(path), 64, i + 1);
            }
            await Check(5, "decode_failed", ["export", Track("Cut.fsb"), .. options]);
            await Check(5, "decode_failed", ["export", Track("ShortWide.fsb"), .. options]);
            var pcm = await Check(0, null, "export", Track("Narrow.fsb"), Track("Wide.fsb"), "--format", "media", "--output", "native");
            for (var i = 0; i < 2; i++)
            {
                var artifact = pcm[i].GetProperty("artifacts")[0];
                Assert.Equal(i == 0 ? "fsb/pcm8" : "fsb/pcm32", artifact.GetProperty("source").GetString());
                var path = artifact.GetProperty("path").GetString()!;
                Assert.EndsWith(".0.wav", path);
                var bytes = File.ReadAllBytes(path);
                Assert.Equal(bytes.Length - 8, BitConverter.ToInt32(bytes, 4));
                Assert.Equal(0, bytes.Length % 2);
                using var wave = new WaveFileReader(new MemoryStream(bytes));
                Assert.Equal(WaveFormatEncoding.Pcm, wave.WaveFormat.Encoding);
                Assert.Equal(48000, wave.WaveFormat.SampleRate);
                Assert.Equal(i + 1, wave.WaveFormat.Channels);
                Assert.Equal(i == 0 ? 8 : 32, wave.WaveFormat.BitsPerSample);
                byte[] expected = i == 0 ? [0, 128, 255] : extremes;
                Assert.Equal(expected.Length, wave.Length);
                var actual = new byte[expected.Length];
                wave.ReadExactly(actual);
                Assert.Equal(expected, actual);
            }
            var frames = Track("Frames.fsb");
            rows = await Check(0, null, "inspect", frames);
            Assert.Equal("fsb/mpeg", rows[0].GetProperty("type").GetString());
            Assert.Equal(960, rows[0].GetProperty("value").GetProperty("bytes").GetInt32());
            await Check(5, "decode_failed", ["export", Track("Gap.fsb"), .. options]);
            var mp3 = await Check(0, null, "export", frames, "--format", "media", "--output", "mp3");
            var mp3Tracks = mp3[0].GetProperty("artifacts");
            Assert.Equal(2, mp3Tracks.GetArrayLength());
            for (var i = 0; i < 2; i++)
            {
                var artifact = mp3Tracks[i];
                Assert.Equal("fsb/mpeg", artifact.GetProperty("source").GetString());
                Assert.Equal(i == 0 ? 76 : 1036, artifact.GetProperty("offset").GetInt32());
                var path = artifact.GetProperty("path").GetString()!;
                Assert.EndsWith($"Frames.fsb.{i}.mp3", path);
                var expected = i == 0 ? First.Concat(Second).ToArray() : Stereo;
                Assert.Equal(expected.Length, artifact.GetProperty("bytes").GetInt32());
                Assert.Equal(expected, File.ReadAllBytes(path));
            }
            var silence = Track("Silence.fsb");
            rows = await Check(0, null, "inspect", silence);
            Assert.Equal("fsb/vorbis", rows[0].GetProperty("type").GetString());
            Assert.Equal(11, rows[0].GetProperty("value").GetProperty("bytes").GetInt32());
            await Check(5, "decode_failed", ["export", Track("Broken.fsb"), .. options]);
            await Check(5, "decode_failed", ["export", Track("Unknown.fsb"), .. options]);
            var oggStreams = await Check(0, null, "export", silence, Track("Quiet.bank"), "--format", "media", "--output", "ogg");
            for (var i = 0; i < 2; i++)
            {
                var artifact = oggStreams[i].GetProperty("artifacts")[0];
                Assert.Equal("fsb/vorbis", artifact.GetProperty("source").GetString());
                Assert.Equal(76 + 40 * i, artifact.GetProperty("offset").GetInt32());
                var path = artifact.GetProperty("path").GetString()!;
                Assert.EndsWith(".0.ogg", path);
                Assert.Equal(new FileInfo(path).Length, artifact.GetProperty("bytes").GetInt64());
            }
            var single = Track("Pulse.fsb");
            var duo = Track("Pair.bank");
            rows = await Check(0, null, "inspect", single);
            Assert.Single(rows.EnumerateArray());
            Assert.Equal(48000, rows[0].GetProperty("value").GetProperty("rate").GetInt32());
            var original = await Check(0, null, "export", duo, "--format", "raw", "--output", "whole");
            Assert.Equal(File.ReadAllBytes(Path.Combine(root.FullName, "Pair.bank")),
                File.ReadAllBytes(original[0].GetProperty("path").GetString()!));
            var voices = Track("Voices.awb");
            rows = await Check(0, null, "inspect", voices);
            Assert.Equal(2, rows.GetArrayLength());
            var tracks = (await Check(0, null, "export", voices, "--format", "media", "--output", "tracks"))[0].GetProperty("artifacts");
            Assert.Equal(2, tracks.GetArrayLength());
            for (var i = 0; i < 2; i++)
            {
                Assert.Equal("7", rows[i].GetProperty("name").GetString());
                Assert.Equal(68, rows[i].GetProperty("value").GetProperty("bytes").GetInt32());
                Assert.Equal(i, tracks[i].GetProperty("index").GetInt32());
                Assert.Equal(i == 0 ? 32 : 112, tracks[i].GetProperty("offset").GetInt32());
                Assert.Equal("awb/adx", tracks[i].GetProperty("source").GetString());
                Assert.Equal(i == 0 ? adx : other,
                    File.ReadAllBytes(tracks[i].GetProperty("path").GetString()!));
            }
            foreach (var name in new[] { "Memory.acb", "Voices.acb" })
            {
                var sheet = Track(name);
                var start = name == "Memory.acb" ? embedded.Length - waves.Length : 0;
                var raw = await Check(0, null, "export", sheet, "--format", "raw", "--output", "whole");
                Assert.Equal(start == 0 ? streamed : embedded, File.ReadAllBytes(raw[0].GetProperty("path").GetString()!));
                var listing = await Check(0, null, "inspect", sheet);
                var exports = (await Check(0, null, "export", sheet, "--format", "media", "--output", "tracks"))[0].GetProperty("artifacts");
                Assert.Equal(2, listing.GetArrayLength());
                Assert.Equal(2, exports.GetArrayLength());
                for (var i = 0; i < 2; i++)
                {
                    var offset = start + (i == 0 ? 32 : 112);
                    Assert.Equal(offset, listing[i].GetProperty("value").GetProperty("offset").GetInt32());
                    Assert.Equal("7", listing[i].GetProperty("name").GetString());
                    Assert.Equal(start == 0 ? voices : sheet, exports[i].GetProperty("owner").GetString());
                    Assert.Equal("acb/adx", exports[i].GetProperty("source").GetString());
                    Assert.Equal(i, exports[i].GetProperty("index").GetInt32());
                    Assert.Equal(offset, exports[i].GetProperty("offset").GetInt32());
                    Assert.Equal(68, exports[i].GetProperty("bytes").GetInt32());
                    Assert.Equal(i == 0 ? adx : other, File.ReadAllBytes(exports[i].GetProperty("path").GetString()!));
                }
            }
            var duplicateId = Track("Duplicate.acb");
            await Check(4, "ambiguous_source", "inspect", duplicateId);
            await Check(4, "ambiguous_source", "export", duplicateId, "--format", "media", "--output", "failed");
            var absent = Track("Absent.acb");
            await Check(3, "not_found", "inspect", absent);
            await Check(3, "not_found", "export", absent, "--format", "media", "--output", "failed");
            foreach (var name in new[] { "Mismatch.acb", "Mixed.acb", "Short.acb", "Range.acb", "Empty.acb", "Cut.awb", "Invalid.awb", "Zero.awb", "Unknown.awb" })
            {
                var id = Track(name);
                var code = name is "Empty.acb" or "Zero.awb" or "Unknown.awb" ? "unsupported" : "decode_failed";
                await Check(5, code, "inspect", id);
                await Check(5, code, "export", id, "--format", "media", "--output", "failed");
            }
            var clips = await Check(0, null, ["export", single, duo, .. options]);
            void Clip(int item, int ordinal, int offset, byte[] expected)
            {
                var member = clips[item].GetProperty("artifacts")[ordinal];
                Assert.Equal(item == 0 ? single : duo, member.GetProperty("owner").GetString());
                Assert.Equal(ordinal, member.GetProperty("index").GetInt32());
                Assert.Equal(ordinal == 0 ? "primary" : "media", member.GetProperty("role").GetString());
                Assert.Equal(offset, member.GetProperty("offset").GetInt32());
                Assert.Equal(expected.Length, member.GetProperty("bytes").GetInt32());
                Assert.Equal("fsb/pcm16", member.GetProperty("source").GetString());
                var path = member.GetProperty("path").GetString()!;
                Assert.EndsWith($".{ordinal}.pcm", path);
                Assert.Equal(expected, File.ReadAllBytes(path));
            }
            Clip(0, 0, 68, pulse);
            Clip(1, 0, 128, pulse);
            Clip(1, 1, 160, [1, 0, 255, 255]);
            Assert.Equal(3, Directory.GetFiles(output).Length);
            foreach (var name in new[] { "Empty.bank", "Short.bank", "Range.bank", "Codec.fsb", "Overlap.fsb" })
            {
                var id = Track(name);
                var code = name is "Empty.bank" or "Codec.fsb" ? "unsupported" : "decode_failed";
                await Check(5, code, "inspect", id);
                await Check(5, code, "export", id, "--format", "media", "--output", "failed");
            }
            Assert.False(Directory.Exists(Path.Combine(directory.FullName, "failed")));
            async Task Selected(string id, int index, byte[] expected, string folder)
            {
                var items = await Check(0, null, "export", id, "--format", "media", "--media-index", index.ToString(), "--output", folder);
                var member = Assert.Single(items[0].GetProperty("artifacts").EnumerateArray());
                Assert.Equal(index, member.GetProperty("index").GetInt32());
                Assert.Equal(id, member.GetProperty("owner").GetString());
                var path = Assert.Single(Directory.GetFiles(Path.Combine(directory.FullName, folder)));
                Assert.Equal(member.GetProperty("path").GetString(), path);
                Assert.Equal(expected, File.ReadAllBytes(path));
            }
            if (!independent)
            {
                var submission = await Run(["export", toolbox, "--format", "media", "--media-index", "2",
                    "--output", "queued", "--async"], directory.FullName, config, profile);
                Assert.Equal(0, submission.Exit);
                Assert.Empty(submission.Stderr);
                var job = JsonLine(submission.Stdout).GetProperty("id").GetString()!;
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                while (true)
                {
                    var status = await Run(["jobs", "status", job], directory.FullName, config, profile);
                    Assert.Equal(0, status.Exit);
                    Assert.Empty(status.Stderr);
                    var state = JsonLine(status.Stdout).GetProperty("state").GetString();
                    if (state == "completed") break;
                    Assert.True(state is "queued" or "running", status.Stdout);
                    await Task.Delay(50, timeout.Token);
                }
                var result = await Check(0, null, "jobs", "result", job);
                var selected = Assert.Single(result[0].GetProperty("artifacts").EnumerateArray());
                Assert.Equal(2, selected.GetProperty("index").GetInt32());
                Assert.Equal(second, File.ReadAllBytes(Assert.Single(Directory.GetFiles(Path.Combine(directory.FullName, "queued")))));
            }
            await Selected(toolbox, 2, second, "duplicate");
            await Check(4, "output_exists", "export", toolbox, "--format", "media", "--media-index", "2", "--output", "duplicate");
            await Selected(streams, 0, first, "stream");
            await Selected(packaged, 2, second, "nested");
            var exported = await Check(0, null, ["export", toolbox, streams, packaged, .. options]);
            void Verify(int item, int index, string id, int offset, byte[] expected)
            {
                var member = exported[item].GetProperty("artifacts")[index];
                Assert.Equal(item == 0 ? toolbox : item == 1 ? streams : packaged, member.GetProperty("owner").GetString());
                Assert.Equal(item == 1 ? index : index + 1, member.GetProperty("index").GetInt32());
                Assert.Equal(id, member.GetProperty("mediaId").GetString());
                Assert.Equal(offset, member.GetProperty("offset").GetInt32());
                Assert.Equal(expected, File.ReadAllBytes(member.GetProperty("path").GetString()!));
            }
            Verify(0, 0, "42", 56, first);
            Verify(0, 1, "42", 59, second);
            Verify(1, 0, "9", 88, first);
            Verify(1, 1, "4294967301", 91, second);
            Verify(2, 0, "42", 116, first);
            Verify(2, 1, "42", 119, second);
            Assert.Equal("bank/3/10", exported[2].GetProperty("artifacts")[0].GetProperty("source").GetString());
            File.Delete(Path.Combine(output, "Toolbox.bnk.1.42.wem"));
            await Check(4, "output_exists", ["export", toolbox, .. options]);
            Assert.False(File.Exists(Path.Combine(output, "Toolbox.bnk.1.42.wem")));
            var mixed = await Check(6, "partial", ["export", toolbox, broken, .. options, "--overwrite"]);
            Assert.True(mixed[0].GetProperty("written").GetBoolean());
            Assert.Equal("decode_failed", mixed[1].GetProperty("code").GetString());
            File.WriteAllLines(Path.Combine(directory.FullName, "ids.txt"), [toolbox, streams]);
            var batch = await Check(0, null, "export", "--ids-file", "ids.txt", "--format", "media", "--output", "many");
            Assert.Equal("42", batch[0].GetProperty("artifacts")[1].GetProperty("mediaId").GetString());
        }
        finally
        {
            if (!independent && OperatingSystem.IsWindows()) await Run(["daemon", "stop"], config: config);
            directory.Delete(true);
        }
    }
}
