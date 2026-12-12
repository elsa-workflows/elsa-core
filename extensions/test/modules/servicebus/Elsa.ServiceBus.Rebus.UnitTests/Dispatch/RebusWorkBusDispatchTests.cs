using Elsa.ServiceBus.Rebus.Options;
using Elsa.ServiceBus.Rebus.Services;
using Elsa.ServiceBus.Rebus.ShellFeatures.IngressSources;
using Elsa.ServiceBus.Rebus.UnitTests.Broadcast;
using Elsa.Workflows.Runtime;
using Elsa.Workflows.Runtime.Requests;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Rebus.Transport.InMem;

namespace Elsa.ServiceBus.Rebus.UnitTests.Dispatch;

/// <summary>
/// Two instances of a shell share an in-memory network, like two hosts that share a broker: a dispatched workflow goes to the
/// competing work queue, so exactly one of them runs it, also when the sending instance is paused.
/// </summary>
public class RebusWorkBusDispatchTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task DispatchedInstance_IsRunByExactlyOneInstance_AndNothingGoesToTheErrorQueue()
    {
        var network = new InMemNetwork();
        var cluster = new DispatchCluster();
        await using var first = await BroadcastInstance.StartAsync(network, configureServices: cluster.Configure);
        await using var second = await BroadcastInstance.StartAsync(network, configureServices: cluster.Configure);

        await Dispatch(first, "instance-1");
        await Dispatch(second, "instance-2");

        await cluster.Ran("instance-1").Task.WaitAsync(Timeout);
        await cluster.Ran("instance-2").Task.WaitAsync(Timeout);
        var options = first.Provider.GetRequiredService<IOptions<RebusOptions>>().Value;
        Assert.Equal(1, cluster.Runs("instance-1"));
        Assert.Equal(1, cluster.Runs("instance-2"));
        Assert.Equal(0, network.Count(options.ResolveQueueName(options.ErrorQueueName, "shell-a")));
        Assert.Equal(0, network.Count(options.ResolveQueueName(options.InputQueueName, "shell-a")));
    }

    [Fact]
    public async Task DispatchedInstance_IsRunByAnotherInstance_WhileTheSendingInstanceIsPaused()
    {
        var network = new InMemNetwork();
        var cluster = new DispatchCluster();
        await using var sender = await BroadcastInstance.StartAsync(network, configureServices: cluster.Configure);
        await using var other = await BroadcastInstance.StartAsync(network, configureServices: cluster.Configure);
        await sender.Provider.GetRequiredService<RebusWorkBusIngressSource>().PauseAsync(CancellationToken.None);

        await Dispatch(sender, "instance-1");

        await cluster.Ran("instance-1").Task.WaitAsync(Timeout);
        Assert.Equal(1, cluster.Runs("instance-1"));
    }

    internal static async Task Dispatch(BroadcastInstance instance, string workflowInstanceId)
    {
        await using var scope = instance.Provider.CreateAsyncScope();
        var dispatcher = scope.ServiceProvider.GetRequiredKeyedService<IWorkflowDispatcher>(WorkflowDispatcherServiceKeys.Inner);
        Assert.IsType<RebusWorkflowDispatcher>(dispatcher);
        var response = await dispatcher.DispatchAsync(new DispatchWorkflowInstanceRequest(workflowInstanceId) { BookmarkId = "bookmark-1" }, options: null);
        Assert.True(response.Succeeded);
    }
}
