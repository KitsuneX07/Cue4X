using System.Text;
using System.Text.Json;
using Xunit;
using Xunit.Abstractions;

namespace Cue4X.Tests;

public sealed class AgentBudgetTests(CliHost host, ITestOutputHelper output) : CliTestBase(host)
{
    private readonly List<(string Step, int Stdout, int Stderr)> calls = [];

    private static int Bytes(string text) => Encoding.UTF8.GetByteCount(text.ReplaceLineEndings("\n"));

    private void CheckBudget(string name, int count, int stdout, int stderr = 0)
    {
        var bytes = calls.Sum(call => call.Stdout);
        var errors = calls.Sum(call => call.Stderr);
        var report = $"{name}: {calls.Count} calls, stdout {bytes} ({bytes - stdout:+0;-0;0}), " +
            $"stderr {errors} ({errors - stderr:+0;-0;0}) bytes. Steps: {string.Join(", ", calls)}";
        output.WriteLine(report);
        Assert.True(calls.Count <= count && bytes <= stdout && errors <= stderr, report);
        calls.Clear();
    }

    [Fact]
    public void MainSkillFitsContext()
    {
        var size = Bytes(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "SKILL.md")));
        const int limit = 15500;
        Assert.True(size <= limit, $"SKILL.md: {size} bytes (+{size - limit})");
    }

    [Theory]
    [InlineData("--help", 1250)]
    [InlineData("info --help", 1600)]
    [InlineData("search --help", 3550)]
    [InlineData("inspect --help", 5050)]
    [InlineData("export --help", 7600)]
    [InlineData("schema info", 3650)]
    [InlineData("schema search", 11300)]
    [InlineData("schema inspect", 11800)]
    [InlineData("schema export", 15500)]
    public async Task DiscoveryFitsContext(string command, int budget)
    {
        var result = await Success(command.Split(' '));
        Assert.NotEmpty(result);
        calls.Add((command, Bytes(result), 0));
        CheckBudget(command, 1, budget);
    }

    [Fact]
    public async Task ReplaySkillWorkflows()
    {
        var directory = Directory.CreateTempSubdirectory();
        var profile = Path.Combine(directory.FullName, "demo.json");
        var config = Path.Combine(directory.FullName, "config");
        var prefix = JsonSerializer.Serialize(directory.FullName)[1..^1];
        async Task<JsonElement> Step(int exit, params string[] args)
        {
            var result = await Run(args, directory.FullName, config, profile);
            Assert.True(result.Exit == exit, result.Stderr);
            if (exit == 0) Assert.Empty(result.Stderr);
            else Assert.Equal("partial", JsonLine(result.Stderr).GetProperty("code").GetString());
            calls.Add((args[0], Bytes(result.Stdout.Replace(prefix, "<tmp>")), Bytes(result.Stderr.Replace(prefix, "<tmp>"))));
            return JsonLine(result.Stdout);
        }

        try
        {
            File.WriteAllText(profile, """{"game":"GAME_UE4_27","root":"data"}""");
            var root = directory.CreateSubdirectory("data");
            foreach (var file in Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "Fixtures"), "Base*.pak"))
                File.Copy(file, Path.Combine(root.FullName, Path.GetFileName(file)));
            for (var i = 0; i < 100; i++)
                File.WriteAllText(Path.Combine(root.FullName, $"test{i:D2}.db"), $"text{i:D2}");

            var package = Assert.Single((await Step(0, "search", "Shield")).GetProperty("items").EnumerateArray());
            var objects = (await Step(0, "inspect", package.GetProperty("id").GetString()!)).GetProperty("items");
            Assert.Equal(2, objects.GetArrayLength());
            Assert.All(objects.EnumerateArray(), row => Assert.Equal("Shield", row.GetProperty("name").GetString()));
            var id = objects[1].GetProperty("id").GetString()!;
            Assert.EndsWith("#1", id);
            CheckBudget("same name", 2, 920);

            var scan = await Step(0, "search", "Shield", "--scan", "properties", "--property", "Score", "--value", "51");
            var hit = Assert.Single(scan.GetProperty("items").EnumerateArray());
            Assert.Equal(id, hit.GetProperty("id").GetString());
            var check = await Step(0, "inspect", id, "--at", hit.GetProperty("at").GetString()!);
            Assert.Equal(51, check.GetProperty("selected").GetProperty("value").GetInt32());
            CheckBudget("property", 2, 780);

            string[] query = ["search", "--kind", "file", "--ext", "db"];
            var page = await Step(0, query);
            Assert.False(page.GetProperty("partial").GetBoolean());
            CheckBudget("default page", 1, 3350);

            var ids = new List<string>();
            string? cursor = null;
            do
            {
                Assert.True(calls.Count < 5, "Expected to discover 100 files in five pages.");
                string[] args = [.. query, "--fields", "id"];
                page = await Step(0, cursor == null ? args : [.. args, "--cursor", cursor]);
                Assert.False(page.GetProperty("partial").GetBoolean());
                Assert.True(page.GetProperty("coverage").GetProperty("scanned").GetInt32() >= 100);
                foreach (var row in page.GetProperty("items").EnumerateArray())
                {
                    Assert.Single(row.EnumerateObject());
                    ids.Add(row.GetProperty("id").GetString()!);
                }
                Assert.InRange(ids.Count, 1, 100);
                cursor = page.GetProperty("next").GetString();
            } while (cursor != null);
            Assert.Equal(100, ids.Distinct().Count());
            File.WriteAllLines(Path.Combine(directory.FullName, "ids.txt"), ids);
            CheckBudget("discovery", 5, 11500);
            var batch = await Step(0, "export", "--summary", "--ids-file", "ids.txt", "--format", "raw", "--output", "out", "--manifest", "rows.jsonl");
            var receipts = File.ReadLines(Path.Combine(directory.FullName, "rows.jsonl")).Select(line => JsonLine(line + "\n")).ToArray();
            Assert.Equal(ids, receipts.Select(row => row.GetProperty("id").GetString()));
            Assert.Equal(100, batch.GetProperty("succeeded").GetInt32());
            Assert.Equal(0, batch.GetProperty("failed").GetInt32());
            Assert.Equal(receipts.Sum(row => new FileInfo(row.GetProperty("path").GetString()!).Length), batch.GetProperty("bytes").GetInt64());
            Assert.Equal(Path.Combine(directory.FullName, "rows.jsonl"), batch.GetProperty("manifest").GetString());
            Assert.False(batch.GetProperty("partial").GetBoolean());
            foreach (var row in receipts)
            {
                var path = row.GetProperty("path").GetString()!;
                Assert.Equal(File.ReadAllText(Path.Combine(root.FullName, Path.GetFileName(path))), File.ReadAllText(path));
            }
            CheckBudget("export summary", 1, 200);

            string[] raw = ["--format", "raw", "--output", "retry"];
            await Step(0, ["export", ids[0], .. raw]);
            var mixed = await Step(6, ["export", ids[0], ids[1], .. raw]);
            var rows = mixed.GetProperty("items");
            Assert.Equal("output_exists", rows[0].GetProperty("code").GetString());
            var written = rows[1].GetProperty("path").GetString()!;
            Assert.True(File.Exists(written));
            var retry = await Step(0, "export", rows[0].GetProperty("id").GetString()!, "--format", "raw", "--output", "recovered");
            Assert.True(File.Exists(retry.GetProperty("items")[0].GetProperty("path").GetString()));
            CheckBudget("recover", 3, 920, 180);

            var stale = id[..4] + new string('0', 64) + id[68..];
            var failed = await Run(["export", stale, "--format", "json", "--output", "stale"], directory.FullName, config, profile);
            Assert.Equal(4, failed.Exit);
            Assert.Empty(failed.Stdout);
            Assert.Equal("stale_id", JsonLine(failed.Stderr).GetProperty("code").GetString());
            var destination = Path.Combine(directory.FullName, "stale");
            Assert.False(Directory.Exists(destination) && Directory.EnumerateFiles(destination, "*", SearchOption.AllDirectories).Any());
        }
        finally
        {
            directory.Delete(true);
        }
    }
}
