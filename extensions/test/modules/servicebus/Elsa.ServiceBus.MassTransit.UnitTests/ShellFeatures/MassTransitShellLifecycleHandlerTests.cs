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
        // CShells teardown is the mirror of startup (Start before Default), so this slot stops the bus
        // before unordered ActivateShellTenants deactivates tenants in Default.
        Assert.True(order.Phase > LifecyclePhase.Default);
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

    [Fact]
    public async Task TerminateAsync_LogsAndDoesNotThrowWhenStopFails()
    {
        var bus = Substitute.For<IBusControl>();
        bus.StopAsync(Arg.Any<CancellationToken>()).Returns<Task>(_ => throw new InvalidOperationException("bus stop failed"));

        var handler = new MassTransitShellLifecycleHandler(bus, NullLogger<MassTransitShellLifecycleHandler>.Instance);

        var exception = await Record.ExceptionAsync(() => handler.TerminateAsync());

        Assert.Null(exception);
    }
}
