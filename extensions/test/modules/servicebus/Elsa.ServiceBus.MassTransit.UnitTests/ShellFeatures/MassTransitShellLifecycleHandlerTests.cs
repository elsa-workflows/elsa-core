using System.Reflection;
using CShells;
using CShells.Features;
using CShells.Lifecycle;
using Elsa.ServiceBus.MassTransit.ShellFeatures;
using Elsa.ServiceBus.MassTransit.ShellFeatures.Handlers;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.ServiceBus.MassTransit.UnitTests.ShellFeatures;

public class MassTransitShellLifecycleHandlerTests
{
    [Fact]
    public void BusStartsInStartPhaseAfterTenantActivation()
    {
        var order = typeof(MassTransitShellLifecycleHandler).GetCustomAttribute<LifecycleOrderAttribute>();

        Assert.NotNull(order);
        Assert.Equal(LifecyclePhase.Start, order.Phase);
        Assert.Equal(100, order.Order);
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
