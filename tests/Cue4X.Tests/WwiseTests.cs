using System.Text.Json;
using Cue4X.Core;
using CUE4Parse.FileProvider;
using CUE4Parse.FileProvider.Objects;
using Xunit;

namespace Cue4X.Tests;

public sealed class WwiseTests
{
    internal static byte[] Bank(byte[] actions, params byte[][] records)
    {
        byte[] objects = [4, .. BitConverter.GetBytes(5 + actions.Length), 7,0,0,0, (byte)(actions.Length / 4),
            .. actions, .. records.SelectMany(row => row)];
        return [
            .. "BKHD"u8, 8,0,0,0, 140,0,0,0, 1,0,0,0,
            .. "HIRC"u8, .. BitConverter.GetBytes(objects.Length + 4), .. BitConverter.GetBytes(records.Length + 1), .. objects,
            .. "DIDX"u8, 12,0,0,0, 42,0,0,0, 0,0,0,0, 2,0,0,0,
            .. "DATA"u8, 2,0,0,0, 0,0
        ];
    }

    internal static byte[] Play(byte id, byte target, byte bank = 1) =>
        [3,18,0,0,0, id,0,0,0, 3,4, target,0,0,0, 0,0,0,4, bank,0,0,0];

    internal static byte[] Sound(byte id, byte media, byte mode = 0) =>
        [2,18,0,0,0, id,0,0,0, 1,0,1,0, mode, media,0,0,0, 2,0,0,0,128];

    private static JsonElement Association(byte[] bytes) =>
        JsonSerializer.SerializeToElement(new WwiseBank(bytes).Page().Children![0].Value).GetProperty("association");

    internal static byte[] Modern(byte[] actions, params byte[][] records)
    {
        var bank = Bank(actions, records);
        bank[8] = 172;
        bank[29] += 7;
        bank[20] += 7;
        return [.. bank[..37], 1,2,0,0,0,0,0, .. bank[37..]];
    }

    internal static byte[] ModernPlay(byte bank = 1) =>
        [3,22,0,0,0, 8,0,0,0, 3,4,10,0,0,0, 0,0,0,4, bank,0,0,0, 30,0,0,0];

    internal static byte[] ModernSound(byte mode = 0) =>
        [2,22,0,0,0,10,0,0,0, 1,0,1,0, mode,42,0,0,0, 99,0,0,0, 2,0,0,0,128];

