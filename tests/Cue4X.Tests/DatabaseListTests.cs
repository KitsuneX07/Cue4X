using System.Text.Json;
using Xunit;

namespace Cue4X.Tests;

public sealed class DatabaseListTests(CliHost host) : CliTestBase(host)
{
    [Fact]
    public async Task FindResumesInsideAndAcrossExplicitDatabases()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var root = directory.CreateSubdirectory("data");
            var profile = Path.Combine(directory.FullName, "demo.json");
            File.WriteAllText(profile, """{"game":"GAME_UE4_27","root":"data"}""");
            File.WriteAllBytes(Path.Combine(root.FullName, "stub.uasset"), [0]);
            var empty = Path.Combine(root.FullName, "000.db");
            DatabaseTests.Create(empty, "CREATE TABLE t(body); INSERT INTO t VALUES('absent');");
            for (var i = 1; i <= 108; i++) File.Copy(empty, Path.Combine(root.FullName, $"{i:D3}.db"));
            using (var padding = File.OpenWrite(empty)) padding.SetLength(33 * 1024 * 1024);
            DatabaseTests.Create(Path.Combine(root.FullName, "109.db"),
                "CREATE TABLE t(body); INSERT INTO t VALUES('prefix 目标'),(printf('%0600d',1)||'目标'),('目标');");
            File.WriteAllBytes(Path.Combine(root.FullName, "110.db"), [0]);
            var ids = new List<string>();
            string? cursor = null;
            do
            {
                string[] search = ["search", "--kind", "file", "--ext", "db", "--fields", "id", "--limit", "100"];
                var result = await Run(cursor == null ? search : [.. search, "--cursor", cursor], profile: profile);
                Assert.Equal(0, result.Exit);
                var page = JsonLine(result.Stdout);
                ids.AddRange(page.GetProperty("items").EnumerateArray().Select(row => row.GetProperty("id").GetString()!));
                cursor = page.GetProperty("next").GetString();
            } while (cursor != null);
            Assert.Equal(111, ids.Count);
            var list = Path.Combine(directory.FullName, "ids.txt");
            File.WriteAllLines(list, ids);
            string[] args = ["inspect", "--ids-file", list, "--find", "目标"];
            async Task<JsonElement> Read(int exit, params string[] options)
            {
                var result = await Run([.. args, .. options], profile: profile);
                Assert.True(result.Exit == exit, result.Stderr);
                if (exit == 0) Assert.Empty(result.Stderr);
                else Assert.Equal(exit switch { 2 => "invalid_cursor", 4 => "stale_cursor", _ => "partial" },
                    JsonLine(result.Stderr).GetProperty("code").GetString());
                if (exit is 0 or 6) return JsonLine(result.Stdout);
                Assert.Empty(result.Stdout);
                return default;
            }
            var first = await Read(0, "--limit", "100");
            Assert.Equal(100, first.GetProperty("items").GetArrayLength());
            Assert.Equal(11, first.GetProperty("remaining").GetInt32());
            Assert.All(first.GetProperty("items").EnumerateArray(), item => Assert.Equal("no_match", item.GetProperty("status").GetString()));
            cursor = first.GetProperty("next").GetString()!;
            var middle = await Read(0, "--limit", "10", "--cursor", cursor);
            var hit = middle.GetProperty("items")[9];
            Assert.Equal(ids[109], hit.GetProperty("id").GetString());
            Assert.Equal(0, hit.GetProperty("hits")[0].GetProperty("row").GetInt32());
            var resume = middle.GetProperty("next").GetString()!;
            var last = await Read(6, "--cursor", resume, "--no-daemon");
            Assert.Equal(JsonValueKind.Null, last.GetProperty("next").ValueKind);
            var hits = last.GetProperty("items")[0].GetProperty("hits");
            Assert.Equal([1, 2], hits.EnumerateArray().Select(row => row.GetProperty("row").GetInt32()));
            Assert.Contains("目标", hits[0].GetProperty("snippets").GetProperty("body").GetString());
            Assert.Equal("decode_failed", last.GetProperty("items")[1].GetProperty("error").GetProperty("code").GetString());
            File.WriteAllLines(list, [ids[0], ids[0]]);
            var stopped = await Read(6);
            Assert.True(stopped.GetProperty("budget").GetBoolean());
            Assert.Equal(1, stopped.GetProperty("remaining").GetInt32());
            var done = await Read(0, "--cursor", stopped.GetProperty("next").GetString()!);
            Assert.Equal(0, done.GetProperty("remaining").GetInt32());
            File.WriteAllLines(list, ids.AsEnumerable().Reverse());
            await Read(2, "--cursor", resume);
            File.WriteAllLines(list, ids);
            File.WriteAllBytes(Path.Combine(root.FullName, "other.uasset"), [0]);
            await Read(4, "--cursor", resume);
        }
        finally { directory.Delete(true); }
    }
}
