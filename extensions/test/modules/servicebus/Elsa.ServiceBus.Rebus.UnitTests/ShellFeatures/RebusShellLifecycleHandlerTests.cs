using System.Reflection;
using CShells;
using CShells.Features;
using CShells.Lifecycle;
using Elsa.ServiceBus.Rebus.Options;
using Elsa.ServiceBus.Rebus.Services;
using Elsa.ServiceBus.Rebus.ShellFeatures;
using Elsa.ServiceBus.Rebus.ShellFeatures.Handlers;
using Elsa.ServiceBus.Rebus.ShellFeatures.IngressSources;
using Elsa.Workflows.Runtime;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using Rebus.Bus;
using Rebus.Bus.Advanced;

namespace Elsa.ServiceBus.Rebus.UnitTests.ShellFeatures;

public class RebusShellLifecycleHandlerTests
{
    [Fact]
    public void BusStartsAndStopsInStartPhaseAt100()
    {
        var order = typeof(RebusShellLifecycleHandler).GetCustomAttribute<LifecycleOrderAttribute>();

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

        new RebusFeature(new ShellFeatureContext(new ShellSettings(), [])).ConfigureServices(services);

        Assert.Contains(services, x => x.ServiceType == typeof(IShellInitializer) && x.ImplementationType == typeof(RebusShellLifecycleHandler));
        Assert.Contains(services, x => x.ServiceType == typeof(IShellTerminator) && x.ImplementationType == typeof(RebusShellLifecycleHandler));
        Assert.DoesNotContain(services, x => x.ServiceType == typeof(IDrainHandler) && x.ImplementationType == typeof(RebusShellLifecycleHandler));
        Assert.Contains(services, x => x.ServiceType == typeof(RebusReceiveIngressSource) && x.Lifetime == ServiceLifetime.Singleton);
        Assert.Contains(services, x => x.ServiceType == typeof(IIngressSource) && x.Lifetime == ServiceLifetime.Singleton);
    }

    [Fact]
    public async Task TerminateAsync_LogsAndDoesNotThrowWhenDisposeFails()
    {
        var bus = Substitute.For<IBus>();
        bus.When(x => x.Dispose()).Do(_ => throw new InvalidOperationException("bus dispose failed"));
        var controller = new RebusWorkerCountController(new RecordingWorkersApi(), Options.Create(new RebusOptions()));
        var handler = new RebusShellLifecycleHandler(bus, controller, NullLogger<RebusShellLifecycleHandler>.Instance);

        var exception = await Record.ExceptionAsync(() => handler.TerminateAsync());

        Assert.Null(exception);
    }

    [Fact]
    public async Task TerminateAsync_WaitsForInFlightSetNumberOfWorkersBeforeDisposing()
    {
        var workers = new BlockingWorkersApi();
        var controller = new RebusWorkerCountController(workers, Options.Create(new RebusOptions()));
        var bus = Substitute.For<IBus>();
        var disposed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bus.When(x => x.Dispose()).Do(_ => disposed.TrySetResult());
        var handler = new RebusShellLifecycleHandler(bus, controller, NullLogger<RebusShellLifecycleHandler>.Instance);

        var set = controller.SetNumberOfWorkersAsync(0, CancellationToken.None);
        await workers.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var terminate = handler.TerminateAsync();
        var raced = await Record.ExceptionAsync(() => disposed.Task.WaitAsync(TimeSpan.FromSeconds(1)));

        Assert.IsType<TimeoutException>(raced);
        bus.DidNotReceive().Dispose();

        workers.Release.SetResult();
        await terminate;
        await set;
        Assert.True(disposed.Task.IsCompleted);
    }
}

internal sealed class RecordingWorkersApi : IWorkersApi
{
    public int Count { get; private set; }
    public List<int> Sets { get; } = [];

    public void SetNumberOfWorkers(int numberOfWorkers)
    {
        Sets.Add(numberOfWorkers);
        Count = numberOfWorkers;
    }
}

internal sealed class BlockingWorkersApi : IWorkersApi
{
    public int Count { get; private set; }
    public int LastSet { get; private set; } = -1;
    public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public void SetNumberOfWorkers(int numberOfWorkers)
    {
        Entered.TrySetResult();
        Release.Task.GetAwaiter().GetResult();
        LastSet = numberOfWorkers;
        Count = numberOfWorkers;
    }
}
