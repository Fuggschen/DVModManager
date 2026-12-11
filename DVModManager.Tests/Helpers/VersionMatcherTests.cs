using DVModManager.Helpers;
using Xunit;

namespace DVModManager.Tests.Helpers;

public class VersionMatcherTests
{
    [Theory]
    [InlineData("1.4.0", "1.4.0", true)]
    [InlineData("v1.4.0", "1.4.0", true)]
    [InlineData(" V1.4.0 ", "1.4.0", true)]
    [InlineData("0.93.0-BETA.4", "0.93.0-beta.4", true)]
    [InlineData("1.4", "1.4.0", false)]
    [InlineData("1.4.4", "1.4.0", false)]
    [InlineData("0.93.0", "0.93.0-beta.4", false)]
    [InlineData("", "1.0.0", false)]
    [InlineData(null, "1.0.0", false)]
    public void Matches_ComparesExactVersions(string? a, string? b, bool expected)
    {
        Assert.Equal(expected, VersionMatcher.Matches(a, b));
    }
}
