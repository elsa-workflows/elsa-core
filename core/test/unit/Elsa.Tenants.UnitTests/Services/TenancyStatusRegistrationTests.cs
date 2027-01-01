using Elsa.Common.Multitenancy;
using Elsa.Features.Services;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using ModuleTenantsFeature = Elsa.Tenants.Features.TenantsFeature;
using ShellTenantsFeature = Elsa.Tenants.ShellFeatures.TenantsFeature;

namespace Elsa.Tenants.UnitTests.Services;

public class TenancyStatusRegistrationTests
{
    [Fact]
    public void ClassicTenantsFeature_RegistersEnabledTenancyStatus()
    {
        var services = new ServiceCollection();
        var module = Substitute.For<IModule>();
        module.Services.Returns(services);

        new ModuleTenantsFeature(module).Apply();

        using var serviceProvider = services.BuildServiceProvider();
        var status = serviceProvider.GetRequiredService<ITenancyStatus>();
        Assert.True(status.IsEnabled);
    }

    [Fact]
    public void ShellTenantsFeature_RegistersEnabledTenancyStatus()
    {
        var services = new ServiceCollection();
        services.AddOptions();

        new ShellTenantsFeature().ConfigureServices(services);

        using var serviceProvider = services.BuildServiceProvider();
        var status = serviceProvider.GetRequiredService<ITenancyStatus>();
        Assert.True(status.IsEnabled);
    }
}
