using System.Reflection;
using CShells.Lifecycle;
using Elsa.Common.Multitenancy;
using Elsa.Common.ShellFeatures;
using Elsa.Common.ShellHandlers;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace Elsa.Common.UnitTests.ShellHandlers;

public class ActivateShellTenantsTests
{
    [Fact]
    public void MultitenancyFeature_DeactivatesTenantsInTerminatorInsteadOfDrainHandler()
    {
        var services = new ServiceCollection();

        new MultitenancyFeature().ConfigureServices(services);

        Assert.Contains(services, x => x.ServiceType == typeof(IShellInitializer) && x.ImplementationType == typeof(ActivateShellTenants));
        Assert.Contains(services, x => x.ServiceType == typeof(IShellTerminator) && x.ImplementationType == typeof(ActivateShellTenants));
        Assert.DoesNotContain(services, x => x.ServiceType == typeof(IDrainHandler) && x.ImplementationType == typeof(ActivateShellTenants));
    }

    [Fact]
    public void TenantsActivateAtStartZeroBeforeLaterStartHandlers()
    {
        var order = typeof(ActivateShellTenants).GetCustomAttribute<LifecycleOrderAttribute>();

        Assert.NotNull(order);
        Assert.Equal(LifecyclePhase.Start, order.Phase);
        Assert.Equal(0, order.Order);
    }

    [Fact]
    public async Task InitializeAsync_ActivatesTenants()
    {
        var tenantService = Substitute.For<ITenantService>();
        var handler = new ActivateShellTenants(tenantService);

        await handler.InitializeAsync();

        await tenantService.Received(1).ActivateTenantsAsync(Arg.Any<CancellationToken>());
        await tenantService.DidNotReceive().DeactivateTenantsAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task TerminateAsync_DeactivatesTenants()
    {
        var tenantService = Substitute.For<ITenantService>();
        var handler = new ActivateShellTenants(tenantService);

        await handler.TerminateAsync();

        await tenantService.Received(1).DeactivateTenantsAsync(Arg.Any<CancellationToken>());
        await tenantService.DidNotReceive().ActivateTenantsAsync(Arg.Any<CancellationToken>());
    }
}
