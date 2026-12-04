namespace Elsa.Dispatch.Spike.Tests.Infrastructure;

public sealed class DistributedDispatchHarness : IAsyncDisposable
{
    private DistributedDispatchHarness(
        ElsaNode a,
        ElsaNode b,
        DispatchProbe probe,
        ErrorQueueListener errorQueue,
        NodeAdapterSettings template,
        ConfigureDispatchAdapter configureAdapter)
    {
        A = a;
        B = b;
        Probe = probe;
        ErrorQueue = errorQueue;
        Settings = template;
        _configureAdapter = configureAdapter;
    }

    public ElsaNode A { get; private set; }
    public ElsaNode B { get; private set; }
    public DispatchProbe Probe { get; }
    public ErrorQueueListener ErrorQueue { get; }
    public NodeAdapterSettings Settings { get; }
    public int RetryCount => Settings.RetryCount;

    private readonly ConfigureDispatchAdapter _configureAdapter;

    public static async Task<DistributedDispatchHarness> StartAsync(RabbitMqFixture rabbit, ConfigureDispatchAdapter configureAdapter, int retryCount = 2)
    {
        var prefix = $"elsa-spike-{Guid.NewGuid():N}";
        var template = new NodeAdapterSettings(rabbit.ConnectionString, "template", prefix, $"{prefix}-error", retryCount);
        var probe = new DispatchProbe();
        var errorQueue = await ErrorQueueListener.StartAsync(rabbit.ConnectionString, template.ErrorQueueName, probe);

        var a = await ElsaNode.StartAsync(template with { NodeId = "a" }, probe, configureAdapter);
        var b = await ElsaNode.StartAsync(template with { NodeId = "b" }, probe, configureAdapter);

        return new DistributedDispatchHarness(a, b, probe, errorQueue, template, configureAdapter);
    }

    public ElsaNode Other(string nodeId) => nodeId == A.NodeId ? B : A;

    public async Task<ElsaNode> ReplaceAsync(ElsaNode node, string newNodeId)
    {
        await node.DisposeAsync();
        var replacement = await ElsaNode.StartAsync(Settings with { NodeId = newNodeId }, Probe, _configureAdapter);
        if (ReferenceEquals(node, A))
            A = replacement;
        else
            B = replacement;
        return replacement;
    }

    public async ValueTask DisposeAsync()
    {
        await A.DisposeAsync();
        await B.DisposeAsync();
        await ErrorQueue.DisposeAsync();
    }
}
