using CShells;
using CShells.Features;
using CShells.Lifecycle;
using Elsa.ServiceBus.Rebus.Options;
using Elsa.ServiceBus.Rebus.Services;
using Elsa.ServiceBus.Rebus.ShellFeatures;
using Elsa.ServiceBus.Rebus.ShellFeatures.IngressSources;
using Elsa.Workflows.Runtime;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Rebus.Bus;
using Rebus.Config;
using Rebus.Handlers;

namespace Elsa.ServiceBus.Rebus.UnitTests.ShellFeatures;

public class RebusReceiveIngressSourceTests
{
    [Fact]
    public void FeatureRegistersIngressSourceAndDoesNotRegisterADrainHandler()
    {
        var services = new ServiceCollection();

        new RebusFeature(new ShellFeatureContext(new ShellSettings(), [])).ConfigureServices(services);

        Assert.Contains(services, x => x.ServiceType == typeof(RebusReceiveIngressSource) && x.Lifetime == ServiceLifetime.Singleton);
        Assert.Contains(services, x => x.ServiceType == typeof(IIngressSource) && x.Lifetime == ServiceLifetime.Singleton);
        Assert.DoesNotContain(services, x => x.ServiceType == typeof(IDrainHandler) && x.ImplementationType == typeof(RebusReceiveIngressSource));
        Assert.Equal(TimeSpan.MaxValue, RebusReceiveIngressSource.DefaultPauseTimeout);
    }

    [Fact]
    public async Task PauseAsync_PropagatesCancellation_AndDoesNotRecordPaused()
    {
        var workers = new BlockingWorkersApi();
        var controller = new RebusWorkerCountController(workers, Options.Create(new RebusOptions { NumberOfWorkers = 4 }));
        var source = new RebusReceiveIngressSource(controller, new TestLogger());
        using var cts = new CancellationTokenSource();

        var pause = source.PauseAsync(cts.Token);
        await workers.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await cts.CancelAsync();

        var exception = await Record.ExceptionAsync(() => pause.AsTask());

        Assert.IsAssignableFrom<OperationCanceledException>(exception);
        Assert.NotEqual(IngressSourceState.Paused, source.CurrentState);
        Assert.Equal(IngressSourceState.PauseFailed, source.CurrentState);
        Assert.Equal(0, workers.LastSet);

        workers.Release.SetResult();
        await controller.AwaitInFlightAsync();
        Assert.Equal(0, workers.LastSet);
    }

    [Fact]
    public async Task ResumeAsync_RestoresConfiguredWorkerCount()
    {
        var workers = new RecordingWorkersApi();
        var controller = new RebusWorkerCountController(workers, Options.Create(new RebusOptions { NumberOfWorkers = 4 }));
        var source = new RebusReceiveIngressSource(controller, new TestLogger());

        await source.PauseAsync(CancellationToken.None);
        await source.ResumeAsync(CancellationToken.None);

        Assert.Equal([0, 4], workers.Sets);
        Assert.Equal(4, workers.Count);
        Assert.Equal(IngressSourceState.Running, source.CurrentState);
    }

    [Fact]
    public async Task PauseAsync_AfterBusStart_StopsConsumptionUntilResume()
    {
        var received = new TaskCompletionSource<Ping>(TaskCreationOptions.RunContinuationsAsynchronously);
        var services = new ServiceCollection().AddLogging();
        services.Configure<RebusOptions>(o => o.InputQueueName = "elsa-rebus-drain-test");
        new RebusFeature(new ShellFeatureContext(new ShellSettings(), [])).ConfigureServices(services);
        services.AddSingleton(received);
        services.AddRebusHandler<PingHandler>();

        await using var provider = services.BuildServiceProvider();
        var bus = provider.GetRequiredService<IBus>();
        var source = provider.GetRequiredService<RebusReceiveIngressSource>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));

        try
        {
            await source.PauseAsync(timeout.Token);
            Assert.Equal(IngressSourceState.Paused, source.CurrentState);

            await bus.SendLocal(new Ping("during-pause"));

            var paused = await Record.ExceptionAsync(() => received.Task.WaitAsync(TimeSpan.FromSeconds(1), timeout.Token));
            Assert.IsType<TimeoutException>(paused);
            Assert.False(received.Task.IsCompleted);

            await source.ResumeAsync(timeout.Token);
            Assert.Equal(IngressSourceState.Running, source.CurrentState);

            // In-memory may redeliver the paused message on resume, or drop it; send again so
            // consumption is observed either way.
            if (!received.Task.IsCompleted)
                await bus.SendLocal(new Ping("after-resume"));

            var message = await received.Task.WaitAsync(TimeSpan.FromSeconds(5), timeout.Token);
            Assert.False(string.IsNullOrEmpty(message.Label));
        }
        finally
        {
            bus.Dispose();
        }
    }

    public record Ping(string Label);

    private sealed class PingHandler(TaskCompletionSource<Ping> received) : IHandleMessages<Ping>
    {
        public Task Handle(Ping message)
        {
            received.TrySetResult(message);
            return Task.CompletedTask;
        }
    }

    private sealed class TestLogger : ILogger<RebusReceiveIngressSource>
    {
        public List<(LogLevel Level, Exception? Exception, string Message)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => Entries.Add((logLevel, exception, formatter(state, exception)));
    }
}
