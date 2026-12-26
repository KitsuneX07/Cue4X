using Cue4X.Core;
using Xunit;

namespace Cue4X.Tests;

public class PreviewCacheTests
{
    [Fact]
    public void NextWriteReservesSpaceForCurrentPreviewAcrossFormats()
    {
        var temp = Directory.CreateTempSubdirectory();
        try
        {
            var cache = Path.Combine(temp.FullName, "previews");
            var root = temp.CreateSubdirectory("game").FullName;
            var older = PreviewCache.Store(cache, root, [1], ".wav");
            File.SetLastWriteTimeUtc(older, DateTime.UtcNow.AddHours(-1));
            var newer = PreviewCache.Store(cache, root, [2], ".png");
            using (var file = File.OpenWrite(newer))
                file.SetLength(256L * 1024 * 1024 - 1);

            var current = PreviewCache.Store(cache, root, [3], ".wav");

            Assert.False(File.Exists(older));
            Assert.True(File.Exists(newer));
            Assert.Equal(new byte[] { 3 }, File.ReadAllBytes(current));
        }
        finally
        {
            temp.Delete(true);
        }
    }
}
