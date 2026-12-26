using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Xunit;

namespace Cue4X.Tests;

public sealed class TitleMediaTests(CliHost host) : CliTestBase(host)
{
    // Same uncompressed v3 layout as Fixtures/generate.py. All names are ASCII.
    internal static void Pak(string path, string name, byte[] content)
    {
        using var file = new BinaryWriter(File.Create(path));
        void Entry(BinaryWriter writer)
        {
            writer.Write(0L);
            writer.Write((long)content.Length);
            writer.Write((long)content.Length);
            writer.Write(0);
            writer.Write(SHA1.HashData(content));
            writer.Write(new byte[5]);
        }

        Entry(file);
        file.Write(content);
        var start = file.BaseStream.Position;
        using var buffer = new MemoryStream();
        using var index = new BinaryWriter(buffer);
        void FString(string value)
        {
            index.Write(value.Length + 1);
            index.Write(Encoding.ASCII.GetBytes(value + "\0"));
        }

        FString("../../../Fixture/Content/");
        index.Write(1);
        FString(name);
        Entry(index);
        file.Write(buffer.ToArray());
        file.Write(0x5A6F12E1);
        file.Write(3);
        file.Write(start);
        file.Write(buffer.Length);
        file.Write(SHA1.HashData(buffer.ToArray()));
    }

    // UE4.27 tagged DataTable layout from Fixtures/generate.py, split at the export offset.
    private static void WriteTable(DirectoryInfo data, string title)
    {
        string[] names = ["None", "/Script/CoreUObject", "Package", "/Script/Engine", "Class",
            "DataTable", "Records", "RowStruct", "ObjectProperty", "First", "Second",
            "Title", "Bank", "Event", "StrProperty", "IntProperty"];
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        void Name(string key) => writer.Write((long)Array.IndexOf(names, key));
        void Ints(params int[] values)
        {
            foreach (var value in values)
                writer.Write(value);
        }

        stream.Position = 256;
        foreach (var name in names)
        {
            writer.Write(name.Length + 1);
            writer.Write(Encoding.ASCII.GetBytes(name + "\0"));
            writer.Write(0);
        }

        var imports = (int)stream.Position;
        Name("/Script/CoreUObject");
        Name("Package");
        writer.Write(0);
        Name("/Script/Engine");
        Name("/Script/CoreUObject");
        Name("Class");
        writer.Write(-1);
        Name("DataTable");
        var export = (int)stream.Position;
        var header = export + 104;
        stream.Position = 0;
        Ints(unchecked((int)0x9E2A83C1), -7, 0, 0, 0, 0, header);
        Ints(5);
        writer.Write("None"u8);
        writer.Write((byte)0);
        Ints(unchecked((int)0x80000200), names.Length, 256, 0, 0, 1, export, 2, imports);
        stream.Position += 104;
        Ints(-1, header);

        void Tag(string field, string type, int size)
        {
            Name(field);
            Name(type);
            Ints(size, 0);
            writer.Write((byte)0);
        }

        void StringTag(string field, string value)
        {
            Tag(field, "StrProperty", 4 + (value.Length + 1) * 2);
            writer.Write(-value.Length - 1);
            writer.Write(Encoding.Unicode.GetBytes(value + "\0"));
        }

        stream.Position = header;
        Tag("RowStruct", "ObjectProperty", 4);
        Ints(-2);
        Name("None");
        Ints(0, 2);
        Name("First");
        StringTag("Title", title);
        Name("None");
        Name("Second");
        StringTag("Title", title);
        StringTag("Bank", "Fixture/Content/A.bnk");
        Tag("Event", "IntProperty", 4);
        Ints(7);
        Name("None");
        var size = stream.Position - header;
        writer.Write(0x9E2A83C1u);

        stream.Position = export;
        Ints(-2, 0, 0, 0);
        Name("Records");
        Ints(3);
        writer.Write(size);
        writer.Write((long)header);
        stream.Position += 40;
        Ints(-1, 0, 0, 0, 0);
        var bytes = stream.ToArray();
        Pak(Path.Combine(data.FullName, "Header.pak"), "Records.uasset", bytes[..header]);
        Pak(Path.Combine(data.FullName, "Payload.pak"), "Records.uexp", bytes[header..]);
    }

