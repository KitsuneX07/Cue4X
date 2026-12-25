using CUE4Parse.FileProvider;
using CUE4Parse.UE4.Assets.Exports.Texture;
using CUE4Parse.UE4.Versions;
using Xunit;

namespace Cue4X.Tests;

public class PackageFixtureTests
{
    [Theory]
    [InlineData(false, 10)]
    [InlineData(true, 40)]
    public void ReadsEffectiveTextures(bool patched, int firstRed)
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var fixtures = Path.Combine(AppContext.BaseDirectory, "Fixtures");
            File.Copy(Path.Combine(fixtures, "Base.pak"), Path.Combine(directory.FullName, "Base.pak"));
            if (patched)
                File.Copy(Path.Combine(fixtures, "Base_1_P.pak"), Path.Combine(directory.FullName, "Base_1_P.pak"));

            using var provider = new DefaultFileProvider(directory, SearchOption.TopDirectoryOnly,
                new VersionContainer(EGame.GAME_UE4_27));
            provider.Initialize();
            provider.Mount();
            Assert.Equal(4, provider.Files.Keys.Distinct().Count());
            CheckPackage("Shield", firstRed, firstRed + 10);
            CheckPackage("Badge", 30);

            void CheckPackage(string asset, params int[] reds)
            {
                var package = provider.LoadPackage($"Fixture/Content/{asset}.uasset");
                Assert.Equal(reds.Length, package.ExportMapLength);
                for (var i = 0; i < reds.Length; i++)
                {
                    var texture = Assert.IsType<UTexture2D>(package.GetExport(i));
                    Assert.Equal(asset, texture.Name);
                    Assert.Equal(new[] { reds[i], reds[i] + 1 },
                        texture.Properties.Where(p => p.Name.Text == "Score").Select(p => Assert.IsType<int>(p.Tag!.GenericValue)));
                    Assert.Equal("PF_B8G8R8A8", texture.Format.ToString());
                    var mip = Assert.Single(texture.PlatformData.Mips);
                    Assert.Equal((1, 1), (mip.SizeX, mip.SizeY));
                    Assert.Equal(new byte[] { 3, 2, (byte)reds[i], 255 }, mip.BulkData!.Data);
                }
            }
        }
        finally
        {
            directory.Delete(true);
        }
    }
}
