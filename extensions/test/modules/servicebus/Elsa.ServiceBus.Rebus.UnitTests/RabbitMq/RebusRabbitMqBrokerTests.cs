using Elsa.Extensions;
using Elsa.ServiceBus.Rebus.Options;
using Elsa.ServiceBus.Rebus.RabbitMq.Options;
using Elsa.ServiceBus.Rebus.Services;
using Elsa.ServiceBus.Rebus.ShellFeatures.IngressSources;
using Elsa.ServiceBus.Rebus.UnitTests.Broadcast;
using Elsa.ServiceBus.Rebus.UnitTests.Dispatch;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;
using RabbitMQ.Client.Exceptions;
using Rebus.Activation;
using Rebus.Bus;
using Rebus.Config;
using Testcontainers.RabbitMq;

namespace Elsa.ServiceBus.Rebus.UnitTests.RabbitMq;

/// <summary>
/// Runs the transport configuration against a real RabbitMQ broker started by Testcontainers, like the other container-backed
/// tests in this repository.
/// </summary>
public sealed class RebusRabbitMqBrokerTests : IAsyncLifetime
{
    private readonly RabbitMqContainer _container = new RabbitMqBuilder().WithImage("rabbitmq:4.1-management").Build();

    public Task InitializeAsync() => _container.StartAsync();

    public Task DisposeAsync() => _container.DisposeAsync().AsTask();

    [Fact]
    public async Task Bus_DeclaresTheInputQueueUnderTheGivenName()
    {
        const string queue = "shared.shell-a.work";

        using var bus = StartBus(queue, maxDeliveryAttempts: 5);

        await AssertQueueExistsAsync(queue);
    }

    [Fact]
    public async Task Redeclaring_TheQueueWithAChangedMaxDeliveryAttempts_DoesNotFailTheBusStart()
    {
        const string queue = "shared.shell-a.redeclared";
        StartBus(queue, maxDeliveryAttempts: 3).Dispose();

        // The broker rejects a declaration whose queue arguments differ from the existing queue, and Rebus keeps retrying a
        // failed declaration for a minute before Start throws. The delivery limit therefore must not be a queue argument.
        var exception = Record.Exception(() => StartBus(queue, maxDeliveryAttempts: 5).Dispose());

        Assert.Null(exception);
        await AssertQueueExistsAsync(queue);
    }

    [Fact]
    public async Task TwoInstances_GetDistinctBroadcastQueuesThatOnlyTheirOwnConnectionCanUse()
    {
        await using var first = await StartInstanceAsync();
        await using var second = await StartInstanceAsync();

        var firstQueue = BroadcastQueue(first);
        var secondQueue = BroadcastQueue(second);

        Assert.NotEqual(firstQueue, secondQueue);
        // Passive declaration from another connection is refused with RESOURCE_LOCKED (405) for an exclusive queue that
        // exists, and with NOT_FOUND (404) for one that does not.
        Assert.Equal(405, await PassiveDeclareReplyCodeAsync(firstQueue));
        Assert.Equal(405, await PassiveDeclareReplyCodeAsync(secondQueue));
    }

    [Fact]
    public async Task BroadcastQueue_IsRemovedWhenTheInstanceStops()
    {
        var instance = await StartInstanceAsync();
        var queue = BroadcastQueue(instance);
        Assert.Equal(405, await PassiveDeclareReplyCodeAsync(queue));

        await instance.DisposeAsync();

        // The broker removes the queue when it sees the connection close, which is not signalled to the client.
        var replyCode = await PassiveDeclareReplyCodeAsync(queue);
        for (var attempt = 0; attempt < 100 && replyCode != 404; attempt++)
        {
            await Task.Delay(100);
            replyCode = await PassiveDeclareReplyCodeAsync(queue);
        }

        Assert.Equal(404, replyCode);
    }

    [Fact]
    public async Task Broadcast_ReachesEveryInstance()
    {
        await using var first = await StartInstanceAsync();
        await using var second = await StartInstanceAsync();

        await first.Broadcast.PublishAsync(new Note("hello"));

        Assert.Equal("hello", await first.NextAsync());
        Assert.Equal("hello", await second.NextAsync());
    }

