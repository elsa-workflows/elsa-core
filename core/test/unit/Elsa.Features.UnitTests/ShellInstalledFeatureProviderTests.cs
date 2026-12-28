using CShells;
using CShells.Features;
using Elsa.Features.Contracts;
using Elsa.Features.Services;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Features.UnitTests;

public class ShellInstalledFeatureProviderTests
{
    private const string Namespace = "Elsa.Features.UnitTests";

    // Resolved from a container, as in a shell, so that these tests also cover which constructor the container selects.
    private readonly IInstalledFeatureProvider _provider = new ServiceCollection()
        .AddSingleton<IEnumerable<ShellFeatureDescriptor>>([CreateDescriptor("StructuredLogs"), CreateDescriptor("ConsoleLogs")])
        .AddSingleton(new ShellSettings(new ShellId("Default"), ["structuredlogs"]))
        .AddSingleton<IInstalledFeatureProvider, ShellInstalledFeatureProvider>()
        .BuildServiceProvider()
        .GetRequiredService<IInstalledFeatureProvider>();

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
