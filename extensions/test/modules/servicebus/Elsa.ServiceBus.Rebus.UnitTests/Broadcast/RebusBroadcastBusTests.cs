using System.Collections.Concurrent;
using Elsa.ServiceBus.Rebus.Extensions;
using Elsa.ServiceBus.Rebus.Options;
using Elsa.ServiceBus.Rebus.Services;
using Elsa.ServiceBus.Rebus.ShellFeatures.IngressSources;
using Elsa.ServiceBus.Rebus.UnitTests.ShellFeatures;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Rebus.Bus;
using Rebus.Config;
using Rebus.Handlers;
using Rebus.Subscriptions;
using Rebus.Transport.InMem;

namespace Elsa.ServiceBus.Rebus.UnitTests.Broadcast;

public class RebusBroadcastBusTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task TwoInstancesWithoutAnOverride_ListenOnDifferentBroadcastQueues()
    {
        var queues = new ConcurrentBag<string>();
        var network = new InMemNetwork();
        void RecordQueues(RebusOptions o)
        {
            var inner = o.ConfigureBroadcastTransport!;
            o.ConfigureBroadcastTransport = (t, queue) =>
            {
                queues.Add(queue);
                inner(t, queue);
            };
        }

        await using var first = await BroadcastInstance.StartAsync(network, configureOptions: RecordQueues);
        await using var second = await BroadcastInstance.StartAsync(network, configureOptions: RecordQueues);

        Assert.Equal(2, queues.Distinct().Count());
        Assert.All(queues, queue => Assert.StartsWith("shared.shell-a.broadcast.", queue));
    }

    [Fact]
    public async Task Broadcast_ReachesEveryInstanceOfTheShell()
    {
        var network = new InMemNetwork();
        await using var first = await BroadcastInstance.StartAsync(network, configureServices: Notes.Add);
        await using var second = await BroadcastInstance.StartAsync(network, configureServices: Notes.Add);

        await first.Broadcast.PublishAsync(new Note("hello"));

        Assert.Equal("hello", await first.NextAsync());
        Assert.Equal("hello", await second.NextAsync());
    }

    [Fact]
    public async Task Broadcast_DoesNotReachAnotherShell()
    {
        var network = new InMemNetwork();
        await using var shellA = await BroadcastInstance.StartAsync(network, "shell-a", Notes.Add);
        await using var shellB = await BroadcastInstance.StartAsync(network, "shell-b", Notes.Add);

        await shellA.Broadcast.PublishAsync(new Note("for-a"));
        await shellB.Broadcast.PublishAsync(new Note("for-b"));

        Assert.Equal("for-a", await shellA.NextAsync());
        // A queue is first in, first out and has one worker, so a broadcast of shell A that had leaked into shell B would have
        // been handled before this one.
        Assert.Equal("for-b", await shellB.NextAsync());
    }

    [Fact]
    public async Task Broadcast_ReachesTheSendingInstance()
    {
        await using var instance = await BroadcastInstance.StartAsync(new InMemNetwork(), configureServices: Notes.Add);

        await instance.Broadcast.PublishAsync(new Note("to-self"));

        Assert.Equal("to-self", await instance.NextAsync());
    }

    [Fact]
    public async Task PausingTheWorkBus_LeavesTheBroadcastBusReceiving()
    {
        await using var instance = await BroadcastInstance.StartAsync(new InMemNetwork(), configureServices: Notes.Add);
        var source = instance.Provider.GetRequiredService<RebusWorkBusIngressSource>();

        await source.PauseAsync(CancellationToken.None);
        Assert.Equal(0, instance.Provider.GetRequiredService<IBus>().Advanced.Workers.Count);

        await instance.Broadcast.PublishAsync(new Note("during-pause"));

        Assert.Equal("during-pause", await instance.NextAsync());
    }

    [Fact]
    public void AddRebusBroadcastHandler_RegistersTheHandlerAndTheSubscription()
    {
        var services = new ServiceCollection();

        services.AddRebusBroadcastHandler<Note, NoteHandler>();

        Assert.Contains(services, x => x.ServiceType == typeof(IHandleMessages<Note>) && x.ImplementationType == typeof(NoteHandler));
        var subscription = Assert.Single(services, x => x.ServiceType == typeof(BroadcastSubscription));
        Assert.Equal(typeof(Note), ((BroadcastSubscription)subscription.ImplementationInstance!).MessageType);
    }

    [Fact]
    public async Task PublishAsync_BeforeStart_Throws()
    {
        var bus = TestBroadcast.Create();

        var exception = await Record.ExceptionAsync(() => bus.PublishAsync(new Note("early")));

        Assert.IsType<InvalidOperationException>(exception);
    }

    [Fact]
    public async Task PublishAsync_AfterStop_Throws()
    {
        var bus = TestBroadcast.Create();
        await bus.StartAsync(CancellationToken.None);
        await bus.StopAsync(CancellationToken.None);

        var exception = await Record.ExceptionAsync(() => bus.PublishAsync(new Note("late")));

        Assert.IsType<InvalidOperationException>(exception);
    }

    [Fact]
    public async Task StartAsync_WithoutABroadcastTransport_FailsWithAClearMessage()
    {
        var bus = TestBroadcast.Create(options: new RebusOptions());

        var exception = await Record.ExceptionAsync(() => bus.StartAsync(CancellationToken.None));

        var invalid = Assert.IsType<InvalidOperationException>(exception);
        Assert.Contains(nameof(RebusOptions.ConfigureBroadcastTransport), invalid.Message);
    }

    [Fact]
    public async Task StartAsync_Twice_Throws()
    {
        var bus = TestBroadcast.Create();
        await bus.StartAsync(CancellationToken.None);

        try
        {
            var exception = await Record.ExceptionAsync(() => bus.StartAsync(CancellationToken.None));

            Assert.IsType<InvalidOperationException>(exception);
        }
        finally
        {
            await bus.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task StartAsync_AfterStop_ThrowsObjectDisposedException()
    {
        var bus = TestBroadcast.Create();
        await bus.StopAsync(CancellationToken.None);

        var exception = await Record.ExceptionAsync(() => bus.StartAsync(CancellationToken.None));

        Assert.IsType<ObjectDisposedException>(exception);
    }

    [Fact]
    public async Task StartAsync_WhenAlreadyCancelled_DoesNotStartTheBus()
    {
        var bus = TestBroadcast.Create();
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        var exception = await Record.ExceptionAsync(() => bus.StartAsync(cts.Token));

        Assert.IsAssignableFrom<OperationCanceledException>(exception);
        Assert.IsType<InvalidOperationException>(await Record.ExceptionAsync(() => bus.PublishAsync(new Note("x"))));
    }

    [Fact]
    public async Task StopAsync_CalledTwice_DoesNotThrow()
    {
        var bus = TestBroadcast.Create();
        await bus.StartAsync(CancellationToken.None);
        await bus.StopAsync(CancellationToken.None);

        var exception = await Record.ExceptionAsync(() => bus.StopAsync(CancellationToken.None));

        Assert.Null(exception);
    }

    [Fact]
    public async Task StartAsync_WhenASubscriptionFails_UnsubscribesTheTopicsThatSucceeded_AndRethrows()
    {
        // Arrange: the first topic subscribes, the second fails.
        var network = new InMemNetwork();
        var options = new RebusOptions { QueueNamePrefix = "shared" }.UseInMemory(network);
        options.ConfigureBroadcastTransport = (t, queue) =>
        {
            t.UseInMemoryTransport(network, queue);
            t.OtherService<ISubscriptionStorage>().Decorate(c => new FailOnSecondSubscription(c.Get<ISubscriptionStorage>()));
        };
        var services = new ServiceCollection();
        Notes.Add(services);
        services.AddSingleton(new SlowGate());
        services.AddRebusBroadcastHandler<Slow, SlowHandler>();
        var bus = TestBroadcast.Create("shell-a", services.BuildServiceProvider(), options);

        // Act
        var exception = await Record.ExceptionAsync(() => bus.StartAsync(CancellationToken.None));

        // Assert: the failure surfaces, and no subscription is left behind.
        Assert.NotNull(exception);
        Assert.Contains("subscription failed", exception.ToString());
        Assert.Empty(network.GetSubscribers(options.ResolveBroadcastTopic(typeof(Note), "shell-a")));
    }

    [Fact]
    public async Task StartAsync_WhenCancelledWhileCleaningUpAfterAFailedStart_RethrowsTheFailureWithoutWaiting()
    {
        // Arrange: the second subscription fails and cancels the start token, and unsubscribing is blocked until released.
        var network = new InMemNetwork();
        using var cts = new CancellationTokenSource();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var options = new RebusOptions { QueueNamePrefix = "shared" }.UseInMemory(network);
        options.ConfigureBroadcastTransport = (t, queue) =>
        {
            t.UseInMemoryTransport(network, queue);
            t.OtherService<ISubscriptionStorage>().Decorate(c => new FailOnSecondSubscription(c.Get<ISubscriptionStorage>(), cts.Cancel, release.Task));
        };
        var services = new ServiceCollection();
        Notes.Add(services);
        services.AddSingleton(new SlowGate());
        services.AddRebusBroadcastHandler<Slow, SlowHandler>();
        var bus = TestBroadcast.Create("shell-a", services.BuildServiceProvider(), options);
        var topic = options.ResolveBroadcastTopic(typeof(Note), "shell-a");

        // Act: start returns although cleanup is still blocked.
        var exception = await Record.ExceptionAsync(() => bus.StartAsync(cts.Token).WaitAsync(Timeout));

        // Assert: the caller sees the start failure, and the cleanup finishes once it can.
        Assert.NotNull(exception);
        Assert.Contains("subscription failed", exception.ToString());
        Assert.NotEmpty(network.GetSubscribers(topic));
        release.SetResult();
        await WaitUntilAsync(() => !network.GetSubscribers(topic).Any());
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + Timeout;
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "The condition was not met in time.");
            await Task.Delay(20);
        }
    }

    [Fact]
    public async Task StopAsync_UnsubscribesFromTheBroadcastTopics()
    {
        var network = new InMemNetwork();
        await using var first = await BroadcastInstance.StartAsync(network, configureServices: Notes.Add);
        await using var second = await BroadcastInstance.StartAsync(network, configureServices: Notes.Add);

        var firstOptions = first.Provider.GetRequiredService<IOptions<RebusOptions>>().Value;
        var topic = firstOptions.ResolveBroadcastTopic(typeof(Note), "shell-a");
        var firstQueue = firstOptions.ResolveBroadcastQueueName("shell-a");
        var secondQueue = second.Provider.GetRequiredService<IOptions<RebusOptions>>().Value.ResolveBroadcastQueueName("shell-a");

        Assert.Contains(firstQueue, network.GetSubscribers(topic));
        Assert.Contains(secondQueue, network.GetSubscribers(topic));

        await first.Broadcast.StopAsync(CancellationToken.None);

        Assert.DoesNotContain(firstQueue, network.GetSubscribers(topic));
        Assert.Contains(secondQueue, network.GetSubscribers(topic));

        await second.Broadcast.PublishAsync(new Note("after-stop"));
        Assert.Equal("after-stop", await second.NextAsync());
    }

    [Fact]
    public async Task StopAsync_WhenCancelledWhileAHandlerIsRunning_ReturnsWithoutWaitingForTheHandler()
    {
        var gate = new SlowGate();
        await using var instance = await BroadcastInstance.StartAsync(
            new InMemNetwork(),
            configureServices: services =>
            {
                services.AddSingleton(gate);
                services.AddRebusBroadcastHandler<Slow, SlowHandler>();
            });
        await instance.Broadcast.PublishAsync(new Slow());
        await gate.Entered.Task.WaitAsync(Timeout);

        try
        {
            using var cts = new CancellationTokenSource();
            await cts.CancelAsync();

            var exception = await Record.ExceptionAsync(() => instance.Broadcast.StopAsync(cts.Token).WaitAsync(Timeout));

            Assert.IsAssignableFrom<OperationCanceledException>(exception);
            Assert.IsType<InvalidOperationException>(await Record.ExceptionAsync(() => instance.Broadcast.PublishAsync(new Slow())));
        }
        finally
        {
            gate.Release.TrySetResult();
        }
    }

    [Fact]
    public async Task FailedBroadcast_IsLoggedAndDropped_AfterTheConfiguredAttempts_WithoutUsingTheErrorQueue()
    {
        const int attempts = 2;
        var network = new InMemNetwork();
        var counter = new AttemptCounter();
        var logger = new RecordingLogger<RebusBroadcastBus>();
        var services = new ServiceCollection();
        services.AddSingleton(counter);
        services.AddRebusBroadcastHandler<Explode, ExplodingHandler>();
        using var provider = services.BuildServiceProvider();
        var options = new RebusOptions { QueueNamePrefix = "shared", MaxDeliveryAttempts = attempts }.UseInMemory(network);
        var bus = TestBroadcast.Create("shell-a", provider, options, logger);
        await bus.StartAsync(CancellationToken.None);

        try
        {
            await bus.PublishAsync(new Explode());
            await logger.Logged.Task.WaitAsync(Timeout);

            var entry = Assert.Single(logger.Entries);
            Assert.Equal(LogLevel.Error, entry.Level);
            Assert.Contains("Dropping broadcast", entry.Message);
            Assert.Contains(nameof(Explode), entry.Message);
            Assert.Contains("handler failed", entry.Message);
            Assert.Equal(attempts, counter.Count);
            Assert.Equal(0, network.Count(options.ResolveQueueName(options.ErrorQueueName, "shell-a")));
        }
        finally
        {
            await bus.StopAsync(CancellationToken.None);
        }
    }

    public record Explode;

    public sealed class AttemptCounter
    {
        private int _count;
        public int Count => Volatile.Read(ref _count);
        public void Increment() => Interlocked.Increment(ref _count);
    }

    public sealed class ExplodingHandler(AttemptCounter counter) : IHandleMessages<Explode>
    {
        public Task Handle(Explode message)
        {
            counter.Increment();
            throw new InvalidOperationException("handler failed");
        }
    }

    public record Slow;

    public sealed class SlowGate
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    /// <summary>Registers the first subscription and fails the second, like a broker that goes away halfway through start.</summary>
    private sealed class FailOnSecondSubscription(ISubscriptionStorage inner, Action? onFailure = null, Task? unsubscribeGate = null) : ISubscriptionStorage
    {
        private int _registrations;

        public bool IsCentralized => inner.IsCentralized;

        public Task<IReadOnlyList<string>> GetSubscriberAddresses(string topic) => inner.GetSubscriberAddresses(topic);

        public Task RegisterSubscriber(string topic, string subscriberAddress) =>
            Interlocked.Increment(ref _registrations) == 2
                ? Fail()
                : inner.RegisterSubscriber(topic, subscriberAddress);

        public async Task UnregisterSubscriber(string topic, string subscriberAddress)
        {
            if (unsubscribeGate != null)
                await unsubscribeGate;

            await inner.UnregisterSubscriber(topic, subscriberAddress);
        }

        private Task Fail()
        {
            onFailure?.Invoke();
            throw new InvalidOperationException("subscription failed");
        }
    }

    public sealed class SlowHandler(SlowGate gate) : IHandleMessages<Slow>
    {
        public async Task Handle(Slow message)
        {
            gate.Entered.TrySetResult();
            await gate.Release.Task;
        }
    }
}
