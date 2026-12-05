using System.Reflection;
using CShells;
using CShells.Features;
using CShells.Lifecycle;
using Elsa.Common.ShellHandlers;
using Elsa.ServiceBus.MassTransit.ShellFeatures;
using Elsa.ServiceBus.MassTransit.ShellFeatures.Handlers;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.ServiceBus.MassTransit.UnitTests.ShellFeatures;

public class MassTransitShellLifecycleHandlerTests
{
    [Fact]
    public void BusStartsAfterTenantsAndTiesWithQuartzByDesign()
    {
        var busOrder = typeof(MassTransitShellLifecycleHandler).GetCustomAttribute<LifecycleOrderAttribute>();
        var tenantOrder = typeof(ActivateShellTenants).GetCustomAttribute<LifecycleOrderAttribute>();

        Assert.NotNull(busOrder);
        Assert.NotNull(tenantOrder);
        Assert.Equal(LifecyclePhase.Start, busOrder.Phase);
        Assert.Equal(LifecyclePhase.Start, tenantOrder.Phase);
        Assert.True(busOrder.Order > tenantOrder.Order);
        // QuartzShellLifecycleHandler is also [LifecycleOrder(LifecyclePhase.Start, 100)]. The shared slot is
        // intentional: Quartz does not depend on the bus.
        Assert.Equal(100, busOrder.Order);
    }

    [Fact]
    public void BusStartsInInitializerAndStopsInDrainHandler()
    {
        var services = new ServiceCollection();

        new MassTransitFeature(new ShellFeatureContext(new ShellSettings(), [])).ConfigureServices(services);

        Assert.Contains(services, x => x.ServiceType == typeof(IShellInitializer) && x.ImplementationType == typeof(MassTransitShellLifecycleHandler));
        Assert.Contains(services, x => x.ServiceType == typeof(IDrainHandler) && x.ImplementationType == typeof(MassTransitShellLifecycleHandler));
        Assert.DoesNotContain(services, x => x.ServiceType == typeof(IShellTerminator));
    }
}
