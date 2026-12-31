using Elsa.Common.Multitenancy;
using Elsa.Mqtt.Models;
using Elsa.Mqtt.Options;
using Elsa.Mqtt.Services;
using Elsa.Mqtt.Stimuli;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using MQTTnet;
using NSubstitute;

namespace Elsa.Mqtt.UnitTests.Services;

public class MqttSubscriberTests
{
    private readonly IMqttClient _mqttClient = Substitute.For<IMqttClient>();
    private readonly IServiceScopeFactory _scopeFactory = Substitute.For<IServiceScopeFactory>();
    private readonly ILogger<MqttSubscriber> _logger = Substitute.For<ILogger<MqttSubscriber>>();
    private readonly MqttSubscriber _subscriber;

    public MqttSubscriberTests()
    {
        _mqttClient.SubscribeAsync(Arg.Any<MqttClientSubscribeOptions>(), Arg.Any<CancellationToken>())
            .Returns(call => Task.FromResult(CreateSubscribeResult(call.Arg<MqttClientSubscribeOptions>(), _ => MqttClientSubscribeResultCode.GrantedQoS1)));

        _subscriber = new MqttSubscriber(
            connectionName: "Default",
            mqttClient: _mqttClient,
            scopeFactory: _scopeFactory,
            logger: _logger,
            maxReconnectAttempts: 10,
            reconnectBaseDelay: TimeSpan.FromMilliseconds(100));
    }

    // ---------- BindTriggerAsync ----------

