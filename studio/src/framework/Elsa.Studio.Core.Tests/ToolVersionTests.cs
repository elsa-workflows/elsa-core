using Xunit;

namespace Elsa.Studio.Core.Tests;

public class ToolVersionTests
{
    [Theory]
    [InlineData("3.11.2", "3.11")]
    [InlineData("3.11.2+abc123", "3.11")]
    [InlineData("3.11.0-preview.4+abc123", "3.11")]
    [InlineData("3.12.0-rc.1+abc", "3.12")]
    [InlineData("3.12.1.4", "3.12")]
    public void Display_version_uses_the_stamped_build_version(string informationalVersion, string expected)
    {
        // Arrange: informationalVersion is the input; expected is major.minor of the stamped version.

        // Act
        var displayVersion = ToolVersion.GetDisplayVersion(informationalVersion);

        // Assert
        Assert.Equal(expected, displayVersion);
    }

    [Theory]
    [InlineData("1.0.0")]
    [InlineData("1.0.0+abc123")]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("not-a-version")]
    public void Display_version_falls_back_to_the_known_version_when_not_stamped(string? informationalVersion)
    {
        // Arrange: these informational versions are not a stamped Elsa release version.

        // Act
        var displayVersion = ToolVersion.GetDisplayVersion(informationalVersion);

        // Assert
        Assert.Equal("3.10", displayVersion);
    }

    [Fact]
    public void Persisted_tool_version_is_unchanged()
    {
        // Arrange
        var expected = new Version(3, 10, 0, 0);

        // Act
        var persistedVersion = ToolVersion.Version;

        // Assert
        Assert.Equal(expected, persistedVersion);
    }
}
