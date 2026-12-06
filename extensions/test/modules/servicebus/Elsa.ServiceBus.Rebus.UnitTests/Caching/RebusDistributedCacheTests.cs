using Elsa.Caching;
using Elsa.Caching.Distributed.Contracts;
using Elsa.Caching.Distributed.Rebus.Handlers;
using Elsa.Caching.Distributed.Rebus.Messages;
using Elsa.Caching.Distributed.Rebus.Services;
using Elsa.Caching.Distributed.Rebus.ShellFeatures;
using Elsa.Caching.Distributed.Services;
using Elsa.Caching.ShellFeatures;
using Elsa.ServiceBus.Rebus.ShellFeatures.IngressSources;
using Elsa.ServiceBus.Rebus.UnitTests.Broadcast;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using Rebus.Transport.InMem;

namespace Elsa.ServiceBus.Rebus.UnitTests.Caching;

/// <summary>
/// Mirrors the MassTransit distributed cache: a triggered change token is published to every instance, and each instance
/// triggers its own token. Two instances of a shell share an in-memory network, like two hosts that share a broker. The in-memory
/// transport serializes every message with the real Rebus serializer.
/// </summary>
public class RebusDistributedCacheTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task Feature_DecoratesTheChangeTokenSignaler_AndPublishesThroughRebus()
    {
        await using var instance = await BroadcastInstance.StartAsync(new InMemNetwork(), configureServices: Configure);

        Assert.IsType<DistributedChangeTokenSignaler>(instance.Provider.GetRequiredService<IChangeTokenSignaler>());
        Assert.IsType<RebusChangeTokenSignalPublisher>(instance.Provider.GetRequiredService<IChangeTokenSignalPublisher>());
    }

    [Fact]
    public async Task TriggeredToken_IsTriggeredOnEveryInstance()
    {
        var network = new InMemNetwork();
        await using var first = await BroadcastInstance.StartAsync(network, configureServices: Configure);
        await using var second = await BroadcastInstance.StartAsync(network, configureServices: Configure);
        var changedOnFirst = Watch(first, "key-1");
        var changedOnSecond = Watch(second, "key-1");

        await Trigger(first, "key-1");

        await changedOnFirst.WaitAsync(Timeout);
        await changedOnSecond.WaitAsync(Timeout);
    }

    [Fact]
    public async Task TriggeredToken_ReachesAnInstanceWhoseWorkBusIsPaused()
    {
        var network = new InMemNetwork();
        await using var sender = await BroadcastInstance.StartAsync(network, configureServices: Configure);
        await using var receiver = await BroadcastInstance.StartAsync(network, configureServices: Configure);
        await receiver.Provider.GetRequiredService<RebusWorkBusIngressSource>().PauseAsync(CancellationToken.None);
        var changedOnReceiver = Watch(receiver, "key-1");

        await Trigger(sender, "key-1");

        await changedOnReceiver.WaitAsync(Timeout);
    }

    [Fact]
    public async Task TriggeredToken_ArrivesWithItsKeyUnchanged_ThroughTheRealSerializer()
    {
        const string key = "ü \"quoted\" \\ /1";
        var network = new InMemNetwork();
        await using var first = await BroadcastInstance.StartAsync(network, configureServices: Configure);
        await using var second = await BroadcastInstance.StartAsync(network, configureServices: Configure);
        var changedOnSecond = Watch(second, key);

        await Trigger(first, key);

        await changedOnSecond.WaitAsync(Timeout);
    }

    [Fact]
    public async Task Publishing_BeforeTheBroadcastBusHasStarted_DoesNotThrow_AndSendsNothing()
    {
        var network = new InMemNetwork();
        await using var running = await BroadcastInstance.StartAsync(network, configureServices: Configure);
        var missed = Watch(running, "key-1");
        var probe = Watch(running, "key-2");
        await using var unstarted = BroadcastInstance.Create(network, shellId: "shell-b", configureServices: Configure);

        await unstarted.Provider.GetRequiredService<IChangeTokenSignalPublisher>().PublishAsync("key-1");

        await Trigger(running, "key-2");
        await probe.WaitAsync(Timeout);
        Assert.False(missed.IsCompleted);
    }

    [Fact]
    public async Task Handling_TriggersTheTokenOnTheInvoker()
    {
        var invoker = Substitute.For<IChangeTokenSignalInvoker>();

        await new TriggerChangeTokenSignalHandler(invoker).Handle(new TriggerChangeTokenSignalMessage("key-1"));

        await invoker.Received(1).TriggerTokenAsync("key-1", Arg.Any<CancellationToken>());
    }

    private static void Configure(IServiceCollection services)
    {
        new MemoryCacheFeature().ConfigureServices(services);
        new RebusDistributedCacheFeature().ConfigureServices(services);
    }

    private static Task Watch(BroadcastInstance instance, string key)
    {
        var changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        instance.Provider.GetRequiredService<IChangeTokenSignaler>().GetToken(key).RegisterChangeCallback(_ => changed.TrySetResult(), null);
        return changed.Task;
    }

    private static async Task Trigger(BroadcastInstance instance, string key) =>
        await instance.Provider.GetRequiredService<IChangeTokenSignaler>().TriggerTokenAsync(key);
}