    [Fact]
    public async Task PausingTheWorkBus_LeavesTheBroadcastBusReceiving()
    {
        await using var first = await StartInstanceAsync();
        await using var second = await StartInstanceAsync();

        await first.Provider.GetRequiredService<RebusWorkBusIngressSource>().PauseAsync(CancellationToken.None);
        await first.Broadcast.PublishAsync(new Note("during-pause"));

        Assert.Equal("during-pause", await first.NextAsync());
        Assert.Equal("during-pause", await second.NextAsync());
    }

    [Fact]
    public async Task Broadcast_DoesNotReachAnotherShell()
    {
        await using var shellA = await StartInstanceAsync("shell-a");
        await using var shellB = await StartInstanceAsync("shell-b");

        await shellA.Broadcast.PublishAsync(new Note("for-a"));
        await shellB.Broadcast.PublishAsync(new Note("for-b"));

        Assert.Equal("for-a", await shellA.NextAsync());
        // The broadcast queue is first in, first out with one worker, so a leaked broadcast of shell A would come first.
        Assert.Equal("for-b", await shellB.NextAsync());
    }

    [Fact]
    public async Task DispatchedWorkflows_RunOnceEachThroughTheSharedWorkQueue()
    {
        var cluster = new DispatchCluster();
        await using var first = await BroadcastInstance.StartAsync(null, "shell-a", cluster.Configure, o => o.UseRabbitMq(_container.GetConnectionString()));
        await using var second = await BroadcastInstance.StartAsync(null, "shell-a", cluster.Configure, o => o.UseRabbitMq(_container.GetConnectionString()));

        await RebusWorkBusDispatchTests.Dispatch(first, "instance-1");
        await RebusWorkBusDispatchTests.Dispatch(second, "instance-2");

        await cluster.Ran("instance-1").Task.WaitAsync(TimeSpan.FromSeconds(30));
        await cluster.Ran("instance-2").Task.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(1, cluster.Runs("instance-1"));
        Assert.Equal(1, cluster.Runs("instance-2"));
    }

    [Fact]
    public async Task PausedWorkBus_HoldsNoMoreThanItsPrefetchWindow_AndTheRestIsHandledByAnotherInstance()
    {
        const int total = 20;
        var runningCluster = new DispatchCluster();
        var pausedCluster = new DispatchCluster();
        await using var running = await StartDispatchInstanceAsync(runningCluster);
        var paused = await StartDispatchInstanceAsync(pausedCluster);
        var prefetch = MaxParallelism(paused);
        try
        {
            await WarmUpAsync(running, pausedCluster);
            await paused.Provider.GetRequiredService<RebusWorkBusIngressSource>().PauseAsync(CancellationToken.None);

            await DispatchAsync(running, total);

            // The paused instance keeps its consumer, so the broker may still send it up to its prefetch window. Everything else is
            // handled by the running instance, and nothing the paused instance holds is handled yet.
            await WaitUntilAsync(() => Handled(total, runningCluster, pausedCluster) >= total - prefetch);
            await Task.Delay(TimeSpan.FromSeconds(2));
            Assert.InRange(Handled(total, runningCluster, pausedCluster), total - prefetch, total - 1);
        }
        finally
        {
            // Disposing the paused instance closes its consumer, so the broker redelivers what it held.
            await paused.DisposeAsync();
        }

        await WaitUntilAsync(() => Handled(total, runningCluster, pausedCluster) >= total);
        AssertEachRanOnce(total, runningCluster, pausedCluster);
    }

    [Fact]
    public async Task PausedWorkBus_HandlesWhatItHeldOnceReceivingResumes()
    {
        const int total = 20;
        var cluster = new DispatchCluster();
        await using var instance = await StartDispatchInstanceAsync(cluster);
        await WarmUpAsync(instance, cluster);
        var source = instance.Provider.GetRequiredService<RebusWorkBusIngressSource>();
        await source.PauseAsync(CancellationToken.None);

        await DispatchAsync(instance, total);

        // The only instance is paused, so nothing is handled while it holds its window and the rest waits in the queue.
        await Task.Delay(TimeSpan.FromSeconds(2));
        Assert.Equal(0, Handled(total, cluster));

        await source.ResumeAsync(CancellationToken.None);

        await WaitUntilAsync(() => Handled(total, cluster) >= total);
        AssertEachRanOnce(total, cluster);
    }