    [Fact]
    public async Task BindTriggerAsync_SubscribesToTopicOnBroker()
    {
        var binding = MakeTriggerBinding("t1", ["sensors/temp"]);

        await _subscriber.BindTriggerAsync(binding);

        await _mqttClient.Received(1).SubscribeAsync(
            Arg.Is<MqttClientSubscribeOptions>(o => o.TopicFilters.Any(f => f.Topic == "sensors/temp")),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task BindTriggerAsync_DoesNotResubscribeAlreadySubscribedTopic()
    {
        // Same topic in two different trigger bindings.
        await _subscriber.BindTriggerAsync(MakeTriggerBinding("t1", ["sensors/temp"]));
        await _subscriber.BindTriggerAsync(MakeTriggerBinding("t2", ["sensors/temp"]));

        // SubscribeAsync must only be called once for the shared topic.
        await _mqttClient.Received(1).SubscribeAsync(Arg.Any<MqttClientSubscribeOptions>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task BindTriggerAsync_SubscribesEachNewTopic()
    {
        await _subscriber.BindTriggerAsync(MakeTriggerBinding("t1", ["sensors/temp"]));
        await _subscriber.BindTriggerAsync(MakeTriggerBinding("t2", ["sensors/humidity"]));

        await _mqttClient.Received(2).SubscribeAsync(Arg.Any<MqttClientSubscribeOptions>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task BindTriggerAsync_StoresTriggerBinding()
    {
        var binding = MakeTriggerBinding("t1", ["sensors/temp"]);

        await _subscriber.BindTriggerAsync(binding);

        Assert.True(_subscriber.TriggerBindings.ContainsKey("t1"));
    }

    // ---------- UnbindTriggersAsync ----------

    [Fact]
    public async Task UnbindTriggersAsync_UnsubscribesTopicNoLongerNeeded()
    {
        await _subscriber.BindTriggerAsync(MakeTriggerBinding("t1", ["sensors/temp"]));

        await _subscriber.UnbindTriggersAsync(["t1"]);

        await _mqttClient.Received(1).UnsubscribeAsync(
            Arg.Is<MqttClientUnsubscribeOptions>(o => o.TopicFilters.Contains("sensors/temp")),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task UnbindTriggersAsync_KeepsTopicSubscribedWhenOtherBindingsStillUseIt()
    {
        await _subscriber.BindTriggerAsync(MakeTriggerBinding("t1", ["sensors/temp"]));
        await _subscriber.BindTriggerAsync(MakeTriggerBinding("t2", ["sensors/temp"]));

        await _subscriber.UnbindTriggersAsync(["t1"]);

        await _mqttClient.DidNotReceive().UnsubscribeAsync(Arg.Any<MqttClientUnsubscribeOptions>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task UnbindTriggersAsync_RemovesTriggerBinding()
    {
        await _subscriber.BindTriggerAsync(MakeTriggerBinding("t1", ["sensors/temp"]));

        await _subscriber.UnbindTriggersAsync(["t1"]);

        Assert.False(_subscriber.TriggerBindings.ContainsKey("t1"));
    }

    [Fact]
    public async Task UnbindTriggersAsync_WhenUnsubscribeFails_Propagates()
    {
        await _subscriber.BindTriggerAsync(MakeTriggerBinding("t1", ["sensors/temp"]));
        _mqttClient.UnsubscribeAsync(Arg.Any<MqttClientUnsubscribeOptions>(), Arg.Any<CancellationToken>())
            .Returns<MqttClientUnsubscribeResult>(_ => throw new InvalidOperationException("broker down"));

        await Assert.ThrowsAsync<InvalidOperationException>(() => _subscriber.UnbindTriggersAsync(["t1"]));
        Assert.False(_subscriber.TriggerBindings.ContainsKey("t1"));
    }

    [Fact]
    public async Task Reconnect_ResubscribesRemainingTopicsAfterFailedUnsubscribe()
    {
        await _subscriber.BindTriggerAsync(MakeTriggerBinding("t1", ["sensors/temp"]));
        await _subscriber.BindTriggerAsync(MakeTriggerBinding("t2", ["sensors/humidity"]));
        _mqttClient.UnsubscribeAsync(Arg.Any<MqttClientUnsubscribeOptions>(), Arg.Any<CancellationToken>())
            .Returns<MqttClientUnsubscribeResult>(_ => throw new InvalidOperationException("broker down"));

        await Assert.ThrowsAsync<InvalidOperationException>(() => _subscriber.UnbindTriggersAsync(["t1"]));

        _mqttClient.ClearReceivedCalls();
        _mqttClient.UnsubscribeAsync(Arg.Any<MqttClientUnsubscribeOptions>(), Arg.Any<CancellationToken>())
            .Returns((MqttClientUnsubscribeResult)null!);
        _mqttClient.SubscribeAsync(Arg.Any<MqttClientSubscribeOptions>(), Arg.Any<CancellationToken>())
            .Returns((MqttClientSubscribeResult)null!);

        var method = typeof(MqttSubscriber).GetMethod("UpdateTopicSubscriptionsAsync", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        await (Task)method.Invoke(_subscriber, [true])!;

        await _mqttClient.Received().SubscribeAsync(
            Arg.Is<MqttClientSubscribeOptions>(options =>
                options.TopicFilters.Any(filter => filter.Topic == "sensors/humidity")
                && options.TopicFilters.All(filter => filter.Topic != "sensors/temp")),
            Arg.Any<CancellationToken>());
        await _mqttClient.DidNotReceive().UnsubscribeAsync(Arg.Any<MqttClientUnsubscribeOptions>(), Arg.Any<CancellationToken>());
    }

    // ---------- BindBookmarkAsync ----------

    [Fact]
    public async Task BindBookmarkAsync_SubscribesToTopicWhenNoTriggerExists()
    {
        var binding = MakeBookmarkBinding("bm1", ["commands/+"]);

        await _subscriber.BindBookmarkAsync(binding);

        await _mqttClient.Received(1).SubscribeAsync(
            Arg.Is<MqttClientSubscribeOptions>(o => o.TopicFilters.Any(f => f.Topic == "commands/+")),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task BindBookmarkAsync_DoesNotResubscribeTopicAlreadyCoveredByTrigger()
    {
        await _subscriber.BindTriggerAsync(MakeTriggerBinding("t1", ["sensors/temp"]));

        await _subscriber.BindBookmarkAsync(MakeBookmarkBinding("bm1", ["sensors/temp"]));

        // Only one SubscribeAsync call (from the trigger), not a second for the bookmark.
        await _mqttClient.Received(1).SubscribeAsync(Arg.Any<MqttClientSubscribeOptions>(), Arg.Any<CancellationToken>());
    }

    // ---------- UnbindBookmarksAsync ----------

    [Fact]
    public async Task UnbindBookmarksAsync_UnsubscribesTopicNoLongerNeeded()
    {
        await _subscriber.BindBookmarkAsync(MakeBookmarkBinding("bm1", ["events/alert"]));

        await _subscriber.UnbindBookmarksAsync(["bm1"]);

        await _mqttClient.Received(1).UnsubscribeAsync(
            Arg.Is<MqttClientUnsubscribeOptions>(o => o.TopicFilters.Contains("events/alert")),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task UnbindBookmarksAsync_RemovesBookmarkBinding()
    {
        await _subscriber.BindBookmarkAsync(MakeBookmarkBinding("bm1", ["events/alert"]));

        await _subscriber.UnbindBookmarksAsync(["bm1"]);

        Assert.False(_subscriber.BookmarkBindings.ContainsKey("bm1"));
    }

    [Fact]
    public async Task UnbindBookmarksAsync_KeepsTopicSubscribedWhenTriggerStillUsesIt()
    {
        await _subscriber.BindTriggerAsync(MakeTriggerBinding("t1", ["shared/topic"]));
        await _subscriber.BindBookmarkAsync(MakeBookmarkBinding("bm1", ["shared/topic"]));

        await _subscriber.UnbindBookmarksAsync(["bm1"]);

        await _mqttClient.DidNotReceive().UnsubscribeAsync(Arg.Any<MqttClientUnsubscribeOptions>(), Arg.Any<CancellationToken>());
    }

    // ---------- Reconnect ----------

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Reconnect_RestoresEachSubscriptionOnce(bool reconnectThroughFactory)
    {
        using var connection = new ReconnectableConnection(reconnectThroughFactory);
        await connection.Subscriber.BindTriggerAsync(MakeTriggerBinding("t1", ["sensors/temp"]));
        await connection.Subscriber.BindBookmarkAsync(MakeBookmarkBinding("bm1", ["commands/+"]));
        connection.SubscribeCalls.Clear();

        await connection.DropAsync();

        Assert.True(connection.IsConnected);
        var topics = Assert.Single(connection.SubscribeCalls);
        Assert.Equal(["commands/+", "sensors/temp"], topics.Order());
    }

    [Fact]
    public async Task Reconnect_RetriesSubscriptions_WhenRestoringFailsAfterPublishReconnected()
    {
        var allowSubscriberReconnect = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var connection = new ReconnectableConnection(
            reconnectThroughFactory: true,
            beforeSubscriberReconnectAsync: () => allowSubscriberReconnect.Task);
        await connection.Subscriber.BindTriggerAsync(MakeTriggerBinding("t1", ["sensors/temp"]));
        connection.SubscribeCalls.Clear();
        connection.FailNextSubscribe = true;

        // Gate the subscriber's reconnect callback until the publish reconnect finishes, so the publish owns the reconnect deterministically.
        var reconnectLoop = connection.DropAsync();
        await connection.Factory.CreateClientAsync("Default");
        allowSubscriberReconnect.SetResult();
        await reconnectLoop;

        Assert.Equal(1, connection.ConnectCount);
        Assert.Equal(2, connection.SubscribeCalls.Count);
        Assert.All(connection.SubscribeCalls, topics => Assert.Equal(["sensors/temp"], topics));
    }

    [Fact]
    public async Task Reconnect_SchedulesSubscriptionRecovery_WhenPublishReconnectsAfterDisconnectLoopExhausted()
    {
        var secondSubscribeCompleted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var connection = new ReconnectableConnection(
            reconnectThroughFactory: true,
            maxReconnectAttempts: 1,
            onSubscribeCall: callCount =>
            {
                if (callCount == 2)
                {
                    secondSubscribeCompleted.TrySetResult();
                }
            });
        await connection.Subscriber.BindTriggerAsync(MakeTriggerBinding("t1", ["sensors/temp"]));
        connection.SubscribeCalls.Clear();
        connection.ResetSubscribeCallCount();
        connection.RefuseNextConnect = true;

        // Exhaust the finite reconnect loop first.
        await connection.DropAsync();
        Assert.False(connection.IsConnected);
        Assert.Equal(1, connection.ConnectCount);

        // Now a publish reconnects the client, and subscription restoration fails inside OnConnectedAsync.
        connection.FailNextSubscribe = true;
        await connection.Factory.CreateClientAsync("Default");

        await secondSubscribeCompleted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.True(connection.IsConnected);
        Assert.Equal(2, connection.SubscribeCalls.Count);
        Assert.All(connection.SubscribeCalls, topics => Assert.Equal(["sensors/temp"], topics));
    }

    [Fact]
    public async Task Reconnect_OnlyRecordsGrantedTopics_AndRetriesRejectedTopics()
    {
        using var connection = new ReconnectableConnection(reconnectThroughFactory: true);
        await connection.Subscriber.BindTriggerAsync(MakeTriggerBinding("t1", ["sensors/temp"]));
        await connection.Subscriber.BindBookmarkAsync(MakeBookmarkBinding("bm1", ["commands/+"]));
        connection.SubscribeCalls.Clear();
        connection.RejectNextSubscribeTopics.Add("commands/+");

        await connection.DropAsync();

        Assert.True(connection.IsConnected);
        Assert.Equal(2, connection.SubscribeCalls.Count);
        Assert.Equal(["commands/+", "sensors/temp"], connection.SubscribeCalls[0].Order());
        Assert.Equal(["commands/+"], connection.SubscribeCalls[1]);
    }

    [Fact]
    public async Task Reconnect_TriesAgain_WhenBrokerRefusesConnection()
    {
        using var connection = new ReconnectableConnection(reconnectThroughFactory: false);
        await connection.Subscriber.BindTriggerAsync(MakeTriggerBinding("t1", ["sensors/temp"]));
        connection.SubscribeCalls.Clear();
        connection.RefuseNextConnect = true;

        await connection.DropAsync();

        Assert.True(connection.IsConnected);
        Assert.Equal(2, connection.ConnectCount);
        Assert.Single(connection.SubscribeCalls);
    }

    [Fact]
    public async Task Reconnect_AppliesClientTimeout_OnDirectReconnect()
    {
        using var connection = new ReconnectableConnection(
            reconnectThroughFactory: false,
            reconnectBaseDelay: TimeSpan.FromMilliseconds(10),
            connectTimeout: TimeSpan.FromMilliseconds(50));
        await connection.Subscriber.BindTriggerAsync(MakeTriggerBinding("t1", ["sensors/temp"]));
        connection.SubscribeCalls.Clear();
        connection.HangNextConnect = true;

        await connection.DropAsync().WaitAsync(TimeSpan.FromSeconds(5));

        Assert.True(connection.IsConnected);
        Assert.Equal(2, connection.ConnectCount);
        Assert.Single(connection.SubscribeCalls);
    }

    [Fact]
    public async Task Reconnect_StartsNewRecoveryLoop_WhenConnectionDropsWhileRecoveryIsFinishing()
    {
        var secondConnectCompleted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var connection = new ReconnectableConnection(
            reconnectThroughFactory: false,
            reconnectBaseDelay: TimeSpan.FromMilliseconds(10),
            onConnectCall: count =>
            {
                if (count == 2)
                {
                    secondConnectCompleted.TrySetResult();
                }
            });
        await connection.Subscriber.BindTriggerAsync(MakeTriggerBinding("t1", ["sensors/temp"]));
        connection.SubscribeCalls.Clear();
        connection.DropAfterNextConnect = true;

        await connection.DropAsync();
        await secondConnectCompleted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.True(connection.IsConnected);
        Assert.Equal(2, connection.ConnectCount);
        Assert.Equal(2, connection.SubscribeCalls.Count);
    }

    [Fact]
    public async Task Reconnect_StopsRetrying_WhenBrokerPermanentlyRejectsTopicWithUnlimitedReconnects()
    {
        using var connection = new ReconnectableConnection(
            reconnectThroughFactory: true,
            maxReconnectAttempts: 0,
            reconnectBaseDelay: TimeSpan.FromMilliseconds(1));
        await connection.Subscriber.BindTriggerAsync(MakeTriggerBinding("t1", ["sensors/temp"]));
        await connection.Subscriber.BindBookmarkAsync(MakeBookmarkBinding("bm1", ["forbidden/topic"]));
        connection.SubscribeCalls.Clear();
        connection.PermanentlyRejectedTopics.Add("forbidden/topic");

        await connection.DropAsync().WaitAsync(TimeSpan.FromSeconds(5));

        Assert.True(connection.IsConnected);
        Assert.Equal(1, connection.ConnectCount);
        Assert.Equal(6, connection.SubscribeCalls.Count);
        Assert.Equal(["forbidden/topic", "sensors/temp"], connection.SubscribeCalls[0].Order());
        Assert.All(connection.SubscribeCalls.Skip(1), topics => Assert.Equal(["forbidden/topic"], topics));
    }

    [Fact]
    public async Task Reconnect_KeepsTenantBindingsAndResubscribesTheirTopics()
    {
        using var connection = new ReconnectableConnection(reconnectThroughFactory: true);
        var tenantA = new Tenant { Id = "tenant-a", Name = "tenant-a" };
        var tenantB = new Tenant { Id = "tenant-b", Name = "tenant-b" };
        await connection.Subscriber.BindTriggerAsync(MakeTriggerBinding("t-a", ["tenant-a/orders"]) with { Tenant = tenantA });
        await connection.Subscriber.BindTriggerAsync(MakeTriggerBinding("t-b", ["tenant-b/orders"]) with { Tenant = tenantB });
        connection.SubscribeCalls.Clear();

        await connection.DropAsync();

        Assert.True(connection.IsConnected);
        var topics = Assert.Single(connection.SubscribeCalls);
        Assert.Equal(["tenant-a/orders", "tenant-b/orders"], topics.Order());
        Assert.Same(tenantA, connection.Subscriber.TriggerBindings["t-a"].Tenant);
        Assert.Equal("tenant-a", connection.Subscriber.TriggerBindings["t-a"].TenantId);
        Assert.Same(tenantB, connection.Subscriber.TriggerBindings["t-b"].Tenant);
        Assert.Equal("tenant-b", connection.Subscriber.TriggerBindings["t-b"].TenantId);
    }

    [Fact]
    public async Task Reconnect_AfterTenantBindingsRemoved_ResubscribesRemainingTopics()
    {
        using var connection = new ReconnectableConnection(reconnectThroughFactory: true);
        await connection.Subscriber.BindTriggerAsync(MakeTriggerBinding("t-a", ["tenant-a/orders"]) with
        {
            Tenant = new Tenant { Id = "tenant-a", Name = "tenant-a" }
        });
        await connection.Subscriber.BindTriggerAsync(MakeTriggerBinding("t-b", ["tenant-b/orders"]) with
        {
            Tenant = new Tenant { Id = "tenant-b", Name = "tenant-b" }
        });
        connection.Subscriber.RemoveTriggerBindings(["t-a"]);
        connection.SubscribeCalls.Clear();

        await connection.DropAsync();

        Assert.True(connection.IsConnected);
        var topics = Assert.Single(connection.SubscribeCalls);
        Assert.Equal(["tenant-b/orders"], topics);
        Assert.False(connection.Subscriber.TriggerBindings.ContainsKey("t-a"));
        Assert.Equal("tenant-b", connection.Subscriber.TriggerBindings["t-b"].TenantId);
    }

    // ---------- Helpers ----------

    private static MqttTriggerBinding MakeTriggerBinding(string triggerId, ICollection<string> topics) =>
        new(
            Workflow: null!,
            TriggerId: triggerId,
            TriggerActivityId: triggerId + "_act",
            Stimulus: new MqttMessageReceivedStimulus { ConnectionName = "Default", Topics = topics });

    private static MqttBookmarkBinding MakeBookmarkBinding(string bookmarkId, ICollection<string> topics) =>
        new(
            WorkflowInstanceId: "wf1",
            CorrelationId: null,
            BookmarkId: bookmarkId,
            Stimulus: new MqttMessageReceivedStimulus { ConnectionName = "Default", Topics = topics });

    private static MqttClientSubscribeResult CreateSubscribeResult(
        MqttClientSubscribeOptions options,
        Func<string, MqttClientSubscribeResultCode> resultCodeSelector)
    {
        var items = options.TopicFilters
            .Select(f => new MqttClientSubscribeResultItem(f, resultCodeSelector(f.Topic)))
            .ToList();

        return new MqttClientSubscribeResult(0, items, null, []);
    }

    /// <summary>
    /// A subscriber on a client that can lose its connection. As MQTTnet does, the client awaits the ConnectedAsync handlers before ConnectAsync returns.
    /// </summary>
    private sealed class ReconnectableConnection : IDisposable
    {
        private readonly IMqttClient _client = Substitute.For<IMqttClient>();
        private readonly Action<int>? _onSubscribeCall;
        private readonly Action<int>? _onConnectCall;
        private int _subscribeCallCount;
        private bool _dropAfterNextIsConnectedCheck;
        private Func<MqttClientConnectedEventArgs, Task> _connected = _ => Task.CompletedTask;
        private Func<MqttClientDisconnectedEventArgs, Task> _disconnected = _ => Task.CompletedTask;

        public ReconnectableConnection(
            bool reconnectThroughFactory,
            int maxReconnectAttempts = 5,
            Func<Task>? beforeSubscriberReconnectAsync = null,
            Action<int>? onSubscribeCall = null,
            TimeSpan? reconnectBaseDelay = null,
            TimeSpan? connectTimeout = null,
            Action<int>? onConnectCall = null)
        {
            _onSubscribeCall = onSubscribeCall;
            _onConnectCall = onConnectCall;
            var clientOptions = new MqttClientOptions();
            if (connectTimeout.HasValue)
            {
                clientOptions.Timeout = connectTimeout.Value;
            }

            _client.IsConnected.Returns(_call =>
            {
                var connected = IsConnected;
                if (connected && _dropAfterNextIsConnectedCheck)
                {
                    _dropAfterNextIsConnectedCheck = false;
                    IsConnected = false;
                    _ = _disconnected(new MqttClientDisconnectedEventArgs(true, null, MqttClientDisconnectReason.UnspecifiedError, null, null, null));
                }

                return connected;
            });
            _client.Options.Returns(clientOptions);
            _client.When(x => x.ConnectedAsync += Arg.Any<Func<MqttClientConnectedEventArgs, Task>>())
                .Do(call => _connected = call.Arg<Func<MqttClientConnectedEventArgs, Task>>());
            _client.When(x => x.DisconnectedAsync += Arg.Any<Func<MqttClientDisconnectedEventArgs, Task>>())
                .Do(call => _disconnected = call.Arg<Func<MqttClientDisconnectedEventArgs, Task>>());
            _client.ConnectAsync(Arg.Any<MqttClientOptions>(), Arg.Any<CancellationToken>()).Returns(call => ConnectAsync(call.Arg<CancellationToken>()));
            _client.SubscribeAsync(Arg.Any<MqttClientSubscribeOptions>(), Arg.Any<CancellationToken>())
                .Returns(call => Subscribe(call.Arg<MqttClientSubscribeOptions>()));

            var options = new MqttOptions().AddDefaultConnection(new MqttConnectionOptions { Host = "localhost", Port = 1883 });
            Factory = new Mqtt.Services.MqttClientFactory(Microsoft.Extensions.Options.Options.Create(options), () => _client);
            Factory.CreateClientAsync("Default").GetAwaiter().GetResult();
            ConnectCount = 0;

            Subscriber = new MqttSubscriber(
                connectionName: "Default",
                mqttClient: _client,
                scopeFactory: Substitute.For<IServiceScopeFactory>(),
                logger: Substitute.For<ILogger<MqttSubscriber>>(),
                maxReconnectAttempts: maxReconnectAttempts,
                reconnectBaseDelay: reconnectBaseDelay ?? TimeSpan.FromMilliseconds(50),
                reconnectAsync: reconnectThroughFactory
                    ? async ct =>
                    {
                        if (beforeSubscriberReconnectAsync is not null)
                        {
                            await beforeSubscriberReconnectAsync();
                        }

                        await Factory.CreateClientAsync("Default", ct);
                    }
                    : null);
        }

        public MqttSubscriber Subscriber { get; }
        public Mqtt.Services.MqttClientFactory Factory { get; }
        public bool IsConnected { get; private set; }
        public bool FailNextSubscribe { get; set; }
        public bool RefuseNextConnect { get; set; }
        public bool HangNextConnect { get; set; }
        public bool DropAfterNextConnect { get; set; }
        public HashSet<string> RejectNextSubscribeTopics { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> PermanentlyRejectedTopics { get; } = new(StringComparer.OrdinalIgnoreCase);
        public int ConnectCount { get; private set; }
        public List<List<string>> SubscribeCalls { get; } = [];

        public void ResetSubscribeCallCount() => Interlocked.Exchange(ref _subscribeCallCount, 0);

        /// <summary>
        /// Drops the connection. The returned task completes when the reconnect loop of the subscriber ends.
        /// </summary>
        public Task DropAsync()
        {
            IsConnected = false;
            return _disconnected(new MqttClientDisconnectedEventArgs(true, null, MqttClientDisconnectReason.UnspecifiedError, null, null, null));
        }

        public void Dispose()
        {
            Subscriber.Dispose();
            Factory.Dispose();
        }

        private async Task<MqttClientConnectResult> ConnectAsync(CancellationToken cancellationToken)
        {
            ConnectCount++;

            if (HangNextConnect)
            {
                HangNextConnect = false;
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }

            if (RefuseNextConnect)
            {
                RefuseNextConnect = false;
                return new MqttClientConnectResult { ResultCode = MqttClientConnectResultCode.ServerUnavailable };
            }

            IsConnected = true;
            var result = new MqttClientConnectResult();
            await _connected(new MqttClientConnectedEventArgs(result));

            if (DropAfterNextConnect)
            {
                DropAfterNextConnect = false;
                _dropAfterNextIsConnectedCheck = true;
            }

            _onConnectCall?.Invoke(ConnectCount);
            return result;
        }

        private Task<MqttClientSubscribeResult> Subscribe(MqttClientSubscribeOptions options)
        {
            if (!IsConnected)
            {
                throw new InvalidOperationException("The MQTT client is not connected.");
            }

            SubscribeCalls.Add(options.TopicFilters.Select(f => f.Topic).ToList());
            var callCount = Interlocked.Increment(ref _subscribeCallCount);

            try
            {
                if (FailNextSubscribe)
                {
                    FailNextSubscribe = false;
                    throw new TimeoutException("The broker did not acknowledge the subscription.");
                }

                var result = CreateSubscribeResult(options, topic =>
                    PermanentlyRejectedTopics.Contains(topic)
                        ? MqttClientSubscribeResultCode.NotAuthorized
                        : RejectNextSubscribeTopics.Remove(topic)
                            ? MqttClientSubscribeResultCode.UnspecifiedError
                            : MqttClientSubscribeResultCode.GrantedQoS1);

                return Task.FromResult(result);
            }
            finally
            {
                _onSubscribeCall?.Invoke(callCount);
            }
        }
    }
}
