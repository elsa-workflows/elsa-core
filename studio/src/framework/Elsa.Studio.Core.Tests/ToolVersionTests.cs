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

    [Theory]
    [InlineData("3.11.2", "3.11.2")]
    [InlineData("3.11.2+abc123", "3.11.2")]
    [InlineData("3.12.0-rc.1+abc", "3.12.0")]
    [InlineData("3.12.1.4", "3.12.1.4")]
    public void Persisted_version_is_derived_from_the_stamped_build_version(string informationalVersion, string expected)
    {
        // Arrange: informationalVersion is the input; expected is its numeric version without suffixes.

        // Act
        var version = ToolVersion.GetVersion(informationalVersion);

        // Assert
        Assert.Equal(new Version(expected), version);
    }

    [Theory]
    [InlineData("1.0.0")]
    [InlineData("1.0.0+abc123")]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("not-a-version")]
    public void Persisted_version_falls_back_to_the_known_version_when_not_stamped(string? informationalVersion)
    {
        // Arrange: these informational versions are not a stamped Elsa release version.

        // Act
        var version = ToolVersion.GetVersion(informationalVersion);

        // Assert
        Assert.Equal(new Version(3, 10, 0, 0), version);
    }

    [Fact]
    public void Persisted_version_of_this_build_is_never_below_3()
    {
        // Arrange: the test build may or may not be stamped, so only the lower bound is asserted.

        // Act
        var version = ToolVersion.Version;

        // Assert
        Assert.True(version.Major >= 3, $"Expected a 3.x or later version but got {version}.");
    }

    [Fact]
    public void Display_version_is_the_persisted_version_as_major_minor()
    {
        // Arrange
        var expected = ToolVersion.Version.ToString(2);

        // Act
        var displayVersion = ToolVersion.GetDisplayVersion();

        // Assert
        Assert.Equal(expected, displayVersion);
    }
}
