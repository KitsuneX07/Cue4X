using CUE4Parse.Utils;
using Xunit;

namespace Cue4X.Tests;

public class NativeDependencyTests
{
    [Fact]
    public void CUE4ParseLoadsNativeLibrary()
    {
        Assert.True(CUE4ParseNatives.IsInitialized, "Failed to load CUE4Parse-Natives.");
    }
}
