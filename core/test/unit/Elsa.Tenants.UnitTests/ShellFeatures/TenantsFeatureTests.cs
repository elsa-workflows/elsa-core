using Elsa.Common.Multitenancy;
using Elsa.Tenants.Extensions;
using Elsa.Tenants.ShellFeatures;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Tenants.UnitTests.ShellFeatures;

public class TenantsFeatureTests
{
    [Fact]
    public void ConfigureServices_ReportsTenancyEnabled()
    {
        var services = new ServiceCollection();
        services.AddOptions();

        new TenantsFeature().ConfigureServices(services);

        using var serviceProvider = services.BuildServiceProvider();
        Assert.True(serviceProvider.GetRequiredService<ITenancyStatus>().IsEnabled);
    }

    [Fact]
    public void ConfigureServices_ReportsTenancyEnabledAfterTryAddTenancyStatus()
    {
        var services = new ServiceCollection();
        services.TryAddTenancyStatus();

        new TenantsFeature().ConfigureServices(services);

        using var serviceProvider = services.BuildServiceProvider();
        Assert.True(serviceProvider.GetRequiredService<ITenancyStatus>().IsEnabled);
    }
}
