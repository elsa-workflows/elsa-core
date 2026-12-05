using CShells.Lifecycle;
using Elsa.ServiceBus.Rebus.Options;
using Elsa.ServiceBus.Rebus.Services;
using Elsa.ServiceBus.Rebus.ShellFeatures;
using Elsa.ServiceBus.Rebus.ShellFeatures.Handlers;
using Elsa.ServiceBus.Rebus.ShellFeatures.IngressSources;
using Elsa.Workflows.Runtime;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Rebus.Activation;
using Rebus.Bus;
using Rebus.Bus.Advanced;
using Rebus.Config;
using Rebus.Handlers;
using Rebus.Transport.InMem;

namespace Elsa.ServiceBus.Rebus.UnitTests.ShellFeatures;

public class RebusWorkBusIngressSourceTests
{
    [Fact]
    public void FeatureRegistersIngressSourceAndDoesNotRegisterADrainHandler()
    {
        var services = new ServiceCollection();

        TestFeature.Create().ConfigureServices(services);

        Assert.Contains(services, x => x.ServiceType == typeof(RebusWorkBusIngressSource) && x.Lifetime == ServiceLifetime.Singleton);
        Assert.Contains(services, x => x.ServiceType == typeof(IIngressSource) && x.Lifetime == ServiceLifetime.Singleton);
        Assert.DoesNotContain(services, x => x.ServiceType == typeof(IDrainHandler) && x.ImplementationType == typeof(RebusWorkBusIngressSource));
        Assert.Equal(TimeSpan.MaxValue, CreateSource(new RecordingWorkersApi()).PauseTimeout);
    }

    [Fact]
    public async Task PauseAsync_SetsZeroWorkers()
    {
        var workers = new RecordingWorkersApi();
        var source = CreateSource(workers);

        await source.PauseAsync(CancellationToken.None);

        Assert.Equal([0], workers.Sets);
        Assert.Equal(IngressSourceState.Paused, source.CurrentState);
    }

    [Fact]
    public async Task PauseAsync_PropagatesCancellation_AndDoesNotRecordPaused()
    {
        var workers = new BlockingWorkersApi();
        var source = CreateSource(workers);
        using var cts = new CancellationTokenSource();

        var pause = source.PauseAsync(cts.Token);
        await workers.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await cts.CancelAsync();

        var exception = await Record.ExceptionAsync(() => pause.AsTask());

        Assert.IsAssignableFrom<OperationCanceledException>(exception);
        Assert.Equal(IngressSourceState.PauseFailed, source.CurrentState);

        workers.Release.SetResult();
    }

    [Fact]
    public async Task PauseAsync_LogsFailuresAndPropagates()
    {
        var logger = new TestLogger();
        var source = new RebusWorkBusIngressSource(CreateWorkBus(new ThrowingWorkersApi()), logger);

        var exception = await Record.ExceptionAsync(() => source.PauseAsync(CancellationToken.None).AsTask());

        Assert.IsType<InvalidOperationException>(exception);
        Assert.Equal(IngressSourceState.PauseFailed, source.CurrentState);
        Assert.Contains(logger.Entries, e => e.Level == LogLevel.Error && e.Exception is InvalidOperationException);
    }

    [Fact]
    public async Task ResumeAsync_WhileAnEarlierCallIsStillRunning_WaitsForItBeforeSettingTheCount()
    {
        var workers = new BlockingWorkersApi();
        var source = CreateSource(workers, numberOfWorkers: 4);
        using var cts = new CancellationTokenSource();

        var pause = source.PauseAsync(cts.Token);
        await workers.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await cts.CancelAsync();
        await Record.ExceptionAsync(() => pause.AsTask());

        var resume = source.ResumeAsync(CancellationToken.None).AsTask();
        Assert.False(resume.IsCompleted);

        workers.Release.SetResult();
        await resume.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal([0, 4], workers.Sets);
        Assert.Equal(1, workers.MaxActive);
        Assert.Equal(IngressSourceState.Running, source.CurrentState);
    }

