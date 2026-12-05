using System.Reflection;
using CShells.Lifecycle;
using Elsa.ServiceBus.Rebus.Services;
using Elsa.ServiceBus.Rebus.ShellFeatures;
using Elsa.ServiceBus.Rebus.ShellFeatures.Handlers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Rebus.Bus;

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

        TestFeature.Create().ConfigureServices(services);

        Assert.Contains(services, x => x.ServiceType == typeof(IShellInitializer) && x.ImplementationType == typeof(RebusShellLifecycleHandler));
        Assert.Contains(services, x => x.ServiceType == typeof(IShellTerminator) && x.ImplementationType == typeof(RebusShellLifecycleHandler));
        Assert.DoesNotContain(services, x => x.ServiceType == typeof(IDrainHandler) && x.ImplementationType == typeof(RebusShellLifecycleHandler));
    }

    [Fact]
    public async Task InitializeAsync_StartsTheConfiguredWorkerCount()
    {
        var workers = new RecordingWorkersApi();
        var handler = CreateHandler(FakeBus.Create(workers), numberOfWorkers: 3);

        await handler.InitializeAsync();

        Assert.Equal([3], workers.Sets);
    }

    [Fact]
    public async Task TerminateAsync_DisposesTheBus()
    {
        var bus = FakeBus.Create(new RecordingWorkersApi());
        var handler = CreateHandler(bus);

        await handler.TerminateAsync(CancellationToken.None);

        bus.Received(1).Dispose();
    }

    [Fact]
    public async Task TerminateAsync_LogsAndDoesNotThrowWhenDisposeFails()
    {
        var bus = FakeBus.Create(new RecordingWorkersApi());
        bus.When(x => x.Dispose()).Do(_ => throw new InvalidOperationException("bus dispose failed"));
        var handler = CreateHandler(bus);

        var exception = await Record.ExceptionAsync(() => handler.TerminateAsync());

        Assert.Null(exception);
    }

    [Fact]
    public async Task TerminateAsync_WaitsForInFlightWorkerChangeBeforeDisposing()
    {
        var workers = new BlockingWorkersApi();
        var bus = FakeBus.Create(workers);
        var workBus = new RebusWorkBus(bus, TestOptions.Create());
        var handler = new RebusShellLifecycleHandler(workBus, NullLogger<RebusShellLifecycleHandler>.Instance);

        var pause = workBus.PauseAsync(CancellationToken.None);
        await workers.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var terminate = handler.TerminateAsync();
        await Task.Delay(TimeSpan.FromMilliseconds(300));

        bus.DidNotReceive().Dispose();

        workers.Release.SetResult();
        await terminate.WaitAsync(TimeSpan.FromSeconds(5));
        await pause;
        bus.Received(1).Dispose();
    }

    [Fact]
    public async Task StopAsync_WhenCancelled_ReturnsImmediatelyAndDisposesAfterInFlightCompletes()
    {
        var workers = new BlockingWorkersApi();
        var bus = FakeBus.Create(workers);
        var workBus = new RebusWorkBus(bus, TestOptions.Create());
        var disposed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var inFlightFinishedAtDispose = false;
        bus.When(x => x.Dispose()).Do(_ =>
        {
            inFlightFinishedAtDispose = workers.Completed;
            disposed.TrySetResult();
        });

        using var pauseCts = new CancellationTokenSource();
        var pause = workBus.PauseAsync(pauseCts.Token);
        await workers.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await pauseCts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pause);

        using var stopCts = new CancellationTokenSource();
        await stopCts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => workBus.StopAsync(stopCts.Token));

        bus.DidNotReceive().Dispose();
        await Assert.ThrowsAsync<ObjectDisposedException>(() => workBus.StartAsync(CancellationToken.None));

        // A second stop is a no-op; disposal still happens exactly once after the in-flight change finishes.
        await workBus.StopAsync(CancellationToken.None);
        bus.DidNotReceive().Dispose();

        workers.Release.SetResult();
        await disposed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        bus.Received(1).Dispose();
        Assert.True(inFlightFinishedAtDispose);
    }

    [Fact]
    public async Task TerminateAsync_WhenCancelled_ReturnsImmediatelyAndDisposesAfterInFlightCompletes()
    {
        var workers = new BlockingWorkersApi();
        var bus = FakeBus.Create(workers);
        var workBus = new RebusWorkBus(bus, TestOptions.Create());
        var handler = new RebusShellLifecycleHandler(workBus, NullLogger<RebusShellLifecycleHandler>.Instance);
        var disposed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var inFlightFinishedAtDispose = false;
        bus.When(x => x.Dispose()).Do(_ =>
        {
            inFlightFinishedAtDispose = workers.Completed;
            disposed.TrySetResult();
        });

        using var pauseCts = new CancellationTokenSource();
        var pause = workBus.PauseAsync(pauseCts.Token);
        await workers.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await pauseCts.CancelAsync();
        await Record.ExceptionAsync(() => pause);

        using var stopCts = new CancellationTokenSource();
        await stopCts.CancelAsync();
        var exception = await Record.ExceptionAsync(() => handler.TerminateAsync(stopCts.Token));

        Assert.Null(exception);
        bus.DidNotReceive().Dispose();

        workers.Release.SetResult();
        await disposed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        bus.Received(1).Dispose();
        Assert.True(inFlightFinishedAtDispose);
    }

    [Fact]
    public async Task StartAsync_AfterStop_ThrowsObjectDisposedException()
    {
        var workBus = new RebusWorkBus(FakeBus.Create(new RecordingWorkersApi()), TestOptions.Create());
        await workBus.StopAsync(CancellationToken.None);

        var exception = await Record.ExceptionAsync(() => workBus.StartAsync(CancellationToken.None));

        Assert.IsType<ObjectDisposedException>(exception);
    }

    [Fact]
    public async Task StartAsync_WhenNumberOfWorkersIsLessThanOne_Throws()
    {
        var workBus = new RebusWorkBus(FakeBus.Create(new RecordingWorkersApi()), TestOptions.Create(numberOfWorkers: 0));

        var exception = await Record.ExceptionAsync(() => workBus.StartAsync(CancellationToken.None));

        Assert.IsType<ArgumentOutOfRangeException>(exception);
    }

    private static RebusShellLifecycleHandler CreateHandler(IBus bus, int numberOfWorkers = 1)
    {
        var workBus = new RebusWorkBus(bus, TestOptions.Create(numberOfWorkers));
        return new RebusShellLifecycleHandler(workBus, NullLogger<RebusShellLifecycleHandler>.Instance);
    }
}
