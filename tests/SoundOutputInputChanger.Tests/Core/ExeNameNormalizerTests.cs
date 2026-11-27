using SoundOutputInputChanger.Core.Services;

namespace SoundOutputInputChanger.Tests.Core;

public class ExeNameNormalizerTests
{
    [Theory]
    [InlineData(@"C:\Program Files\Zoom\bin\Zoom.EXE", "zoom.exe")]
    [InlineData("  SPOTIFY.exe  ", "spotify.exe")]
    [InlineData("teams", "teams.exe")]
    [InlineData("", "")]
    [InlineData("   ", "")]
    [InlineData(null, "")]
    public void Normalize_ExtractsLowercaseExeFilename(string? input, string expected)
    {
        Assert.Equal(expected, ExeNameNormalizer.Normalize(input));
    }
}
