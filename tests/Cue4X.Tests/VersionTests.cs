using System.Text.Json;
using Xunit;

namespace Cue4X.Tests;

public sealed class VersionTests(CliHost host) : CliTestBase(host)
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CompareEffectiveBytesAcrossProcesses(bool independent)
    {
        if (!independent && !OperatingSystem.IsWindows()) return;
        var directory = Directory.CreateTempSubdirectory();
        var root = directory.CreateSubdirectory("data");
        var profile = Path.Combine(directory.FullName, "demo.json");
        var archive = Path.Combine(root.FullName, "Base.pak");
        var sidecar = Path.Combine(root.FullName, "A.uexp");
        async Task<JsonElement> Check(int exit, string? code, params string[] args)
        {
            var result = await Run(independent ? [.. args, "--no-daemon"] : args, directory.FullName, profile: profile);
            Assert.True(result.Exit == exit, result.Stderr);
            if (code != null)
            {
                Assert.Empty(result.Stdout);
                Assert.Equal(code, JsonLine(result.Stderr).GetProperty("code").GetString());
                return default;
            }
            Assert.Empty(result.Stderr);
            return JsonLine(result.Stdout);
        }
        try
        {
            File.WriteAllText(profile, """{"game":"GAME_UE4_27","root":"data"}""");
            File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Base.pak"), archive);
            File.WriteAllText(Path.Combine(root.FullName, "A.uasset"), "body");
            File.WriteAllText(sidecar, "old");
            var removed = Path.Combine(root.FullName, "B.uasset");
            File.WriteAllText(removed, "gone");
            var first = await Check(0, null, "snapshot", "before.json");
            var saved = File.ReadAllText(Path.Combine(directory.FullName, "before.json"));
            Assert.DoesNotContain(directory.FullName, saved);
            Assert.DoesNotContain("GAME_UE4_27", saved);
            await Check(4, "output_exists", "snapshot", "before.json");
            await Check(2, "invalid_argument", "snapshot", "data/bad.json");
            Assert.False(File.Exists(Path.Combine(root.FullName, "bad.json")));
            File.SetLastWriteTimeUtc(archive, DateTime.UtcNow.AddDays(-1));
            var same = await Check(0, null, "diff", "before.json");
            Assert.Equal(first.GetProperty("resources").GetInt32(), same.GetProperty("unchanged").GetInt32());
            var stamp = File.GetLastWriteTimeUtc(sidecar);
            File.WriteAllText(sidecar, "new");
            File.SetLastWriteTimeUtc(sidecar, stamp);
            var changed = await Check(0, null, "diff", "before.json");
            Assert.Equal(1, changed.GetProperty("modified").GetInt32());
            File.Delete(removed);
            File.WriteAllText(Path.Combine(root.FullName, "C.uasset"), "here");
            var page = await Check(0, null, "diff", "before.json", "--limit", "1");
            foreach (var field in new[] { "added", "modified", "removed" })
                Assert.Equal(1, page.GetProperty(field).GetInt32());
            Assert.StartsWith("pkg:", page.GetProperty("items")[0].GetProperty("currentId").GetString());
            var cursor = page.GetProperty("next").GetString()!;
            var rest = await Check(0, null, "diff", "before.json", "--cursor", cursor);
            Assert.Equal(2, rest.GetProperty("items").GetArrayLength());
            await Check(0, null, "snapshot", "after.json");
            if (!independent)
            {
                async Task<JsonElement> Background(params string[] args)
                {
                    var submission = await Check(0, null, [.. args, "--async"]);
                    var id = submission.GetProperty("id").GetString()!;
                    var status = submission;
                    for (var attempt = 0; attempt < 30 && status.GetProperty("state").GetString() is "queued" or "running"; attempt++)
                        status = await Check(0, null, "jobs", "status", id);
                    Assert.Equal("completed", status.GetProperty("state").GetString());
                    Assert.True(status.GetProperty("packagesRead").GetInt32() > 0);
                    return await Check(0, null, "jobs", "result", id);
                }
                var receipt = await Background("snapshot", "queued.json");
                Assert.Equal(first.GetProperty("resources").GetInt32(), receipt.GetProperty("resources").GetInt32());
                var result = await Background("diff", "before.json");
                Assert.Equal(3, result.GetProperty("items").GetArrayLength());
            }
            File.WriteAllText(sidecar, "alt");
            await Check(4, "stale_cursor", "diff", "before.json", "--cursor", cursor);
            var patch = Path.Combine(root.FullName, "Base_1_P.pak");
            File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Base_1_P.pak"), patch);
            var patched = await Check(0, null, "diff", "after.json");
            Assert.Contains(patched.GetProperty("items").EnumerateArray(),
                item => item.GetProperty("path").GetString()!.EndsWith("/Shield.uasset", StringComparison.Ordinal) &&
                    item.GetProperty("changeType").GetString() == "modified");
            var conflict = Path.Combine(root.FullName, "Conflict_1_P.pak");
            File.Copy(patch, conflict);
            await Check(4, "ambiguous_source", "diff", "before.json");
            File.Delete(conflict);
            File.Delete(archive);
            await Check(5, "missing_source", "diff", "before.json");
            File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Base.pak"), archive);
            File.WriteAllText(Path.Combine(root.FullName, "secret.pak"), "broken");
            await Check(6, "partial", "diff", "before.json");
            await Check(6, "partial", "snapshot", "partial.json");
            Assert.False(File.Exists(Path.Combine(directory.FullName, "partial.json")));
            var offline = await Check(0, null, "diff", "before.json", "--to", "after.json");
            Assert.Equal(3, offline.GetProperty("items").GetArrayLength());
            Assert.All(offline.GetProperty("items").EnumerateArray(), row => Assert.Equal(JsonValueKind.Null, row.GetProperty("currentId").ValueKind));
            File.WriteAllText(Path.Combine(directory.FullName, "after.json"), "{}");
            await Check(2, "invalid_snapshot", "diff", "before.json", "--to", "after.json");
        }
        finally
        {
            if (!independent) await Run(["daemon", "stop"]);
            directory.Delete(true);
        }
    }
}
