using System.Reflection;
using Xunit;

namespace Elsa.Studio.Core.Tests;

public class ToolVersionTests
{
    [Fact]
    public void Display_version_comes_from_the_assembly_informational_version()
    {
        // Arrange: the version the build stamped into Elsa.Studio.Core, without "+commit" or "-preview".
        var informationalVersion = typeof(ToolVersion).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()!
            .InformationalVersion;
        var stampedVersion = Version.Parse(informationalVersion.Split('+')[0].Split('-')[0]);

        // Act
        var displayVersion = ToolVersion.GetDisplayVersion();

        // Assert
        Assert.Equal(stampedVersion.ToString(2), displayVersion);
    }
}