    private Task<BroadcastInstance> StartDispatchInstanceAsync(DispatchCluster cluster) =>
        BroadcastInstance.StartAsync(null, "shell-a", cluster.Configure, o => o.UseRabbitMq(_container.GetConnectionString()));

    private static int MaxParallelism(BroadcastInstance instance) => instance.Provider.GetRequiredService<IOptions<RebusOptions>>().Value.MaxParallelism;

    private static async Task DispatchAsync(BroadcastInstance instance, int count)
    {
        for (var i = 0; i < count; i++)
            await RebusWorkBusDispatchTests.Dispatch(instance, $"instance-{i}");
    }

    /// <summary>
    /// Sends warm-up messages until <paramref name="cluster"/> has handled one. Rebus subscribes to the queue when a worker first
    /// receives, so an instance that is paused before that holds nothing; a drained instance has always been running.
    /// </summary>
    private static async Task WarmUpAsync(BroadcastInstance sender, DispatchCluster cluster)
    {
        for (var i = 0; cluster.TotalRuns == 0; i++)
        {
            await RebusWorkBusDispatchTests.Dispatch(sender, $"warm-up-{i}");
            await Task.Delay(100);
            if (i > 200)
                throw new TimeoutException("The instance did not start receiving.");
        }
    }

    private static int Handled(int total, params DispatchCluster[] clusters) =>
        Enumerable.Range(0, total).Count(i => clusters.Sum(c => c.Runs($"instance-{i}")) > 0);

    private static void AssertEachRanOnce(int total, params DispatchCluster[] clusters)
    {
        for (var i = 0; i < total; i++)
            Assert.Equal(1, clusters.Sum(c => c.Runs($"instance-{i}")));
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(60);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
                throw new TimeoutException("The expected number of workflow runs was not reached.");

            await Task.Delay(100);
        }
    }

    private Task<BroadcastInstance> StartInstanceAsync(string shellId = "shell-a") =>
        BroadcastInstance.StartAsync(null, shellId, Notes.Add, o => o.UseRabbitMq(_container.GetConnectionString()));

    private static string BroadcastQueue(BroadcastInstance instance) =>
        instance.Provider.GetRequiredService<IOptions<RebusOptions>>().Value.ResolveBroadcastQueueName("shell-a");

    private async Task<int> PassiveDeclareReplyCodeAsync(string queue)
    {
        var factory = new ConnectionFactory { Uri = new Uri(_container.GetConnectionString()) };
        await using var connection = await factory.CreateConnectionAsync();
        await using var channel = await connection.CreateChannelAsync();

        try
        {
            await channel.QueueDeclarePassiveAsync(queue);
            return 200;
        }
        catch (OperationInterruptedException exception)
        {
            return exception.ShutdownReason!.ReplyCode;
        }
    }

    private IBus StartBus(string queue, int maxDeliveryAttempts)
    {
        var rebusOptions = new RebusOptions { MaxDeliveryAttempts = maxDeliveryAttempts }
            .UseRabbitMq(new RebusRabbitMqOptions { ConnectionString = _container.GetConnectionString() });
        var activator = new BuiltinHandlerActivator();

        return Configure.With(activator)
            .Transport(t => rebusOptions.ConfigureTransport!(t, queue))
            .Start();
    }

    private async Task AssertQueueExistsAsync(string queue)
    {
        var factory = new ConnectionFactory { Uri = new Uri(_container.GetConnectionString()) };
        await using var connection = await factory.CreateConnectionAsync();
        await using var channel = await connection.CreateChannelAsync();

        var declared = await channel.QueueDeclarePassiveAsync(queue);

        Assert.Equal(queue, declared.QueueName);
    }
}