    [Fact]
    public async Task ResumeAsync_RestoresConfiguredWorkerCount()
    {
        var workers = new RecordingWorkersApi();
        var source = CreateSource(workers, numberOfWorkers: 4);

        await source.PauseAsync(CancellationToken.None);
        await source.ResumeAsync(CancellationToken.None);

        Assert.Equal([0, 4], workers.Sets);
        Assert.Equal(IngressSourceState.Running, source.CurrentState);
    }

    [Fact]
    public async Task BusStart_WithoutTransport_FailsWithAClearMessage()
    {
        var services = new ServiceCollection().AddLogging();
        TestFeature.Create().ConfigureServices(services);
        await using var provider = services.BuildServiceProvider();

        var exception = Record.Exception(() => provider.GetRequiredService<RebusWorkBus>());

        Assert.NotNull(exception);
        Assert.Contains(nameof(RebusOptions.ConfigureTransport), Messages(exception));
    }

    [Fact]
    public async Task BusConsumesNothingUntilInitialized()
    {
        await using var test = CreateInMemoryBus();

        await test.Bus.SendLocal(new Ping("before-init"));

        // With no workers nothing can consume the message, so there is nothing to wait for.
        Assert.Equal(0, test.Bus.Advanced.Workers.Count);
        Assert.False(test.Received.Task.IsCompleted);

        await test.Handler.InitializeAsync();

        var message = await test.Received.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("before-init", message.Label);
    }

    [Fact]
    public async Task PauseAsync_AfterBusStart_StopsConsumptionUntilResume()
    {
        await using var test = CreateInMemoryBus();
        await test.Handler.InitializeAsync();

        await test.Source.PauseAsync(CancellationToken.None);
        Assert.Equal(IngressSourceState.Paused, test.Source.CurrentState);

        await test.Bus.SendLocal(new Ping("during-pause"));

        Assert.Equal(0, test.Bus.Advanced.Workers.Count);
        Assert.False(test.Received.Task.IsCompleted);

        await test.Source.ResumeAsync(CancellationToken.None);
        Assert.Equal(IngressSourceState.Running, test.Source.CurrentState);

        var message = await test.Received.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("during-pause", message.Label);
    }

    [Fact]
    public async Task TwoShells_WithTheSameOptions_GetDistinctQueueNames()
    {
        var names = new List<(string Input, string Error)>();

        foreach (var shellId in new[] { "shell-a", "shell-b" })
        {
            string? input = null;
            var services = new ServiceCollection().AddLogging();
            services.Configure<RebusOptions>(o =>
            {
                o.QueueNamePrefix = "shared";
                o.InputQueueName = "work";
                o.ErrorQueueName = "errors";
                o.ConfigureTransport = (t, queue) =>
                {
                    input = queue;
                    t.UseInMemoryTransport(new InMemNetwork(), queue);
                };
            });
            TestFeature.Create(shellId).ConfigureServices(services);

            await using var provider = services.BuildServiceProvider();
            _ = provider.GetRequiredService<RebusWorkBus>();

            var options = provider.GetRequiredService<IOptions<RebusOptions>>().Value;
            names.Add((input!, options.ResolveQueueName(options.ErrorQueueName, shellId)));
        }

        Assert.Equal("shared.shell-a.work", names[0].Input);
        Assert.Equal("shared.shell-b.work", names[1].Input);
        Assert.Equal("shared.shell-a.errors", names[0].Error);
        Assert.Equal("shared.shell-b.errors", names[1].Error);
        Assert.NotEqual(names[0].Input, names[1].Input);
        Assert.NotEqual(names[0].Error, names[1].Error);
    }

