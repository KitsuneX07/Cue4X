using CUE4Parse.FileProvider;
using CUE4Parse.UE4.Assets;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Exports.Verse;
using CUE4Parse.UE4.Assets.Readers;
using CUE4Parse.UE4.Objects.UObject;
using CUE4Parse.UE4.Readers;
using CUE4Parse.UE4.Versions;
using Cue4X.Core;
using Xunit;

namespace Cue4X.Tests;

public class VerseTests
{
    private sealed class TaggedArchive(byte[] bytes, EGame game)
        : FAssetArchive(new FByteArchive("Digest", bytes, new VersionContainer(game)), null)
    {
        public override FName ReadFName()
        {
            Assert.Equal(0, Read<long>());
            return "None";
        }
    }

    private sealed class Export(IPackage package, int slot) : ResolvedObject(package, slot)
    {
        public override FName Name => "Digest";
        public override ResolvedObject? Outer => ExportIndex == 1 ? new Export(Package, 0) : null;
        public override ResolvedObject Class => new ResolvedLoadedObject(
            new UObject { Name = ExportIndex == 1 ? "VerseDigestEditorOptionalData" : "VerseDigest" });
    }

    private sealed class DigestPackage : AbstractUePackage
    {
        public DigestPackage(DefaultFileProvider provider, UVerseDigest digest, TaggedArchive optional)
            : base("Digest", provider)
        {
            digest.Outer = new ResolvedPackageObject(this);
            ExportsLazy = [new(() => digest), new(() =>
            {
                var child = new UVerseDigestEditorOptionalData { Outer = new Export(this, 0) };
                child.Deserialize(optional, optional.Length);
                return child;
            })];
        }

        public override FPackageFileSummary Summary { get; } = new();
        public override FNameEntrySerialized[] NameMap => [];
        public override int ImportMapLength => 0;
        public override int ExportMapLength => ExportsLazy.Length;
        public override int GetExportIndex(string name, StringComparison comparisonType) => throw new NotSupportedException();
        public override ResolvedObject ResolvePackageIndex(FPackageIndex? index) => new Export(this, index!.Index - 1);
    }

    [Theory]
    [InlineData(EGame.GAME_UE5_8, null)]
    [InlineData(EGame.GAME_UE6_0, EVerseDigestDataPayload.None)]
    [InlineData(EGame.GAME_UE6_0, EVerseDigestDataPayload.EditorOnly)]
    [InlineData(EGame.GAME_UE6_0, EVerseDigestDataPayload.Normal)]
    [InlineData(EGame.GAME_UE6_0, EVerseDigestDataPayload.Normal, true)]
    public void DigestLayout(EGame game, EVerseDigestDataPayload? payload, bool empty = false)
    {
        byte[] code = empty ? [] : "π\r\n"u8.ToArray();
        // Tagged serialization control, None name and absent object GUID.
        byte[] header = new byte[13];
        // Digest, manifest, then four empty dependency/import/preload arrays.
        byte[] body = [.. BitConverter.GetBytes(code.Length), .. code, 3, 0, 0, 0, 65, 66, 67, .. new byte[16]];
        byte[] bytes = [.. header, .. payload.HasValue ? BitConverter.GetBytes((long)payload.Value) : Array.Empty<byte>(),
            .. payload == EVerseDigestDataPayload.Normal ? body : Array.Empty<byte>()];
        using var archive = new TaggedArchive(bytes, game);
        var digest = new UVerseDigest();
        digest.Deserialize(archive, archive.Length);
        Assert.Equal(archive.Length, archive.Position);
        if (payload == EVerseDigestDataPayload.EditorOnly)
        {
            Assert.Null(EmbeddedExport.VerseCode(digest, 0));
            using var optional = new TaggedArchive([.. header, .. body], game);
            using var provider = new DefaultFileProvider(new DirectoryInfo(AppContext.BaseDirectory),
                SearchOption.TopDirectoryOnly, new VersionContainer(game));
            var package = new DigestPackage(provider, digest, optional);
            Assert.Null(EmbeddedExport.VerseCode(digest, 2));
            Assert.Equal(0, optional.Position);
            Assert.Equal(code, EmbeddedExport.VerseCode(digest, 0));
            Assert.Equal(optional.Length, optional.Position);
            Assert.IsType<UVerseDigestEditorOptionalData>(package.ExportsLazy[1].Value);
        }
        if (payload == EVerseDigestDataPayload.Normal)
            Assert.Equal(code, EmbeddedExport.VerseCode(digest, 0));
        else if (payload != EVerseDigestDataPayload.EditorOnly)
            Assert.Null(EmbeddedExport.VerseCode(digest, 0));
    }
}