    [Theory]
    [InlineData(140)]
    [InlineData(172)]
    public void SingleEventEvidence(int version)
    {
        var bank = version == 172 ? Modern([8,0,0,0]) : Bank([8,0,0,0]);
        var result = Association(bank);
        Assert.Equal("candidate", result.GetProperty("status").GetString());
        var links = result.GetProperty("links");
        Assert.Equal("missingAction", links[0].GetProperty("status").GetString());
        Assert.Equal("singleEventSingleMedia", links[1].GetProperty("basis").GetString());
        Assert.Equal(42, links[1].GetProperty("mediaId").GetInt32());

        var directory = bank.AsSpan().IndexOf("DIDX"u8);
        bank[directory + 4] = 24;
        var end = directory + 20;
        Assert.Equal("unresolved", Association([.. bank[..end], .. bank[(end - 12)..]]).GetProperty("status").GetString());
        bank[8] = 173;
        bank[directory + 4] = 12;
        Assert.Equal("unsupportedVersion", Association(bank).GetProperty("status").GetString());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SingleSoundEvidence(bool modern)
    {
        byte[] Build(params byte[][] records) => modern ? Modern([8,0,0,0], records) : Bank([8,0,0,0], records);
        byte[] Source(byte mode) => modern ? ModernSound(mode) : Sound(10, 42, mode);
        var embedded = Association(Build(Source(0))).GetProperty("links");
        Assert.Equal("missingAction", embedded[0].GetProperty("status").GetString());
        Assert.Equal("candidate", embedded[1].GetProperty("status").GetString());
        Assert.Equal(1, embedded[1].GetProperty("index").GetInt32());
        var stream = Build(Source(2));
        var result = Association(stream[..^30]);
        Assert.Equal("candidate", result.GetProperty("status").GetString());
        var lead = result.GetProperty("links")[1];
        Assert.True(lead.GetProperty("candidate").GetBoolean());
        Assert.Equal("singleEventSingleSound", lead.GetProperty("basis").GetString());
        Assert.Equal(10, lead.GetProperty("soundId").GetInt32());
        Assert.Equal(42, lead.GetProperty("mediaId").GetInt32());
        Assert.Equal("missingMedia", lead.GetProperty("status").GetString());

        void NoGuess(byte[] bank) => Assert.Single(Association(bank).GetProperty("links").EnumerateArray());
        NoGuess(stream);
        NoGuess(Build(Source(0), Source(0)));
        NoGuess(Build([2,4,0,0,0,10,0,0,0]));
        var external = Source(0);
        external[^1] |= 4;
        NoGuess(Build(external));
        NoGuess(Build(modern ? ModernPlay(2) : Play(8, 10, 2), Source(0)));
        var zero = Build(modern ? ModernPlay(0) : Play(8, 10, 0), Source(0));
        zero[12] = 0;
        Assert.Equal("invalidBank", Association(zero).GetProperty("links")[0].GetProperty("status").GetString());
    }

    [Fact]
    public void ModernPaths()
    {
        JsonElement Resolve(params byte[][] records) => Association(Modern([8,0,0,0], records));
        Assert.Equal("matched", Resolve(ModernPlay(), ModernSound()).GetProperty("status").GetString());
        Assert.Equal("ambiguous", Resolve(ModernPlay(), ModernSound(), ModernSound()).GetProperty("status").GetString());
        var links = Resolve(ModernPlay(), ModernSound(1)).GetProperty("links");
        Assert.Equal("prefetch", links[0].GetProperty("scope").GetString());
        Assert.Equal("missingMedia", links[1].GetProperty("status").GetString());
        Assert.Equal(42, links[1].GetProperty("mediaId").GetInt32());
        Assert.Equal("malformedAction", Resolve(Play(8, 10), ModernSound()).GetProperty("links")[0].GetProperty("status").GetString());
        Assert.Equal("malformedSound", Resolve(ModernPlay(), Sound(10, 42)).GetProperty("links")[0].GetProperty("status").GetString());
        Assert.Equal("unresolved", Association(Modern([8,0,0,0,9,0,0,0])).GetProperty("status").GetString());
        var shortEvent = Bank([8,0,0,0]);
        shortEvent[8] = 172;
        Assert.Equal("malformedEvent", Association(shortEvent).GetProperty("status").GetString());
        Assert.Equal("noActions", Association(Modern([])).GetProperty("status").GetString());
    }

    [Fact]
    public void WwisePaths()
    {
        var bank = Bank([8,0,0,0, 9,0,0,0, 8,0,0,0], Sound(10, 42), Play(8, 10), Play(9, 11), Sound(11, 42, 1));
        var result = Association(bank);
        Assert.Equal("partial", result.GetProperty("status").GetString());
        var rows = result.GetProperty("links");
        Assert.Equal(4, rows.GetArrayLength());
        Assert.Equal(1, rows[0].GetProperty("index").GetInt32());
        Assert.Equal(10, rows[0].GetProperty("soundId").GetInt32());
        Assert.Equal("prefetch", rows[1].GetProperty("scope").GetString());
        Assert.Equal("missingMedia", rows[2].GetProperty("status").GetString());
        Assert.Equal(8, rows[3].GetProperty("actionId").GetInt32());
        bank[8] = 141;
        Assert.Equal("unsupportedVersion", Association(bank).GetProperty("status").GetString());
        bank[8] = 140;
        bank[29] = 255;
        Assert.Equal("decode_failed", Assert.Throws<SelectionError>(() => new WwiseBank(bank)).Code);
    }

    [Fact]
    public void RepeatedMediaRows()
    {
        var bank = Bank([8,0,0,0], Play(8, 10), Sound(10, 42));
        var directory = bank.AsSpan().IndexOf("DIDX"u8);
        bank[directory + 4] = 24;
        var end = directory + 20;
        var result = Association([.. bank[..end], .. bank[(end - 12)..]]);
        Assert.Equal("ambiguous", result.GetProperty("status").GetString());
        var links = result.GetProperty("links");
        Assert.Equal(1, links[0].GetProperty("index").GetInt32());
        Assert.Equal(2, links[1].GetProperty("index").GetInt32());
    }

    [Fact]
    public void CrossBankEvidence()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            using var provider = new DefaultFileProvider(root, SearchOption.AllDirectories, pathComparer: StringComparer.OrdinalIgnoreCase);
            GameFile Add(string name, byte[] bytes)
            {
                var file = new FileInfo(Path.Combine(root.FullName, name));
                File.WriteAllBytes(file.FullName, bytes);
                var row = new OsGameFile(root, file, "", provider.Versions);
                provider.Files.AddFiles(new Dictionary<string, GameFile> { [row.Path] = row });
                return row;
            }
            var source = Add("Event.bnk", Bank([8,0,0,0], Play(8, 10, 2), Sound(10, 42)));
            JsonElement Resolve()
            {
                var index = new ResourceIndex(new string('A', 64), provider);
                var item = new WwiseBank(source, index, crossBank: true).Page().Children![0];
                return JsonSerializer.SerializeToElement(item.Value).GetProperty("association");
            }
            Assert.Equal("missingBank", Resolve().GetProperty("links")[0].GetProperty("status").GetString());
            var bank = Bank([], Sound(10, 42));
            bank[12] = 2;
            Add("English.bnk", bank);
            var unique = Resolve();
            Assert.True(unique.GetProperty("complete").GetBoolean());
            Assert.Equal("candidate", unique.GetProperty("status").GetString());
            byte[] package = [
                .. "AKPK"u8, 48,0,0,0, 1,0,0,0, 4,0,0,0, 24,0,0,0, 0,0,0,0, 0,0,0,0,
                0,0,0,0, 1,0,0,0, 9,0,0,0, 1,0,0,0, (byte)bank.Length,0,0,0, 56,0,0,0, 3,0,0,0,
                .. bank
            ];
            Add("French.pck", package);
            var multiple = Resolve();
            Assert.Equal("ambiguous", multiple.GetProperty("status").GetString());
            var links = multiple.GetProperty("links");
            Assert.Equal(2, links.GetArrayLength());
            Assert.Equal(3, links[1].GetProperty("bankFolder").GetInt32());
            Assert.Equal(56, links[1].GetProperty("bankOffset").GetInt32());
            Assert.EndsWith("French.pck", links[1].GetProperty("targetFileId").GetString());
            Assert.True(links[1].GetProperty("candidate").GetBoolean());
            var missing = Bank([], Sound(11, 42));
            missing[12] = 2;
            Add("Absent.bnk", missing);
            var empty = Bank([], Sound(10, 41));
            empty[12] = 2;
            Add("Empty.bnk", empty);
            Assert.Equal("missingSound", Resolve().GetProperty("links")[0].GetProperty("status").GetString());
            Assert.Equal("missingMedia", Resolve().GetProperty("links")[1].GetProperty("status").GetString());
            Add("Broken.bnk", []);
            Assert.False(Resolve().GetProperty("complete").GetBoolean());
        }
        finally
        {
            root.Delete(true);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WwiseStreams(bool modern)
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            using var provider = new DefaultFileProvider(root, SearchOption.AllDirectories, pathComparer: StringComparer.OrdinalIgnoreCase);
            var bank = modern ? Modern([8,0,0,0], ModernPlay(), ModernSound(2)) : Bank([8,0,0,0], Play(8, 10), Sound(10, 42, 2));
            GameFile Add(string name, byte[] bytes)
            {
                var file = new FileInfo(Path.Combine(root.FullName, name));
                file.Directory!.Create();
                File.WriteAllBytes(file.FullName, bytes);
                var row = new OsGameFile(root, file, "", provider.Versions);
                provider.Files.AddFiles(new Dictionary<string, GameFile> { [row.Path] = row });
                return row;
            }
            var source = Add("Speech.bnk", bank);
            byte[] package = [
                .. "AKPK"u8, 72,0,0,0, 1,0,0,0, 4,0,0,0, 24,0,0,0, 24,0,0,0, 0,0,0,0,
                0,0,0,0, 1,0,0,0, 10,0,0,0, 1,0,0,0, (byte)bank.Length,0,0,0, 80,0,0,0, 3,0,0,0,
                1,0,0,0, 42,0,0,0, 1,0,0,0, 2,0,0,0, (byte)(80 + bank.Length),0,0,0, 3,0,0,0,
                .. bank, 0,0
            ];
            var packed = Add("Speech.pck", package);
            Add("a/42.wem", [0,0]);
            Add("b/42.wem", [0,0]);
            Add("b/Speech.wem", [0,0]);
            var index = new ResourceIndex(new string('A', 64), provider);
            var packageRow = MediaBank.Open(packed, index, inspect: true).Page().Children![0].Value;
            var candidates = JsonSerializer.SerializeToElement(packageRow).GetProperty("association").GetProperty("links");
            var batch = new Inspection.Batch();
            var looseBank = new WwiseBank(source, index, true, batch);
            var shared = batch.Lookup;
            Assert.NotNull(shared);
            var packedBank = new WwiseBank(packed, index, true, batch);
            Assert.Same(looseBank, batch.Owner);
            Assert.Same(shared, batch.Lookup);
            JsonElement Links(WwiseBank item) => JsonSerializer.SerializeToElement(item.Page().Children![0].Value)
                .GetProperty("association").GetProperty("links");
            Assert.True(JsonElement.DeepEquals(candidates, Links(packedBank)));
            Assert.Equal(3, candidates.GetArrayLength());
            Assert.Equal(2, candidates[0].GetProperty("index").GetInt32());
            Assert.Equal("ambiguous", candidates[0].GetProperty("status").GetString());
            var value = MediaBank.Open(source, index, inspect: true).Page().Children![0].Value;
            var result = JsonSerializer.SerializeToElement(value).GetProperty("association");
            Assert.Equal("ambiguous", result.GetProperty("status").GetString());
            var links = result.GetProperty("links");
            Assert.True(JsonElement.DeepEquals(links, Links(looseBank)));
            Assert.Equal(2, links.GetArrayLength());
            foreach (var link in links.EnumerateArray())
                Assert.EndsWith("/42.wem", index.Resolve(link.GetProperty("fileId").GetString()!).File.Path);
        }
        finally
        {
            root.Delete(true);
        }
    }

    [Fact]
    public void WwiseFailures()
    {
        void Reason(string expected, params byte[][] nodes)
        {
            var result = Association(Bank([8,0,0,0], nodes));
            Assert.Equal(expected, result.GetProperty("links")[0].GetProperty("status").GetString());
        }
        var bad = Bank([8,0,0,0], Play(8, 10));
        bad[37] = 127;
        Assert.Equal("malformedEvent", Association(bad).GetProperty("status").GetString());
        Reason("missingAction");
        Reason("missingSound", Play(8, 10));
        Reason("cycle", Play(8, 7));
        Reason("crossBank", Play(8, 10, 2), Sound(10, 42));
        Reason("missingMedia", Play(8, 10), Sound(10, 41));
        Reason("ambiguous", Play(8, 10), Sound(10, 42), Sound(10, 43));
        Reason("malformedAction", [3,4,0,0,0,8,0,0,0]);
        Reason("malformedSound", Play(8, 10), [2,4,0,0,0,10,0,0,0]);
        var supplied = Sound(10, 42);
        supplied[^1] |= 4;
        Reason("unsupportedSource", Play(8, 10), supplied);
        var stop = Play(8, 10);
        stop[10] = 1;
        Reason("unsupportedAction", stop);
        var container = Sound(10, 42);
        container[0] = 5;
        Reason("unsupportedSound", Play(8, 10), container);
        var many = Association(Bank([8,0,0,0], [Play(8, 10), .. Enumerable.Repeat(Sound(10, 42), 257)]));
        Assert.False(many.GetProperty("complete").GetBoolean());
        Assert.Equal("limit", many.GetProperty("status").GetString());
    }
}
