using Elsa.Nats.Models;
using Elsa.Nats.Services;
using Elsa.Nats.Stimuli;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NATS.Client.Core;
using NSubstitute;

namespace Elsa.Nats.UnitTests.Services;

public class NatsSubscriberTests
{
    private readonly List<(string Subject, string? QueueGroup)> _subscriptions = [];
    private readonly INatsConnection _connection;
    private readonly NatsSubscriber _subscriber;

    public NatsSubscriberTests()
    {
        _connection = FakeNatsConnection.Create(_subscriptions);
        _subscriber = new NatsSubscriber(
            connectionName: "Default",
            connection: _connection,
            scopeFactory: Substitute.For<IServiceScopeFactory>(),
            logger: Substitute.For<ILogger<NatsSubscriber>>());
    }

    [Fact]
    public async Task BindTriggerAsync_SubscribesToFirstTokenGroup()
    {
        await _subscriber.BindTriggerAsync(MakeTriggerBinding("t1", ["orders.new"]));

        Assert.Equal(["orders.>"], _subscriber.SubscribedSubjects);
    }

    [Fact]
    public async Task BindTriggerAsync_ExactSingleTokenPattern_SubscribesToThatToken()
    {
        await _subscriber.BindTriggerAsync(MakeTriggerBinding("t1", ["orders"]));

        Assert.Equal(["orders"], _subscriber.SubscribedSubjects);
    }

    [Fact]
    public async Task BindTriggerAsync_SingleTokenAndNestedPatterns_SubscribeToBothDisjointSubjects()
    {
        await _subscriber.BindTriggerAsync(MakeTriggerBinding("t1", ["orders"]));
        await _subscriber.BindTriggerAsync(MakeTriggerBinding("t2", ["orders.new"]));

        Assert.Equal(["orders", "orders.>"], _subscriber.SubscribedSubjects.OrderBy(s => s));
    }

    [Fact]
    public async Task BindTriggerAsync_OverlappingPatterns_ShareOneSubscription()
    {
        await _subscriber.BindTriggerAsync(MakeTriggerBinding("t1", ["orders.new"]));
        await _subscriber.BindTriggerAsync(MakeTriggerBinding("t2", ["orders.>"]));

        Assert.Equal(["orders.>"], _subscriber.SubscribedSubjects);
        Assert.Single(_subscriptions);
    }

    [Fact]
    public async Task BindTriggerAsync_WildcardFirstPattern_UsesCatchAllSubscription()
    {
        await _subscriber.BindTriggerAsync(MakeTriggerBinding("t1", ["*.new"]));
        await _subscriber.BindTriggerAsync(MakeTriggerBinding("t2", ["orders.new"]));

        Assert.Equal([">"], _subscriber.SubscribedSubjects);
    }

    [Fact]
    public async Task BindTriggerAsync_DifferentFirstTokens_SubscribePerToken()
    {
        await _subscriber.BindTriggerAsync(MakeTriggerBinding("t1", ["orders.new"]));
        await _subscriber.BindTriggerAsync(MakeTriggerBinding("t2", ["stock.update"]));

        Assert.Equal(["orders.>", "stock.>"], _subscriber.SubscribedSubjects.OrderBy(s => s));
    }

    [Fact]
    public async Task BindTriggerAsync_WithQueueGroup_JoinsQueueGroup()
    {
        await _subscriber.BindTriggerAsync(MakeTriggerBinding("t1", ["orders.new"], queueGroup: "workers"));

        Assert.Single(_subscriptions);
        Assert.Equal("orders.>", _subscriptions[0].Subject);
        Assert.Equal("workers", _subscriptions[0].QueueGroup);
    }

    [Fact]
    public async Task BindTriggerAsync_SamePatternTwice_DoesNotResubscribe()
    {
        await _subscriber.BindTriggerAsync(MakeTriggerBinding("t1", ["orders.new"]));
        await _subscriber.BindTriggerAsync(MakeTriggerBinding("t2", ["orders.new"]));

        Assert.Single(_subscriptions);
        Assert.Equal(2, _subscriber.TriggerBindings.Count);
    }

    [Fact]
    public async Task UnbindTriggersAsync_RemovesSubscriptionWhenNoBindingsRemain()
    {
        await _subscriber.BindTriggerAsync(MakeTriggerBinding("t1", ["orders.new"]));
        await _subscriber.UnbindTriggersAsync(["t1"]);

        Assert.Empty(_subscriber.SubscribedSubjects);
        Assert.False(_subscriber.TriggerBindings.ContainsKey("t1"));
    }

    [Fact]
    public async Task UnbindTriggersAsync_KeepsSubscriptionWhenOtherBindingsStillUseIt()
    {
        await _subscriber.BindTriggerAsync(MakeTriggerBinding("t1", ["orders.new"]));
        await _subscriber.BindTriggerAsync(MakeTriggerBinding("t2", ["orders.new"]));

        await _subscriber.UnbindTriggersAsync(["t1"]);

        Assert.Equal(["orders.>"], _subscriber.SubscribedSubjects);
        Assert.Single(_subscriptions);
    }

    [Fact]
    public async Task BindBookmarkAsync_SubscribesWhenNoTriggerExists()
    {
        await _subscriber.BindBookmarkAsync(MakeBookmarkBinding("bm1", ["commands.*"]));

        Assert.Equal(["commands.>"], _subscriber.SubscribedSubjects);
        Assert.True(_subscriber.BookmarkBindings.ContainsKey("bm1"));
    }

    [Fact]
    public async Task UnbindBookmarksAsync_RemovesSubscriptionAndBinding()
    {
        await _subscriber.BindBookmarkAsync(MakeBookmarkBinding("bm1", ["events.alert"]));

        await _subscriber.UnbindBookmarksAsync(["bm1"]);

        Assert.Empty(_subscriber.SubscribedSubjects);
        Assert.False(_subscriber.BookmarkBindings.ContainsKey("bm1"));
    }

    // ---------- Helpers ----------

    private static NatsTriggerBinding MakeTriggerBinding(string triggerId, ICollection<string> subjects, string? queueGroup = null) =>
        new(
            Workflow: null!,
            TriggerId: triggerId,
            TriggerActivityId: triggerId + "_act",
            Stimulus: new NatsMessageReceivedStimulus { ConnectionName = "Default", Subjects = subjects, QueueGroup = queueGroup });

    private static NatsBookmarkBinding MakeBookmarkBinding(string bookmarkId, ICollection<string> subjects) =>
        new(
            WorkflowInstanceId: "wf1",
            CorrelationId: null,
            BookmarkId: bookmarkId,
            Stimulus: new NatsMessageReceivedStimulus { ConnectionName = "Default", Subjects = subjects });
}
