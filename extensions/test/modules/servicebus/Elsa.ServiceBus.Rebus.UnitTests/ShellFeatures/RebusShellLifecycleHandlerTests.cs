using System.Reflection;
using CShells.Lifecycle;
using Elsa.ServiceBus.Rebus.Services;
using Elsa.ServiceBus.Rebus.ShellFeatures;
using Elsa.ServiceBus.Rebus.ShellFeatures.Handlers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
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
        await handler.TerminateAsync();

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
        var workBus = new RebusWorkBus(bus, TestOptions.Create(), NullLogger<RebusWorkBus>.Instance);
        var handler = new RebusShellLifecycleHandler(workBus, TestBroadcast.Create(), NullLogger<RebusShellLifecycleHandler>.Instance);

        var inFlightFinishedAtDispose = false;
        bus.When(x => x.Dispose()).Do(_ => inFlightFinishedAtDispose = workers.Completed);

        var pause = workBus.PauseAsync(CancellationToken.None);
        await workers.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var terminate = handler.TerminateAsync();
        Assert.False(terminate.IsCompleted);

        workers.Release.SetResult();
        await terminate.WaitAsync(TimeSpan.FromSeconds(5));
        await pause;

        bus.Received(1).Dispose();
        Assert.True(inFlightFinishedAtDispose);
    }

    [Fact]
    public async Task StopAsync_WhenCancelled_ReturnsImmediatelyAndDisposesAfterInFlightCompletes()
    {
        var workers = new BlockingWorkersApi();
        var bus = FakeBus.Create(workers);
        var workBus = new RebusWorkBus(bus, TestOptions.Create(), NullLogger<RebusWorkBus>.Instance);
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
    public async Task StopAsync_WhenCancelledAndDisposeThrows_LogsTheFailure()
    {
        var workers = new BlockingWorkersApi();
        var bus = FakeBus.Create(workers);
        var logger = new RecordingLogger<RebusWorkBus>();
        var workBus = new RebusWorkBus(bus, TestOptions.Create(), logger);
        var disposeException = new InvalidOperationException("bus dispose failed");
        bus.When(x => x.Dispose()).Do(_ => throw disposeException);

        using var pauseCts = new CancellationTokenSource();
        var pause = workBus.PauseAsync(pauseCts.Token);
        await workers.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await pauseCts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pause);

        using var stopCts = new CancellationTokenSource();
        await stopCts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => workBus.StopAsync(stopCts.Token));
        bus.DidNotReceive().Dispose();

        workers.Release.SetResult();
        await logger.Logged.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var entry = Assert.Single(logger.Entries);
        Assert.Equal(LogLevel.Error, entry.Level);
        Assert.Same(disposeException, entry.Exception);
        Assert.Contains("dispose", entry.Message, StringComparison.OrdinalIgnoreCase);
        bus.Received(1).Dispose();
    }

    [Fact]
    public async Task TerminateAsync_WhenCancelled_ReturnsImmediatelyAndDisposesAfterInFlightCompletes()
    {
        var workers = new BlockingWorkersApi();
        var bus = FakeBus.Create(workers);
        var workBus = new RebusWorkBus(bus, TestOptions.Create(), NullLogger<RebusWorkBus>.Instance);
        var logger = new RecordingLogger<RebusShellLifecycleHandler>();
        var handler = new RebusShellLifecycleHandler(workBus, TestBroadcast.Create(), logger);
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
        Assert.Contains(logger.Entries, e => e.Level == LogLevel.Information && e.Message.Contains("cancelled", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(logger.Entries, e => e.Level >= LogLevel.Error);

        workers.Release.SetResult();
        await disposed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        bus.Received(1).Dispose();
        Assert.True(inFlightFinishedAtDispose);
    }

    [Fact]
    public async Task StartAsync_AfterStop_ThrowsObjectDisposedException()
    {
        var workBus = new RebusWorkBus(FakeBus.Create(new RecordingWorkersApi()), TestOptions.Create(), NullLogger<RebusWorkBus>.Instance);
        await workBus.StopAsync(CancellationToken.None);

        var exception = await Record.ExceptionAsync(() => workBus.StartAsync(CancellationToken.None));

        Assert.IsType<ObjectDisposedException>(exception);
    }

    [Fact]
    public async Task StartAsync_WhenNumberOfWorkersIsLessThanOne_Throws()
    {
        var workBus = new RebusWorkBus(FakeBus.Create(new RecordingWorkersApi()), TestOptions.Create(numberOfWorkers: 0), NullLogger<RebusWorkBus>.Instance);

        var exception = await Record.ExceptionAsync(() => workBus.StartAsync(CancellationToken.None));

        Assert.IsType<ArgumentOutOfRangeException>(exception);
    }

    private static RebusShellLifecycleHandler CreateHandler(IBus bus, int numberOfWorkers = 1)
    {
        var workBus = new RebusWorkBus(bus, TestOptions.Create(numberOfWorkers), NullLogger<RebusWorkBus>.Instance);
        return new RebusShellLifecycleHandler(workBus, TestBroadcast.Create(), NullLogger<RebusShellLifecycleHandler>.Instance);
    }
}
