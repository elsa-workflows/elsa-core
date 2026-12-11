using Xunit;

namespace Elsa.Studio.Core.Tests;

public class ToolVersionTests
{
    [Theory]
    [InlineData("3.11.2", "3.11")]
    [InlineData("3.11.2+abc123", "3.11")]
    [InlineData("3.11.0-preview.4+abc123", "3.11")]
    public void Display_version_uses_the_stamped_build_version(string informationalVersion, string expected)
    {
        Assert.Equal(expected, ToolVersion.GetDisplayVersion(informationalVersion));
    }

    [Theory]
    [InlineData("1.0.0")]
    [InlineData("1.0.0+abc123")]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("not-a-version")]
    public void Display_version_falls_back_to_the_known_version_when_not_stamped(string? informationalVersion)
    {
        Assert.Equal("3.10", ToolVersion.GetDisplayVersion(informationalVersion));
    }

    [Fact]
    public void Persisted_tool_version_is_unchanged()
    {
        Assert.Equal(new Version(3, 10, 0, 0), ToolVersion.Version);
    }
}
