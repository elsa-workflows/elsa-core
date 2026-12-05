using System.Reflection;
using CShells;
using CShells.Features;
using CShells.Lifecycle;
using Elsa.ServiceBus.MassTransit.ShellFeatures;
using Elsa.ServiceBus.MassTransit.ShellFeatures.Handlers;
using MassTransit;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace Elsa.ServiceBus.MassTransit.UnitTests.ShellFeatures;

public class MassTransitShellLifecycleHandlerTests
{
    [Fact]
    public void BusStartsAndStopsInStartPhaseAt100()
    {
        var order = typeof(MassTransitShellLifecycleHandler).GetCustomAttribute<LifecycleOrderAttribute>();

        Assert.NotNull(order);
        Assert.Equal(LifecyclePhase.Start, order.Phase);
        Assert.Equal(100, order.Order);
    }

    [Fact]
    public void BusStartsInInitializerAndStopsInTerminator()
    {
        var services = new ServiceCollection();

        new MassTransitFeature(new ShellFeatureContext(new ShellSettings(), [])).ConfigureServices(services);

        Assert.Contains(services, x => x.ServiceType == typeof(IShellInitializer) && x.ImplementationType == typeof(MassTransitShellLifecycleHandler));
        Assert.Contains(services, x => x.ServiceType == typeof(IShellTerminator) && x.ImplementationType == typeof(MassTransitShellLifecycleHandler));
        Assert.DoesNotContain(services, x => x.ServiceType == typeof(IDrainHandler) && x.ImplementationType == typeof(MassTransitShellLifecycleHandler));
    }

    /// <summary>
    /// CShells 0.0.29 runs <see cref="IShellTerminator"/>s in mirror-reversed order: descending
    /// phase, then descending order (<see cref="LifecyclePhase"/> remarks and
    /// <see cref="IShellTerminator"/> remarks). The planner itself is internal, but the public
    /// phase values already give the required outcome: Start (2000) tears down before Default (1000),
    /// so a Start/100 bus stop runs before unordered <c>ActivateShellTenants</c> deactivation.
    /// </summary>
    [Fact]
    public void ReverseTerminatorOrderStopsBusBeforeDefaultPhaseTenantDeactivation()
    {
        var busOrder = typeof(MassTransitShellLifecycleHandler).GetCustomAttribute<LifecycleOrderAttribute>();

        Assert.NotNull(busOrder);
        Assert.Equal(LifecyclePhase.Start, busOrder.Phase);
        Assert.Equal(100, busOrder.Order);
        Assert.Equal(0, (int)LifecyclePhase.Prepare);
        Assert.Equal(1000, (int)LifecyclePhase.Default);
        Assert.Equal(2000, (int)LifecyclePhase.Start);
        Assert.True((int)busOrder.Phase > (int)LifecyclePhase.Default);
    }

    [Fact]
    public async Task BusStaysRunningWhileDrainPublishes_ThenTerminatorStopsIt()
    {
        var bus = Substitute.For<IBusControl>();
        var running = false;
        bus.StartAsync(Arg.Any<CancellationToken>()).Returns(_ =>
        {
            running = true;
            return Task.FromResult(Substitute.For<BusHandle>());
        });
        bus.StopAsync(Arg.Any<CancellationToken>()).Returns(_ =>
        {
            running = false;
            return Task.CompletedTask;
        });

        var handler = new MassTransitShellLifecycleHandler(bus, NullLogger<MassTransitShellLifecycleHandler>.Instance);
        await handler.InitializeAsync();
        Assert.True(running);

        var publishedWhileRunning = false;
        var drain = new PublishingDrainHandler(() => publishedWhileRunning = running);
        await drain.DrainAsync(Substitute.For<IDrainExtensionHandle>(), CancellationToken.None);

        Assert.True(publishedWhileRunning);
        Assert.True(running);

        await handler.TerminateAsync();

        Assert.False(running);
        await bus.Received(1).StopAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task TerminateAsync_LogsAndDoesNotThrowWhenStopFails()
    {
        var bus = Substitute.For<IBusControl>();
        bus.StopAsync(Arg.Any<CancellationToken>()).Returns<Task>(_ => throw new InvalidOperationException("bus stop failed"));

        var handler = new MassTransitShellLifecycleHandler(bus, NullLogger<MassTransitShellLifecycleHandler>.Instance);

        var exception = await Record.ExceptionAsync(() => handler.TerminateAsync());

        Assert.Null(exception);
    }

    private sealed class PublishingDrainHandler(Action publish) : IDrainHandler
    {
        public Task DrainAsync(IDrainExtensionHandle extensionHandle, CancellationToken cancellationToken)
        {
            publish();
            return Task.CompletedTask;
        }
    }
}
