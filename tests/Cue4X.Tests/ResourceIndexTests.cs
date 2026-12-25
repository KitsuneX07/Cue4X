using Cue4X.Core;
using CUE4Parse.FileProvider;
using CUE4Parse.FileProvider.Objects;
using CUE4Parse.UE4.Versions;
using Xunit;

namespace Cue4X.Tests;

public sealed class ResourceIndexTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory();
    private readonly string version = new('A', 64);

    public void Dispose() => root.Delete(true);

    private void Copy(string name, string? target = null) =>
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", name), Path.Combine(root.FullName, target ?? name));

    private GameMount Open(EGame game = EGame.GAME_UE4_27) =>
        GameMount.Open(new LocalProfile(root.FullName, game.ToString(), new VersionContainer(game), null, null));

    private static void Error(string code, Action action) =>
        Assert.Equal(code, Assert.Throws<SelectionError>(action).Code);

    [Fact]
    public void PatchWinsAcrossMountsAndChangesInvalidateBeforeReading()
    {
        Copy("Base.pak");
        string original;
        using (var first = Open())
        {
            var index = new ResourceIndex(first);
            Assert.Equal(2, index.Entries.Count);
            original = index.Entries.Single(e => e.File.Name == "Shield.uasset").Id.Object(1).ToString();
        }
        Copy("Base_1_P.pak");
        string patched;
        using (var second = Open())
        {
            var index = new ResourceIndex(second);
            Assert.Equal(2, index.Entries.Count);
            Assert.Empty(index.Conflicts);
            patched = index.Entries.Single(e => e.File.Name == "Shield.uasset").Id.Object(1).ToString();
            Error("stale_id", () => index.ResolveObject(original, _ => throw new InvalidOperationException()));
            Error("stale_cursor", () => index.ValidateCursorVersion(ResourceId.Parse(original).Version));
        }
        using (var fresh = new DefaultFileProvider(root, SearchOption.TopDirectoryOnly,
                   new VersionContainer(EGame.GAME_UE4_27)))
        {
            fresh.Initialize();
            fresh.Mount();
            using var independent = Open();
            var index = new ResourceIndex(independent.Info.Version, fresh);
            index.ValidateCursorVersion(ResourceId.Parse(patched).Version);
            var selection = index.ResolveObject(patched, file => fresh.LoadPackage(file).ExportMapLength);
            Assert.Equal(1, selection.Slot);
            Assert.Equal("Fixture/Content/Shield.uasset", selection.File.Path);
            Assert.Equal("Shield", fresh.LoadPackage(selection.File).GetExport(selection.Slot!.Value)!.Name);
            Error("not_found", () => index.ResolveObject(patched, _ => 1));
        }
        using var changed = Open(EGame.GAME_UE4_26);
        Error("stale_id", () => new ResourceIndex(changed).Resolve(patched));
    }

    [Fact]
    public void EqualPatchOrdersWithholdOnlyConflictingPaths()
    {
        Copy("Base.pak");
        Copy("Base_1_P.pak");
        Copy("Base_1_P.pak", "Other_1_P.pak");
        using var mount = Open();
        var index = new ResourceIndex(mount);
        Assert.Equal("Badge.uasset", Assert.Single(index.Entries).File.Name);
        var conflict = Assert.Single(index.Conflicts);
        Assert.Equal(new[] { "Base_1_P.pak", "Other_1_P.pak" }, conflict.Sources);
        var error = Assert.Throws<SelectionError>(() => index.Resolve($"pkg:{index.Version}:{conflict.Path}"));
        Assert.Equal("ambiguous_source", error.Code);
        Assert.Equal(conflict.Sources, error.Sources);
    }

    [Fact]
    public void LooseMetadataKeepsMapAndAssetAndExcludesOrphanPayloads()
    {
        foreach (var name in new[] { "X.umap", "X.uasset", "X.uexp", "X.ubulk", "Y.uptnl", "Y.uhd", "Y.ini", "Y.unknown" })
            File.WriteAllText(Path.Combine(root.FullName, name), "not a package");
        using var mount = Open();
        var index = new ResourceIndex(mount);
        Assert.Equal(new[] { "X.uasset", "X.umap", "Y.ini" }, index.Entries.Select(e => e.File.Name));
        var file = index.Entries.Last().Id;
        Assert.StartsWith("file:", file.ToString());
        Error("invalid_argument", () => file.Object(0));
        Error("not_found", () => index.Resolve($"pkg:{index.Version}:{file.Path}"));
        Error("not_found", () => index.Resolve($"file:{index.Version}:{root.Name}/X.uexp"));
    }

    [Fact]
    public void CanonicalPathsRoundTripOnceAndRequireExactCase()
    {
        using var provider = new DefaultFileProvider(root, SearchOption.TopDirectoryOnly,
            pathComparer: StringComparer.OrdinalIgnoreCase);
        var info = new FileInfo(Path.Combine(root.FullName, "雪%23#.uasset"));
        File.WriteAllText(info.FullName, "");
        var file = new OsGameFile(root, info, "Dir:3/\u0080\n", provider.Versions);
        provider.Files.AddFiles(new Dictionary<string, GameFile> { [file.Path] = file });
        var index = new ResourceIndex(version, provider);
        var id = Assert.Single(index.Entries).Id.Object(12);
        Assert.Equal($"obj:{version}:Dir%3A3/%C2%80%0A雪%2523%23.uasset#12", id.ToString());
        Assert.Equal(id, ResourceId.Parse(id.ToString()));
        Assert.Same(file, index.Resolve(id.ToString()).File);
        Error("not_found", () => index.Resolve(id.ToString().Replace("Dir", "dir")));
        Error("invalid_cursor", () => index.ValidateCursorVersion("A"));
        var other = new OsGameFile(root, info, "dir:3/\u0080\n", provider.Versions);
        provider.Files.AddFiles(new Dictionary<string, GameFile> { [other.Path] = other });
        Assert.Single(new ResourceIndex(version, provider).Conflicts);
    }

    [Fact]
    public void RejectsNonCanonicalInput()
    {
        foreach (var path in new[] { "", "/x", "x//y", ".", "../x", "x/..", "C%3A/x", "x\\y", "x#0",
                     "%", "%23%", "%2F", "%41", "%00", "%FF", "%3a", "x:y", "x\n" })
            Error("invalid_argument", () => ResourceId.Parse($"pkg:{version}:{path}"));
        foreach (var suffix in new[] { "", "#", "#-1", "#+1", "#01", "#1#2", "#2147483648", "#１", "# 0" })
            Error("invalid_argument", () => ResourceId.Parse($"obj:{version}:x.uasset{suffix}"));
        foreach (var token in new[] { "", "AA", version + "0", version.ToLowerInvariant(), new string('Z', 64) })
            Error("invalid_argument", () => ResourceId.Parse($"pkg:{token}:x.uasset"));
    }
}
