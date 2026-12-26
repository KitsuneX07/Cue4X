using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Xunit;

namespace Cue4X.Tests;

public sealed class TitleMediaTests(CliHost host) : CliTestBase(host)
{
    // Same uncompressed v3 layout as Fixtures/generate.py. All names are ASCII.
    private static void Pak(string path, string name, byte[] content)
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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TitleToMedia(bool patchOnly)
    {
        const string title = "雨落小巷";
        var temp = Directory.CreateTempSubdirectory();
        try
        {
            var data = temp.CreateSubdirectory("data");
            var profile = Path.Combine(temp.FullName, "profile.json");
            File.WriteAllText(profile, """{"game":"GAME_UE4_27","root":"data"}""");
            Pak(Path.Combine(data.FullName, "Patch.pak"), "Rows.json", """
                [{"Title":"雨落小巷","Bank":"Fixture/Content/A.bnk","Event":7},
                 {"Title":"雨落小巷"},
                 {"Title":"雨落小巷","Bank":"Fixture/Content/B.bnk","Event":7}]
                """u8.ToArray());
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

            async Task<JsonElement> Items(params string[] args)
            {
                var result = await Run(args, directory: temp.FullName, profile: profile);
                Assert.True(result.Exit == 0, result.Stderr + result.Stdout);
                Assert.Empty(result.Stderr);
                return JsonLine(result.Stdout).GetProperty("items");
            }

            Assert.Empty((await Items("search", title)).EnumerateArray());
            var hits = await Items("search", title, "--scan", "text");
            Assert.Equal(3, hits.GetArrayLength());
            var output = Path.Combine(temp.FullName, "out");
            var withoutEvent = 0;
            var missingStreams = 0;
            var candidates = new List<(string Id, JsonElement Link)>();
            foreach (var hit in hits.EnumerateArray())
            {
                var id = hit.GetProperty("id").GetString()!;
                var at = hit.GetProperty("at").GetString()!;
                var fields = await Items("inspect", id, "--at", at[..at.LastIndexOf('/')]);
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
            Assert.Equal(patchOnly ? 0 : 1, missingStreams);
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