    [Fact]
    public async Task FailedMessage_IsMovedToThePrefixedErrorQueue_AfterConfiguredAttempts()
    {
        const int attempts = 2;
        const string shellId = "shell-a";
        var network = new InMemNetwork();
        var counter = new AttemptCounter();
        var failed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var services = new ServiceCollection().AddLogging();
        services.AddSingleton(counter);
        services.Configure<RebusOptions>(o =>
        {
            o.QueueNamePrefix = "shared";
            o.InputQueueName = "work";
            o.ErrorQueueName = "errors";
            o.MaxDeliveryAttempts = attempts;
            o.ConfigureTransport = (t, queue) => t.UseInMemoryTransport(network, queue);
        });
        TestFeature.Create(shellId).ConfigureServices(services);
        services.AddRebusHandler<FailingHandler>();

        await using var provider = services.BuildServiceProvider();
        var options = provider.GetRequiredService<IOptions<RebusOptions>>().Value;
        var errorQueue = options.ResolveQueueName(options.ErrorQueueName, shellId);
        var bus = provider.GetRequiredService<IBus>();
        var workBus = provider.GetRequiredService<RebusWorkBus>();
        var handler = new RebusShellLifecycleHandler(workBus, NullLogger<RebusShellLifecycleHandler>.Instance);

        // A second bus consumes the error queue, so arrival there is signalled instead of polled for.
        using var errorQueueActivator = new BuiltinHandlerActivator();
        errorQueueActivator.Handle<Boom>(_ =>
        {
            failed.TrySetResult();
            return Task.CompletedTask;
        });
        using var errorQueueListener = Configure.With(errorQueueActivator)
            .Transport(t => t.UseInMemoryTransport(network, errorQueue))
            .Start();

        try
        {
            await handler.InitializeAsync();
            await bus.SendLocal(new Boom());

            await failed.Task.WaitAsync(TimeSpan.FromSeconds(10));

            Assert.Equal(attempts, counter.Count);
        }
        finally
        {
            await handler.TerminateAsync();
        }
    }

    public record Boom;

    public sealed class FailingHandler(AttemptCounter counter) : IHandleMessages<Boom>
    {
        public Task Handle(Boom message)
        {
            counter.Increment();
            throw new InvalidOperationException("handler failed");
        }
    }

    public sealed class AttemptCounter
    {
        private int _count;
        public int Count => Volatile.Read(ref _count);
        public void Increment() => Interlocked.Increment(ref _count);
    }

    private static InMemoryBus CreateInMemoryBus()
    {
        var received = new TaskCompletionSource<Ping>(TaskCreationOptions.RunContinuationsAsynchronously);
        var network = new InMemNetwork();
        var services = new ServiceCollection().AddLogging();
        services.Configure<RebusOptions>(o => o.ConfigureTransport = (t, queue) => t.UseInMemoryTransport(network, queue));
        TestFeature.Create().ConfigureServices(services);
        services.AddSingleton(received);
        services.AddRebusHandler<PingHandler>();
        return new InMemoryBus(services.BuildServiceProvider(), received);
    }

    private static RebusWorkBus CreateWorkBus(IWorkersApi workers, int numberOfWorkers = 1) =>
        new(FakeBus.Create(workers), TestOptions.Create(numberOfWorkers), NullLogger<RebusWorkBus>.Instance);

    private static RebusWorkBusIngressSource CreateSource(IWorkersApi workers, int numberOfWorkers = 1) =>
        new(CreateWorkBus(workers, numberOfWorkers), NullLogger<RebusWorkBusIngressSource>.Instance);

    private static string Messages(Exception exception)
    {
        var messages = new List<string>();
        for (var current = exception; current != null; current = current.InnerException)
            messages.Add(current.Message);
        return string.Join(" | ", messages);
    }

    public record Ping(string Label);

    public sealed class PingHandler(TaskCompletionSource<Ping> received) : IHandleMessages<Ping>
    {
        public Task Handle(Ping message)
        {
            received.TrySetResult(message);
            return Task.CompletedTask;
        }
    }

    private sealed class InMemoryBus(ServiceProvider provider, TaskCompletionSource<Ping> received) : IAsyncDisposable
    {
        public TaskCompletionSource<Ping> Received { get; } = received;
        public IBus Bus { get; } = provider.GetRequiredService<IBus>();
        public RebusWorkBusIngressSource Source { get; } = provider.GetRequiredService<RebusWorkBusIngressSource>();
        public RebusShellLifecycleHandler Handler { get; } = new(provider.GetRequiredService<RebusWorkBus>(), NullLogger<RebusShellLifecycleHandler>.Instance);

        public async ValueTask DisposeAsync()
        {
            await Handler.TerminateAsync();
            await provider.DisposeAsync();
        }
    }

    private sealed class TestLogger : ILogger<RebusWorkBusIngressSource>
    {
        public List<(LogLevel Level, Exception? Exception, string Message)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => Entries.Add((logLevel, exception, formatter(state, exception)));
    }
}
