using CShells;
using Elsa.ServiceBus.Rebus.Options;
using Elsa.ServiceBus.Rebus.Services;
using Elsa.ServiceBus.Rebus.ShellFeatures;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using Rebus.Bus;
using Rebus.Bus.Advanced;
using Rebus.Config;
using Rebus.Transport.InMem;

namespace Elsa.ServiceBus.Rebus.UnitTests.ShellFeatures;

internal static class TestFeature
{
    public static RebusFeature Create(string shellId = "test") =>
        new(new ShellSettings { Id = shellId });
}

internal static class TestOptions
{
    /// <summary>Uses one in-memory network for both the work bus and the broadcast bus.</summary>
    public static RebusOptions UseInMemory(this RebusOptions options, InMemNetwork network)
    {
        options.ConfigureTransport = (t, queue) => t.UseInMemoryTransport(network, queue);
        options.ConfigureBroadcastTransport = (t, queue) => t.UseInMemoryTransport(network, queue);
        return options;
    }

    // Elsa.ServiceBus.Rebus.Options (the namespace) hides Microsoft.Extensions.Options.Options inside this namespace.
    public static IOptions<RebusOptions> Create(int numberOfWorkers = 1) =>
        Microsoft.Extensions.Options.Options.Create(new RebusOptions { NumberOfWorkers = numberOfWorkers });
}

internal static class TestBroadcast
{
    /// <summary>A broadcast bus on its own in-memory network, with no subscriptions unless the provider registers some.</summary>
    public static RebusBroadcastBus Create(string shellId = "test", IServiceProvider? provider = null, RebusOptions? options = null, ILogger<RebusBroadcastBus>? logger = null) =>
        new(
            shellId,
            provider ?? new ServiceCollection().BuildServiceProvider(),
            Microsoft.Extensions.Options.Options.Create(options ?? new RebusOptions().UseInMemory(new InMemNetwork())),
            logger ?? NullLogger<RebusBroadcastBus>.Instance);
}

internal static class FakeBus
{
    public static IBus Create(IWorkersApi workers)
    {
        var advanced = Substitute.For<IAdvancedApi>();
        advanced.Workers.Returns(workers);
        var bus = Substitute.For<IBus>();
        bus.Advanced.Returns(advanced);
        return bus;
    }
}

/// <summary>Records every requested worker count and returns immediately.</summary>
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

/// <summary>Blocks inside the first call until <see cref="Release"/> is set, like Rebus waiting for an in-flight handler.</summary>
internal sealed class BlockingWorkersApi : IWorkersApi
{
    private int _calls;
    private int _active;
    private bool _completed;

    public int Count { get; private set; }
    public int Calls => Volatile.Read(ref _calls);
    public bool Completed => Volatile.Read(ref _completed);
    public int MaxActive { get; private set; }
    public List<int> Sets { get; } = [];
    public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public void SetNumberOfWorkers(int numberOfWorkers)
    {
        var active = Interlocked.Increment(ref _active);
        MaxActive = Math.Max(MaxActive, active);
        lock (Sets) Sets.Add(numberOfWorkers);
        Interlocked.Increment(ref _calls);
        Entered.TrySetResult();
        Release.Task.GetAwaiter().GetResult();
        Count = numberOfWorkers;
        Interlocked.Decrement(ref _active);
        Volatile.Write(ref _completed, true);
    }
}

internal sealed class ThrowingWorkersApi : IWorkersApi
{
    public int Count => 0;
    public void SetNumberOfWorkers(int numberOfWorkers) => throw new InvalidOperationException("worker stop failed");
}

/// <summary>Records log entries and signals <see cref="Logged"/> after each one.</summary>
internal sealed class RecordingLogger<T> : ILogger<T>
{
    public List<(LogLevel Level, Exception? Exception, string Message)> Entries { get; } = [];
    public TaskCompletionSource Logged { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        Entries.Add((logLevel, exception, formatter(state, exception)));
        Logged.TrySetResult();
    }
}
