using System.Text;
using System.Text.Json;
using Xunit;

namespace Cue4X.Tests;

public sealed class RefsTests(CliHost host) : CliTestBase(host)
{
    [Fact]
    public async Task IncomingImportsUseEffectiveIoStoreHeaders()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var profile = Path.Combine(directory.FullName, "demo.json");
            File.WriteAllText(profile, """{"game":"GAME_UE5_0","root":"data"}""");
            var root = directory.CreateSubdirectory("data");
            WriteStore(root, "Base", 100, ["Target", "Alpha", "Beta"]);

            async Task<JsonElement> Check(int exit, string? code, params string[] args)
            {
                var result = await Run(args, profile: profile);
                Assert.True(result.Exit == exit, result.Stderr + result.Stdout);
                Assert.Equal(result, await Run([..args, "--no-daemon"], profile: profile));
                if (code == null) Assert.Empty(result.Stderr);
                else Assert.Equal(code, JsonLine(result.Stderr).GetProperty("code").GetString());
                if (exit is 0 or 6) return JsonLine(result.Stdout);
                Assert.Empty(result.Stdout);
                return default;
            }

            async Task<string> Find(string name) =>
                (await Check(0, null, "search", name)).GetProperty("items")[0].GetProperty("id").GetString()!;
            var target = await Find("Target");
            var alpha = await Find("Alpha");
            var first = await Check(0, null, "refs", target, "--limit", "1");
            var schema = JsonLine(await Success("schema", "refs")).GetProperty("result");
            AssertRequired(schema, first);
            AssertRequired(schema.GetProperty("modes").GetProperty("iostore"), first.GetProperty("items")[0], "itemRequired");
            Assert.Equal(schema.GetProperty("scope").GetString(), first.GetProperty("scope").GetString());
            Assert.Equal(3, first.GetProperty("coverage").GetProperty("scanned").GetInt32());
            Assert.Equal(alpha, first.GetProperty("items")[0].GetProperty("id").GetString());
            var cursor = first.GetProperty("next").GetString()!;
            var last = await Check(0, null, "refs", target, "--cursor", cursor);
            Assert.EndsWith("Beta.uasset", last.GetProperty("items")[0].GetProperty("id").GetString());
            Assert.Equal(JsonValueKind.Null, last.GetProperty("next").ValueKind);
            var empty = await Check(0, null, "refs", alpha);
            Assert.Empty(empty.GetProperty("items").EnumerateArray());
            Assert.False(empty.GetProperty("partial").GetBoolean());
            await Check(2, "invalid_cursor", "refs", alpha, "--cursor", cursor);
            await Check(2, "invalid_cursor", "refs", target, "--cursor", cursor, "--fields", "id");
            await Check(2, "invalid_field", "refs", target, "--fields", "value");
            await Check(3, "not_found", "refs", target.Replace("Target", "Missing"));
            WriteStore(root, "Missing", 200, ["Other"], false);
            await Check(4, "stale_cursor", "refs", target, "--cursor", cursor);
            await Check(4, "stale_id", "refs", target);
            await Check(5, "unsupported", "refs", await Find("Other"));
            var partial = await Check(6, "partial", "refs", await Find("Target"), "--fields", "id");
            Assert.Equal(1, partial.GetProperty("coverage").GetProperty("skipped").GetInt32());
            Assert.Single(partial.GetProperty("items")[0].EnumerateObject());
        }
        finally
        {
            await Run(["daemon", "stop"]);
            directory.Delete(true);
        }
    }

    // UE5.0 directory and package store. Dummy export chunks deliberately carry no properties.
    internal static void WriteStore(DirectoryInfo root, string name, ulong container, string[] packages, bool indexed = true, bool optionalSegment = false)
    {
        static void Text(BinaryWriter writer, string value)
        {
            writer.Write(value.Length + 1);
            writer.Write(Encoding.ASCII.GetBytes(value + "\0"));
        }

        var count = packages.Length;
        var fileCount = count + (optionalSegment ? 1 : 0);
        using var directory = new MemoryStream();
        using var index = new BinaryWriter(directory);
        Text(index, "../../../Fixture/Content/");
        index.Write(1); // One root directory with a linked file list.
        index.Write(-1);
        index.Write(-1);
        index.Write(-1);
        index.Write(0);
        index.Write(fileCount);
        for (var i = 0; i < fileCount; i++)
        {
            index.Write(i);
            index.Write(i + 1 < fileCount ? i + 1 : -1);
            index.Write(i + 1);
        }
        index.Write(fileCount);
        foreach (var package in packages) Text(index, package + ".uasset");
        if (optionalSegment) Text(index, packages[0] + ".o.uasset");

        using var data = File.Create(Path.Combine(root.FullName, name + ".ucas"));
        using var header = new BinaryWriter(data);
        header.Write(0x496f436e);
        header.Write(0);
        header.Write(container);
        header.Write(count);
        header.Write(indexed ? count : 0);
        if (indexed)
            for (var i = 0; i < count; i++) header.Write(container + (ulong)i + 1);
        header.Write(indexed ? count * 24 + (count - 1) * 8 : 0);
        if (indexed)
        {
            for (var i = 0; i < count; i++)
            {
                header.Write(0L);
                header.Write(i == 0 ? 0 : 1);
                header.Write((count - i) * 24 - 8 + (i - 1) * 8);
                header.Write(0L);
            }
            for (var i = 1; i < count; i++) header.Write(container + 1);
        }
        header.Write(0L);
        var length = (int)data.Length;
        if (optionalSegment)
        {
            header.Write((byte)'P');
            header.Write((byte)'O');
        }
        data.SetLength(4096);

        using var toc = new BinaryWriter(File.Create(Path.Combine(root.FullName, name + ".utoc")));
        toc.Write("-==--==--==--==-"u8);
        toc.Write(3);
        foreach (var number in new[] { 144, fileCount + 1, 1, 12, 0, 32, 4096, (int)directory.Length, 1 }) toc.Write(number);
        toc.Write(container);
        toc.Write(new byte[16]);
        toc.Write(8);
        toc.Write(0);
        toc.Write(ulong.MaxValue);
        toc.Write(new byte[48]);
        for (var i = 0; i <= fileCount; i++)
        {
            var segment = optionalSegment && i == fileCount;
            toc.Write(container + (segment ? 1UL : (ulong)i));
            toc.Write(i == 0 ? 6 << 24 : (1 << 24) | (segment ? 1 << 8 : 0));
        }
        for (var i = 0; i <= fileCount; i++)
        {
            var offset = optionalSegment && i > 0 ? length + (i == fileCount ? 1 : 0) : 0;
            toc.Write(BitConverter.GetBytes(offset).Reverse().Prepend((byte)0).ToArray());
            toc.Write(BitConverter.GetBytes(i == 0 ? length : 1).Reverse().Prepend((byte)0).ToArray());
        }
        toc.Write(4096UL << 40);
        toc.Write(4096);
        toc.Write(directory.ToArray());
    }
}
