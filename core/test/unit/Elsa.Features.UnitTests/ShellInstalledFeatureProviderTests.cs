using CShells;
using CShells.Features;
using Elsa.Features.Services;

namespace Elsa.Features.UnitTests;

public class ShellInstalledFeatureProviderTests
{
    private const string Namespace = "Elsa.Features.UnitTests";

    private readonly ShellInstalledFeatureProvider _provider = new(
        [CreateDescriptor("StructuredLogs"), CreateDescriptor("ConsoleLogs")],
        new ShellSettings(new ShellId("Default"), ["structuredlogs"]));

    [Fact]
    public void List_ReturnsOnlyFeaturesTheShellEnabled()
    {
        Assert.Equal(["StructuredLogs"], _provider.List().Select(x => x.Name));
    }

    [Fact]
    public void Find_IgnoresFeaturesTheShellDidNotEnable()
    {
        Assert.NotNull(_provider.Find($"{Namespace}.StructuredLogs"));
        Assert.Null(_provider.Find($"{Namespace}.ConsoleLogs"));
    }

    private static ShellFeatureDescriptor CreateDescriptor(string id) => new(id) { StartupType = typeof(ShellInstalledFeatureProviderTests) };
}
