using System.Collections.Concurrent;
using Elsa.ServiceBus.Rebus.Extensions;
using Elsa.ServiceBus.Rebus.Options;
using Elsa.ServiceBus.Rebus.Services;
using Elsa.ServiceBus.Rebus.ShellFeatures.IngressSources;
using Elsa.ServiceBus.Rebus.UnitTests.ShellFeatures;
using Microsoft.Extensions.DependencyInjection;
using Rebus.Bus;
using Rebus.Handlers;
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

    public record Slow;

    public sealed class SlowGate
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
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
