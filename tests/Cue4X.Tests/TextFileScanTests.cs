using CUE4Parse.FileProvider.Objects;
using CUE4Parse.UE4.Versions;
using Cue4X.Cli;
using Cue4X.Core;
using Xunit;

namespace Cue4X.Tests;

public sealed class TextFileScanTests : IDisposable
{
    private const long MaxFile = 8L * 1024 * 1024;
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory();
    private readonly VersionContainer versions = new(EGame.GAME_UE4_27);

    public void Dispose() => root.Delete(true);

    // Exercise admission by declared size while keeping decoded payloads small.
    private sealed class Candidate : OsGameFile
    {
        public Candidate(DirectoryInfo root, FileInfo info, VersionContainer versions, long size)
            : base(root, info, "Fixture/", versions) => Size = size;
    }

    private Search.Page Scan(params (string Path, long Size)[] inputs)
    {
        File.WriteAllBytes(Path.Combine(root.FullName, "Anchor.uasset"), []);
        using var mount = GameMount.Open(new LocalProfile(root.FullName, "GAME_UE4_27", versions, null, null));
        var files = new Dictionary<string, GameFile>();
        foreach (var (path, size) in inputs)
        {
            var info = new FileInfo(Path.Combine(root.FullName, path));
            info.Directory!.Create();
            File.WriteAllText(info.FullName, "hit");
            var file = new Candidate(root, info, versions, size);
            files.Add(file.Path, file);
        }
        mount.Provider.Files.AddFiles(files);
        var options = new ScanOptions("text", null, null, null, null);
        var filter = new Search.Filter("hit", "", "file", false, null, "literal", 0, 100, "", options);
        return options.Run(filter, mount, new ResourceIndex(mount), default, null);
    }

    [Fact]
    public void OversizeFailsWithoutChargingBytesOrStoppingLaterCultures()
    {
        var page = Scan(("a.txt", MaxFile + 1), ("en/Menu.txt", MaxFile), ("fr/Menu.txt", 3));
        Assert.Equal(new TextCoverage(2, 2, 0, 0, null, 3, MaxFile + 3), page.Scan!.Text);
        Assert.Equal(1, page.Scan.Failed);
        Assert.True(page.Scan.Incomplete);
        Assert.False(page.Scan.Truncated);
        Assert.Equal(["Fixture/en/Menu.txt", "Fixture/fr/Menu.txt"], page.Rows.Select(row => row.Path));
        Assert.Equal(2, page.Rows.Select(row => row.Id).Distinct().Count());
        foreach (var row in page.Rows)
            Assert.Equal(row.Path, ResourceId.Parse(row.Id!).Path);
    }

    [Theory]
    [InlineData(4, MaxFile, null)]
    [InlineData(5, 1, "fileBytes")]
    [InlineData(100, 3, null)]
    [InlineData(101, 3, "files")]
    public void OnlyExcludedCandidatesTruncate(int count, long lastSize, string? limit)
    {
        var size = count <= 5 ? MaxFile : 3;
        var page = Scan(Enumerable.Range(1, count).Select(i => ($"{i:D3}.txt", i == count ? lastSize : size)).ToArray());
        var admitted = limit == null ? count : count - 1;
        Assert.Equal(new TextCoverage(admitted, admitted, 0, 0, limit, admitted, admitted * size), page.Scan!.Text);
        Assert.Equal(0, page.Scan.Failed);
        Assert.Equal(limit != null, page.Scan.Truncated);
        Assert.Equal(limit != null, page.Scan.Incomplete);
    }

    [Fact]
    public void CancellationAfterFirstJsonHitStopsBeforeSecondValue()
    {
        using var cancellation = new CancellationTokenSource();
        var info = new FileInfo(Path.Combine(root.FullName, "hits.json"));
        File.WriteAllText(info.FullName, """["hit","hit"]""");
        var scan = new TextScan("hit", cancellation.Token);
        Assert.Throws<OperationCanceledException>(() =>
            scan.ReadFile(new OsGameFile(info, versions), _ => cancellation.Cancel()));
        Assert.Equal(1, scan.Matches);
        Assert.Equal(2, scan.Visited);
    }
}
