using System.Buffers.Binary;
using System.Text.Json;
using CUE4Parse.FileProvider.Objects;
using CUE4Parse.UE4.Versions;
using Cue4X.Core;
using Xunit;

namespace Cue4X.Tests;

public sealed class PipelineCacheTests
{
    private sealed record Spec(string Kind, uint Key = 0, byte[][]? Shaders = null);

    private static byte[] Hash(byte start) => Enumerable.Range(0, 20).Select(i => (byte)(start + i)).ToArray();

    private static void WriteGuid(BinaryWriter writer, uint a, uint b, uint c, uint d)
    {
        writer.Write(a);
        writer.Write(b);
        writer.Write(c);
        writer.Write(d);
    }

    private static byte[] Payload(uint version, string kind)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        if (kind == "raytracing")
        {
            writer.Write(2u);
            writer.Write(Hash(0x40));
            writer.Write(0x1234u);
            writer.Write(5u);
            return stream.ToArray();
        }
        if (kind == "compute")
        {
            writer.Write(0u);
            writer.Write(Hash(0x00));
            return stream.ToArray();
        }

        writer.Write(1u);
        writer.Write(Hash(0x10));
        writer.Write(Hash(0x30));
        writer.Write(Hash(0x50));
        if (version < 21)
        {
            writer.Write(Hash(0x70));
            writer.Write(Hash(0x90));
        }
        writer.Write(Hash(0xB0));
        writer.Write(Hash(0xD0));
        writer.Write(1);
        writer.Write((byte)1);
        writer.Write((byte)2);
        writer.Write((byte)3);
        writer.Write((byte)4);
        writer.Write((ushort)5);
        writer.Write((ushort)6);
        for (var i = 0; i < 8; i++)
            writer.Write(i == 0 ? new byte[] { 1, 2, 3, 4, 5, 6, 7 } : new byte[7]);
        writer.Write(1u);
        writer.Write(1u);
        writer.Write(1.5f);
        writer.Write(-2.5f);
        writer.Write((byte)2);
        writer.Write((byte)1);
        if (version >= 25) writer.Write((byte)1);
        writer.Write(1u);
        if (version < 27) writer.Write(1u);
        writer.Write(1u);
        writer.Write((byte)2);
        writer.Write(1u);
        writer.Write(new byte[] { 3, 4, 5, 6 });
        writer.Write(1u);
        writer.Write(new byte[] { 2, 3, 4, 5, 0x0F, 0xF0 });
        for (var i = 0; i < 8; i++)
        {
            writer.Write((uint)(i + 1));
            if (version >= 23) writer.Write((ulong)(i == 0 ? 1UL << 25 : 0));
            else writer.Write(0u);
            writer.Write((byte)0);
            writer.Write((byte)0);
        }
        writer.Write(1u);
        writer.Write(4u);
        writer.Write(1u);
        writer.Write(2u);
        if (version >= 23) writer.Write(5UL);
        else writer.Write(5u);
        writer.Write(new byte[] { 1, 2, 1, 2 });
        writer.Write(new byte[] { 1, 2 });
        writer.Write((byte)3);
        writer.Write(1u);
        if (version >= 28) writer.Write(1u);
        return stream.ToArray();
    }

    private static byte[] Cache(uint version, Spec[] specs, bool allSameGuid = false, uint sortedOrder = 2)
    {
        var payloads = specs.Select(spec => Payload(version, spec.Kind)).ToArray();
        var headerSize = 8 + 4 + 4 + 1 + 16 + 8 + (version >= 22 ? 8 : 0);
        var offsets = new int[payloads.Length];
        var offset = headerSize;
        for (var i = 0; i < payloads.Length; i++)
        {
            offsets[i] = offset;
            offset += payloads[i].Length;
        }

        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(0x5049504543414348UL);
        writer.Write(version);
        writer.Write(0x01020304u);
        writer.Write((byte)7);
        WriteGuid(writer, 0x11223344, 0x55667788, 0x99AABBCC, 0xDDEEFF00);
        writer.Write((ulong)offset);
        if (version >= 22) writer.Write(0x1122334455667788UL);
        foreach (var payload in payloads) writer.Write(payload);
        writer.Write(0x544F435354415232UL);
        writer.Write((byte)(allSameGuid ? 1 : 0));
        if (allSameGuid) WriteGuid(writer, 0x0A1B2C3D, 0x4E5F6071, 0x8293A4B5, 0xC6D7E8F9);
        writer.Write(sortedOrder);
        writer.Write(specs.Length);
        for (var i = 0; i < specs.Length; i++)
        {
            var spec = specs[i];
            writer.Write(spec.Key != 0 ? spec.Key : (uint)(i + 1));
            writer.Write((ulong)offsets[i]);
            writer.Write((ulong)payloads[i].Length);
            if (allSameGuid) WriteGuid(writer, 0, 0, 0, 0);
            else WriteGuid(writer, 0x11223344, 0x55667788, 0x99AABBCC, 0xDDEEFF00);
            writer.Write(10L);
            writer.Write(20L);
            writer.Write(30UL);
            writer.Write(40L);
            writer.Write(0xAABBCCDDu);
            var shaders = spec.Shaders ?? new[] { Hash(0xE0) };
            writer.Write(shaders.Length);
            foreach (var shader in shaders) writer.Write(shader);
            writer.Write(0x1122334455667788UL);
            writer.Write((ushort)0);
            if (version >= 22) writer.Write(123456789L);
        }
        writer.Write(0x454F462D4D41524BUL);
        return stream.ToArray();
    }

    private static byte[] Parse(byte[] data, EGame game = EGame.GAME_UE4_27)
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(directory.FullName, "Cache.upipelinecache");
            File.WriteAllBytes(path, data);
            return Standalone.Json(new OsGameFile(new FileInfo(path), new VersionContainer(game)));
        }
        finally
        {
            directory.Delete(true);
        }
    }

    private static void DecodeFailed(byte[] data) =>
        Assert.Throws<InvalidDataException>(() => Parse(data));

    private static void Unsupported(byte[] data, EGame game = EGame.GAME_UE4_27) =>
        Assert.Equal("unsupported", Assert.Throws<SelectionError>(() => Parse(data, game)).Code);

    private static byte[] With(byte[] data, Action<byte[]> change)
    {
        var copy = (byte[])data.Clone();
        change(copy);
        return copy;
    }

    private static void WriteU32(byte[] data, int offset, uint value) =>
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(offset, 4), value);

    private static void WriteU64(byte[] data, int offset, ulong value) =>
        BinaryPrimitives.WriteUInt64LittleEndian(data.AsSpan(offset, 8), value);

    [Fact]
    public void GraphicsLayoutsAndVersionDispatch()
    {
        for (uint version = 20; version <= 28; version++)
        {
            using var document = JsonDocument.Parse(Parse(Cache(version, [new Spec("graphics")])));
            var root = document.RootElement;
            Assert.Equal(version, root.GetProperty("header").GetProperty("version").GetUInt32());
            Assert.Equal(version >= 22, root.GetProperty("header").TryGetProperty("lastGCUnixTime", out _));
            var entry = root.GetProperty("toc").GetProperty("entries")[0];
            Assert.Equal(version >= 22, entry.TryGetProperty("lastUsedUnixTime", out _));
            var graphics = root.GetProperty("psos")[0].GetProperty("graphics");
            var shaders = graphics.GetProperty("shaders");
            Assert.Equal(version < 21, shaders.TryGetProperty("hull", out _));
            Assert.Equal(version < 21, shaders.TryGetProperty("domain", out _));
            Assert.True(shaders.TryGetProperty("mesh", out _));
            Assert.True(shaders.TryGetProperty("amplification", out _));
            var rasterizer = graphics.GetProperty("rasterizerState");
            Assert.Equal(version >= 25, rasterizer.TryGetProperty("depthClipMode", out _));
            Assert.Equal(version < 27, rasterizer.TryGetProperty("enableLineAA", out _));
            Assert.Equal(version >= 28, graphics.TryGetProperty("depthBounds", out _));
            Assert.Equal(version >= 23 ? 33554432UL : 0UL, graphics.GetProperty("renderTargetFlags")[0].GetUInt64());
        }

        using (var document = JsonDocument.Parse(Parse(Cache(28, [new Spec("graphics")]), EGame.GAME_UE5_8)))
            Assert.Equal("101112131415161718191A1B1C1D1E1F20212223",
                document.RootElement.GetProperty("psos")[0].GetProperty("graphics").GetProperty("shaders").GetProperty("vertex").GetString());
        using (var document = JsonDocument.Parse(Parse(Cache(28, [new Spec("compute")]), EGame.GAME_UE6_0)))
            Assert.Equal("000102030405060708090A0B0C0D0E0F10111213",
                document.RootElement.GetProperty("psos")[0].GetProperty("compute").GetProperty("shader").GetString());
        using (var document = JsonDocument.Parse(Parse(Cache(28, []))))
        {
            Assert.Equal(0, document.RootElement.GetProperty("toc").GetProperty("entries").GetArrayLength());
            Assert.Equal(0, document.RootElement.GetProperty("psos").GetArrayLength());
        }
        using (var document = JsonDocument.Parse(Parse(Cache(28, [new Spec("compute")]))))
            Assert.Equal("000102030405060708090A0B0C0D0E0F10111213",
                document.RootElement.GetProperty("psos")[0].GetProperty("compute").GetProperty("shader").GetString());
        using (var document = JsonDocument.Parse(Parse(Cache(28, [new Spec("compute", 1), new Spec("graphics", 2)]))))
        {
            Assert.Equal(2, document.RootElement.GetProperty("toc").GetProperty("entries").GetArrayLength());
            Assert.Equal("compute", document.RootElement.GetProperty("psos")[0].GetProperty("type").GetString());
            Assert.Equal("graphics", document.RootElement.GetProperty("psos")[1].GetProperty("type").GetString());
        }

        foreach (var version in new uint[] { 19, 29, 31 })
            Unsupported(With(Cache(28, [new Spec("compute")]), data => WriteU32(data, 8, version)));
        Unsupported(Cache(28, [new Spec("raytracing")]));
        Unsupported(Cache(28, [new Spec("compute", 1), new Spec("raytracing", 2)]));
    }

    [Fact]
    public void RejectsMalformedCaches()
    {
        var compute = Cache(28, [new Spec("compute")]);
        var table = (int)BinaryPrimitives.ReadUInt64LittleEndian(compute.AsSpan(33));
        var entry = table + 17;
        DecodeFailed([]);
        DecodeFailed(compute[..20]);
        DecodeFailed(compute[..^1]);
        DecodeFailed([.. compute, 0]);
        DecodeFailed(With(compute, data => data[0] ^= 1));
        DecodeFailed(With(compute, data => WriteU64(data, 33, (ulong)data.Length + 1)));
        DecodeFailed(With(compute, data => WriteU64(data, 33, 32)));
        DecodeFailed(With(compute, data => data[table] ^= 1));
        DecodeFailed(With(compute, data => data[^1] ^= 1));
        DecodeFailed(With(compute, data => WriteU32(data, table + 9, 3)));
        DecodeFailed(With(compute, data => WriteU32(data, table + 13, 0xFFFFFFFF)));
        DecodeFailed(With(compute, data => WriteU32(data, table + 13, 100001)));
        DecodeFailed(With(compute, data => WriteU32(data, entry + 72, 0xFFFFFFFF)));
        DecodeFailed(With(compute, data => WriteU32(data, entry + 72, 100001)));
        DecodeFailed(With(compute, data => WriteU64(data, entry + 4, 0)));
        DecodeFailed(With(compute, data => WriteU64(data, entry + 4, (ulong)table + 1)));
        DecodeFailed(With(compute, data => WriteU64(data, entry + 12, 0)));
        DecodeFailed(With(compute, data => WriteU64(data, entry + 12, 23)));
        DecodeFailed(With(compute, data => WriteU32(data, 49, 3)));

        var duplicated = Cache(28, [new Spec("compute", 5), new Spec("compute", 6)]);
        var duplicatedTable = (int)BinaryPrimitives.ReadUInt64LittleEndian(duplicated.AsSpan(33));
        var second = duplicatedTable + 17 + 114;
        DecodeFailed(With(duplicated, data => WriteU32(data, second, 5)));
        DecodeFailed(With(duplicated, data => WriteU64(data, second + 4, 49)));

        var graphics = Cache(28, [new Spec("graphics")]);
        DecodeFailed(graphics[..^1]);
        DecodeFailed(With(graphics, data => WriteU32(data, 49 + 104, 100001)));
        DecodeFailed(With(graphics, data => WriteU32(data, 49 + 104, 0xFFFFFFFF)));
        DecodeFailed(With(graphics, data => WriteU64(data,
            (int)BinaryPrimitives.ReadUInt64LittleEndian(graphics.AsSpan(33)) + 17 + 12, 344)));
    }
}
