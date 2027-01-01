using Elsa.Common.Multitenancy;
using Elsa.Features.Services;
using Elsa.Tenants.Extensions;
using Elsa.Tenants.Options;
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

    [Fact]
    public void TryAddTenancyStatus_WithoutTenantsFeature_ReadsIsEnabledTrue()
    {
        var services = new ServiceCollection();
        services.Configure<TenantsOptions>(options => options.IsEnabled = true);
        services.TryAddTenancyStatus();

        using var serviceProvider = services.BuildServiceProvider();
        Assert.True(serviceProvider.GetRequiredService<ITenancyStatus>().IsEnabled);
    }

    [Fact]
    public void TryAddTenancyStatus_WithoutTenantsFeature_ReadsIsEnabledFalse()
    {
        var services = new ServiceCollection();
        services.TryAddTenancyStatus();

        using var serviceProvider = services.BuildServiceProvider();
        Assert.False(serviceProvider.GetRequiredService<ITenancyStatus>().IsEnabled);
    }

    [Fact]
    public void TryAddTenancyStatus_AfterTenantsFeature_DoesNotDuplicate()
    {
        var services = new ServiceCollection();
        var module = Substitute.For<IModule>();
        module.Services.Returns(services);
        new ModuleTenantsFeature(module).Apply();
        services.TryAddTenancyStatus();

        using var serviceProvider = services.BuildServiceProvider();
        Assert.Single(serviceProvider.GetServices<ITenancyStatus>());
        Assert.True(serviceProvider.GetRequiredService<ITenancyStatus>().IsEnabled);
    }
}
