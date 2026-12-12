using Elsa.ServiceBus.Rebus.Options;
using Elsa.ServiceBus.Rebus.UnitTests.ShellFeatures;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Rebus.Transport.InMem;

namespace Elsa.ServiceBus.Rebus.UnitTests.Broadcast;

public class RebusBroadcastOptionsTests
{
    [Fact]
    public void InstanceId_WithoutOverride_IsDifferentForEveryOptionsInstance()
    {
        var first = new RebusOptions();
        var second = new RebusOptions();

        Assert.NotEqual(first.InstanceId, second.InstanceId);
        Assert.NotEqual(first.ResolveBroadcastQueueName("shell-a"), second.ResolveBroadcastQueueName("shell-a"));
    }

    [Fact]
    public void InstanceId_WithoutOverride_IsAGuid()
    {
        Assert.True(Guid.TryParseExact(new RebusOptions().InstanceId, "N", out _));
    }

    [Fact]
    public void InstanceId_WithoutOverride_IsStableForTheLifetimeOfTheOptions()
    {
        var options = new RebusOptions();

        Assert.Equal(options.ResolveBroadcastQueueName("shell-a"), options.ResolveBroadcastQueueName("shell-a"));
    }

    [Fact]
    public void ResolveBroadcastQueueName_CombinesPrefixShellAndInstanceId()
    {
        var options = new RebusOptions { QueueNamePrefix = "shared", InstanceId = "node-1" };

        Assert.Equal("shared.shell-a.broadcast.node-1", options.ResolveBroadcastQueueName("shell-a"));
    }

    [Fact]
    public void ResolveBroadcastQueueName_WithoutPrefix_StartsWithTheShellId()
    {
        var options = new RebusOptions { InstanceId = "node-1" };

        Assert.Equal("shell-a.broadcast.node-1", options.ResolveBroadcastQueueName("shell-a"));
    }

    [Fact]
    public void ResolveBroadcastQueueName_UsesTheConfiguredBroadcastName()
    {
        var options = new RebusOptions { InstanceId = "node-1", BroadcastQueueName = "fanout" };

        Assert.Equal("shell-a.fanout.node-1", options.ResolveBroadcastQueueName("shell-a"));
    }

    [Fact]
    public void ResolveBroadcastQueueName_DiffersPerShell()
    {
        var options = new RebusOptions { InstanceId = "node-1" };

        Assert.NotEqual(options.ResolveBroadcastQueueName("shell-a"), options.ResolveBroadcastQueueName("shell-b"));
    }

    [Fact]
    public void ResolveBroadcastTopic_IsTheSameForEveryInstanceAndDiffersPerShell()
    {
        var first = new RebusOptions { QueueNamePrefix = "shared" };
        var second = new RebusOptions { QueueNamePrefix = "shared" };

        Assert.Equal(first.ResolveBroadcastTopic(typeof(Ping), "shell-a"), second.ResolveBroadcastTopic(typeof(Ping), "shell-a"));
        Assert.NotEqual(first.ResolveBroadcastTopic(typeof(Ping), "shell-a"), first.ResolveBroadcastTopic(typeof(Ping), "shell-b"));
        Assert.StartsWith("shared.shell-a.", first.ResolveBroadcastTopic(typeof(Ping), "shell-a"));
    }

    [Fact]
    public void ResolveBroadcastTopic_DiffersPerMessageType()
    {
        var options = new RebusOptions();

        Assert.NotEqual(options.ResolveBroadcastTopic(typeof(Ping), "shell-a"), options.ResolveBroadcastTopic(typeof(Pong), "shell-a"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public void ResolveBroadcastQueueName_WithBlankInstanceId_Throws(string instanceId)
    {
        var options = new RebusOptions { InstanceId = instanceId };

        Assert.ThrowsAny<ArgumentException>(() => options.ResolveBroadcastQueueName("shell-a"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public void Feature_RejectsABlankInstanceId(string instanceId)
    {
        var services = new ServiceCollection().AddLogging();
        services.Configure<RebusOptions>(o => o.InstanceId = instanceId);
        TestFeature.Create().ConfigureServices(services);
        using var provider = services.BuildServiceProvider();

        var exception = Assert.Throws<OptionsValidationException>(() => provider.GetRequiredService<IOptions<RebusOptions>>().Value);

        Assert.Contains(nameof(RebusOptions.InstanceId), exception.Message);
    }

    [Fact]
    public void Feature_GivesEveryProviderItsOwnInstanceId()
    {
        var ids = new List<string>();

        for (var i = 0; i < 2; i++)
        {
            var services = new ServiceCollection().AddLogging();
            services.Configure<RebusOptions>(o => o.UseInMemory(new InMemNetwork()));
            TestFeature.Create().ConfigureServices(services);
            using var provider = services.BuildServiceProvider();
            ids.Add(provider.GetRequiredService<IOptions<RebusOptions>>().Value.InstanceId);
        }

        Assert.NotEqual(ids[0], ids[1]);
    }

    private record Ping;

    private record Pong;
}