    [Fact]
    public Task TaggedTitleToMedia() => VerifyMedia(false, true);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task TitleToMedia(bool patchOnly) => VerifyMedia(patchOnly, false);

    private async Task VerifyMedia(bool patchOnly, bool table)
    {
        const string title = "雨落小巷";
        var temp = Directory.CreateTempSubdirectory();
        try
        {
            var data = temp.CreateSubdirectory("data");
            var profile = Path.Combine(temp.FullName, "profile.json");
            File.WriteAllText(profile, """{"game":"GAME_UE4_27","root":"data"}""");
            if (table)
                WriteTable(data, title);
            else
            {
                Pak(Path.Combine(data.FullName, "Patch.pak"), "Rows.json", """
                    [{"Title":"雨落小巷","Bank":"Fixture/Content/A.bnk","Event":7},
                     {"Title":"雨落小巷"},
                     {"Title":"雨落小巷","Bank":"Fixture/Content/B.bnk","Event":7}]
                    """u8.ToArray());
            }
            if (!patchOnly)
            {
                var bank = WwiseTests.Bank([8,0,0,0], WwiseTests.Play(8, 10), WwiseTests.Sound(10, 42));
                Pak(Path.Combine(data.FullName, "Base.pak"), "A.bnk", [
                    .. bank[..^30], .. "DIDX"u8, 24,0,0,0,
                    41,0,0,0, 0,0,0,0, 2,0,0,0,
                    42,0,0,0, 2,0,0,0, 2,0,0,0,
                    .. "DATA"u8, 4,0,0,0, 1,2,3,4
                ]);
                Pak(Path.Combine(data.FullName, "Extra.pak"), "B.bnk",
                    WwiseTests.Bank([8,0,0,0], WwiseTests.Play(8, 10), WwiseTests.Sound(10, 43, 2)));
            }

            async Task<JsonElement> Page(params string[] args)
            {
                var result = await Run(args, directory: temp.FullName, profile: profile);
                Assert.True(result.Exit == 0, result.Stderr + result.Stdout);
                Assert.Empty(result.Stderr);
                return JsonLine(result.Stdout);
            }

            async Task<JsonElement> Items(params string[] args) => (await Page(args)).GetProperty("items");

            Assert.Empty((await Items("search", title)).EnumerateArray());
            var hits = await Items("search", title, "--scan", "text");
            Assert.Equal(table ? 2 : 3, hits.GetArrayLength());
            var output = Path.Combine(temp.FullName, "out");
            var withoutEvent = 0;
            var missingStreams = 0;
            var candidates = new List<(string Id, JsonElement Link)>();
            foreach (var hit in hits.EnumerateArray())
            {
                var id = hit.GetProperty("id").GetString()!;
                var selector = hit.GetProperty("at").GetString()!;
                JsonElement fields;
                if (table)
                {
                    Assert.Equal("dataTable.field", hit.GetProperty("source").GetString());
                    var entry = hit.GetProperty("index").ToString();
                    var selected = await Page("inspect", id, "--entry", entry, "--at", selector);
                    Assert.Equal(title, selected.GetProperty("selected").GetProperty("value").GetString());
                    fields = await Items("inspect", id, "--entry", entry);
                }
                else
                {
                    fields = await Items("inspect", id, "--at", selector[..selector.LastIndexOf('/')]);
                }

                var row = fields.EnumerateArray().ToDictionary(x => x.GetProperty("name").GetString()!, x => x.GetProperty("value"));
                Assert.Equal(title, row["Title"].GetString());
                if (!row.ContainsKey("Event"))
                {
                    withoutEvent++;
                    Assert.Single(row);
                    continue;
                }

                var path = row["Bank"].GetString()!;
                var files = await Items("search", Path.GetFileName(path), "--kind", "file");
                if (patchOnly)
                {
                    Assert.Empty(files.EnumerateArray());
                    continue;
                }

                var bankFile = Assert.Single(files.EnumerateArray(), f => f.GetProperty("path").GetString() == path);
                var bankId = bankFile.GetProperty("id").GetString()!;
                var nodes = await Items("inspect", bankId);
                var association = Assert.Single(nodes.EnumerateArray()
                    .Select(x => x.GetProperty("value"))
                    .Where(x => x.ValueKind == JsonValueKind.Object && x.TryGetProperty("association", out _))
                    .Select(x => x.GetProperty("association")), a => a.GetProperty("eventId").GetInt32() == row["Event"].GetInt32());
                var link = Assert.Single(association.GetProperty("links").EnumerateArray());
                Assert.Equal(8, link.GetProperty("actionId").GetInt32());
                Assert.Equal(10, link.GetProperty("soundId").GetInt32());
                if (link.GetProperty("scope").GetString() == "stream")
                {
                    missingStreams++;
                    Assert.Equal("missingMedia", link.GetProperty("status").GetString());
                    Assert.Equal("unresolved", association.GetProperty("status").GetString());
                    continue;
                }

                Assert.Equal("matched", link.GetProperty("status").GetString());
                Assert.True(association.GetProperty("complete").GetBoolean());
                Assert.Equal("matched", association.GetProperty("status").GetString());
                Assert.Equal("embedded", link.GetProperty("scope").GetString());
                Assert.Equal(42, link.GetProperty("mediaId").GetInt32());
                candidates.Add((bankId, link));
            }

            Assert.Equal(1, withoutEvent);
            Assert.Equal(patchOnly || table ? 0 : 1, missingStreams);
            Assert.False(Directory.Exists(output));
            if (patchOnly)
            {
                Assert.Empty(candidates);
                return;
            }

            // Simulate explicit approval of the verified embedded row only.
            var confirmed = Assert.Single(candidates);
            var index = confirmed.Link.GetProperty("index").GetInt32();
            Assert.Equal(2, index);
            var receipt = Assert.Single((await Items("export", confirmed.Id, "--format", "media",
                "--media-index", index.ToString(), "--output", output)).EnumerateArray());
            var artifact = Assert.Single(receipt.GetProperty("artifacts").EnumerateArray());
            Assert.Equal(confirmed.Id, artifact.GetProperty("owner").GetString());
            Assert.Equal(confirmed.Link.GetProperty("index").GetInt32(), artifact.GetProperty("index").GetInt32());
            Assert.Equal(confirmed.Link.GetProperty("mediaId").ToString(), artifact.GetProperty("mediaId").GetString());
            Assert.Equal(2, artifact.GetProperty("bytes").GetInt32());
            var selectedPath = Assert.Single(Directory.GetFiles(output));
            Assert.Equal(artifact.GetProperty("path").GetString(), selectedPath);
            Assert.EndsWith("A.bnk.2.42.wem", selectedPath);
            Assert.Equal(new byte[] { 3, 4 }, File.ReadAllBytes(selectedPath));

            if (table)
                return;

            var all = Path.Combine(temp.FullName, "all");
            var full = Assert.Single((await Items("export", confirmed.Id, "--format", "media", "--output", all)).EnumerateArray());
            var members = full.GetProperty("artifacts");
            Assert.Equal(2, Directory.GetFiles(all).Length);
            Assert.Equal(2, members.GetArrayLength());
            Assert.Equal(new byte[] { 1, 2 }, File.ReadAllBytes(members[0].GetProperty("path").GetString()!));
            Assert.Equal(artifact.GetProperty("offset").GetInt32(), members[1].GetProperty("offset").GetInt32());
            Assert.Equal(File.ReadAllBytes(selectedPath), File.ReadAllBytes(members[1].GetProperty("path").GetString()!));
        }
        finally
        {
            temp.Delete(true);
        }
    }
}
