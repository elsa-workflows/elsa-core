using System.Collections.Concurrent;
using Elsa.Mediator.Contracts;
using Elsa.Mqtt.Models;
using Elsa.Mqtt.Notifications;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using MQTTnet;
using MQTTnet.Protocol;

namespace Elsa.Mqtt.Services;

/// <summary>
/// Manages the MQTT subscriber client for a single named connection.
/// Maintains bindings between workflow triggers/bookmarks and MQTT topic filters,
/// and dispatches a <see cref="MqttMessageReceivedNotification"/> for each received message.
/// </summary>
public class MqttSubscriber : IDisposable
{
    private const int MaxRejectedSubscriptionAttempts = 5;

    private readonly string _connectionName;
    private readonly IMqttClient _mqttClient;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<MqttSubscriber> _logger;
    private readonly SemaphoreSlim _subscriptionSemaphore = new(1, 1);
    private readonly ConcurrentDictionary<string, MqttTriggerBinding> _triggerBindings = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, MqttBookmarkBinding> _bookmarkBindings = new(StringComparer.OrdinalIgnoreCase);
    private readonly int _maxReconnectAttempts;
    private readonly TimeSpan _reconnectBaseDelay;
    private readonly Func<CancellationToken, Task>? _reconnectAsync;
    private readonly CancellationTokenSource _disposeCts = new();
    private HashSet<string> _subscribedTopics = new(StringComparer.OrdinalIgnoreCase);
    private int _reconnectAttempts;
    private int _recoveryLoopRunning;
    private long _lastUnmappedWarningTicks;
    private bool _disposed;
    private const long UnmappedWarningIntervalMs = 30_000;

    public MqttSubscriber(
        string connectionName,
        IMqttClient mqttClient,
        IServiceScopeFactory scopeFactory,
        ILogger<MqttSubscriber> logger,
        int maxReconnectAttempts,
        TimeSpan reconnectBaseDelay)
        : this(connectionName, mqttClient, scopeFactory, logger, maxReconnectAttempts, reconnectBaseDelay, reconnectAsync: null)
    {
    }

    internal MqttSubscriber(
        string connectionName,
        IMqttClient mqttClient,
        IServiceScopeFactory scopeFactory,
        ILogger<MqttSubscriber> logger,
        int maxReconnectAttempts,
        TimeSpan reconnectBaseDelay,
        Func<CancellationToken, Task>? reconnectAsync)
    {
        _connectionName = connectionName;
        _mqttClient = mqttClient;
        _scopeFactory = scopeFactory;
        _logger = logger;
        _maxReconnectAttempts = maxReconnectAttempts;
        _reconnectBaseDelay = reconnectBaseDelay;
        _reconnectAsync = reconnectAsync;

        _mqttClient.ApplicationMessageReceivedAsync += OnApplicationMessageReceivedAsync;
        _mqttClient.ConnectedAsync += OnConnectedAsync;
        _mqttClient.DisconnectedAsync += OnDisconnectedAsync;
    }

    protected virtual void Dispose(bool disposing)
    {
        if (!_disposed)
        {
            _disposed = true;

            if (disposing)
            {
                _disposeCts.Cancel();
                _disposeCts.Dispose();
                _mqttClient.ApplicationMessageReceivedAsync -= OnApplicationMessageReceivedAsync;
                _mqttClient.ConnectedAsync -= OnConnectedAsync;
                _mqttClient.DisconnectedAsync -= OnDisconnectedAsync;
                _mqttClient.Dispose();
            }
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        Dispose(disposing: true);
        GC.SuppressFinalize(this);
    }

    /// <summary>
    /// The name of the MQTT connection this subscriber is bound to.
    /// </summary>
    public string ConnectionName => _connectionName;

    /// <summary>
    /// Active trigger bindings, keyed by trigger ID.
    /// </summary>
    public IDictionary<string, MqttTriggerBinding> TriggerBindings => _triggerBindings;

    /// <summary>
    /// Active bookmark bindings, keyed by bookmark ID.
    /// </summary>
    public IDictionary<string, MqttBookmarkBinding> BookmarkBindings => _bookmarkBindings;

    /// <summary>
    /// Binds a trigger and subscribes to any new topics it requires.
    /// </summary>
    public async Task BindTriggerAsync(MqttTriggerBinding binding)
    {
        _triggerBindings[binding.TriggerId] = binding;

        await UpdateTopicSubscriptionsAsync();
    }

    /// <summary>
    /// Removes matching triggers and unsubscribes from topics no longer needed.
    /// </summary>
    public async Task UnbindTriggersAsync(IEnumerable<string> triggerIds)
    {
        RemoveTriggerBindings(triggerIds);
        await UpdateTopicSubscriptionsAsync();
    }

    /// <summary>
    /// Removes trigger bindings without talking to the broker.
    /// </summary>
    internal void RemoveTriggerBindings(IEnumerable<string> triggerIds)
    {
        foreach (var id in triggerIds)
        {
            _triggerBindings.TryRemove(id, out _);
        }
    }

    /// <summary>
    /// Binds a bookmark and subscribes to any new topics it requires.
    /// </summary>
    public async Task BindBookmarkAsync(MqttBookmarkBinding binding)
    {
        _bookmarkBindings[binding.BookmarkId] = binding;

        await UpdateTopicSubscriptionsAsync();
    }

    /// <summary>
    /// Removes matching bookmarks and unsubscribes from topics no longer needed.
    /// </summary>
    public async Task UnbindBookmarksAsync(IEnumerable<string> bookmarkIds)
    {
        RemoveBookmarkBindings(bookmarkIds);
        await UpdateTopicSubscriptionsAsync();
    }

    /// <summary>
    /// Removes bookmark bindings without talking to the broker.
    /// </summary>
    internal void RemoveBookmarkBindings(IEnumerable<string> bookmarkIds)
    {
        foreach (var id in bookmarkIds)
        {
            _bookmarkBindings.TryRemove(id, out _);
        }
    }

    /// <summary>
    /// Aligns broker subscriptions with the current bindings.
    /// </summary>
    internal Task RefreshSubscriptionsAsync() => UpdateTopicSubscriptionsAsync();

    /// <summary>
    /// Returns true when an unmapped-topic warning should be logged. The interval is kept here
    /// because the subscriber outlives the per-message handler scope.
    /// </summary>
    internal bool TryBeginUnmappedWarning()
    {
        var now = Environment.TickCount64;
        var last = Interlocked.Read(ref _lastUnmappedWarningTicks);
        if (last != 0 && now - last < UnmappedWarningIntervalMs)
            return false;

        Interlocked.Exchange(ref _lastUnmappedWarningTicks, now);
        return true;
    }

    private async Task<bool> UpdateTopicSubscriptionsAsync(bool resubscribeAll = false)
    {
        await _subscriptionSemaphore.WaitAsync();
        try
        {
            if (resubscribeAll)
            {
                _subscribedTopics = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            }

            var requiredTopics = _triggerBindings.Values
                .SelectMany(b => b.Stimulus.Topics)
                .Concat(_bookmarkBindings.Values.SelectMany(b => b.Stimulus.Topics))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            var toSubscribe = requiredTopics.Except(_subscribedTopics, StringComparer.OrdinalIgnoreCase).ToList();
            var toUnsubscribe = _subscribedTopics.Except(requiredTopics, StringComparer.OrdinalIgnoreCase).ToList();

            if (toSubscribe.Count > 0)
            {
                var builder = new MqttClientSubscribeOptionsBuilder();

                foreach (var topic in toSubscribe)
                {
                    builder.WithTopicFilter(topic, MqttQualityOfServiceLevel.AtLeastOnce);
                }

                var subscribeResult = await _mqttClient.SubscribeAsync(builder.Build());

                if (subscribeResult is null)
                {
                    foreach (var topic in toSubscribe)
                    {
                        _subscribedTopics.Add(topic);
                    }

                    _logger.LogInformation("Subscribed to MQTT topics on connection '{Connection}': {Topics}",
                        _connectionName, string.Join(", ", toSubscribe));
                }
                else
                {
                    var grantedTopics = new List<string>();
                    var seenTopics = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                    foreach (var item in subscribeResult.Items)
                    {
                        var topic = item.TopicFilter.Topic;
                        seenTopics.Add(topic);

                        if (item.ResultCode is MqttClientSubscribeResultCode.GrantedQoS0
                            or MqttClientSubscribeResultCode.GrantedQoS1
                            or MqttClientSubscribeResultCode.GrantedQoS2)
                        {
                            _subscribedTopics.Add(topic);
                            grantedTopics.Add(topic);
                        }
                        else
                        {
                            _logger.LogWarning(
                                "MQTT broker rejected subscription to topic '{Topic}' on connection '{Connection}' with result code {ResultCode}.",
                                topic, _connectionName, item.ResultCode);
                        }
                    }

                    foreach (var missingTopic in toSubscribe.Where(t => !seenTopics.Contains(t)))
                    {
                        _logger.LogWarning(
                            "MQTT broker did not return a subscription result for topic '{Topic}' on connection '{Connection}'.",
                            missingTopic, _connectionName);
                    }

                    if (grantedTopics.Count > 0)
                    {
                        _logger.LogInformation("Subscribed to MQTT topics on connection '{Connection}': {Topics}",
                            _connectionName, string.Join(", ", grantedTopics));
                    }
                }
            }

            if (toUnsubscribe.Count > 0)
            {
                var builder = new MqttClientUnsubscribeOptionsBuilder();

                foreach (var topic in toUnsubscribe)
                {
                    builder.WithTopicFilter(topic);
                }

                await _mqttClient.UnsubscribeAsync(builder.Build());

                foreach (var topic in toUnsubscribe)
                {
                    _subscribedTopics.Remove(topic);
                }

                _logger.LogInformation("Unsubscribed from MQTT topics on connection '{Connection}': {Topics}",
                    _connectionName, string.Join(", ", toUnsubscribe));
            }

            return requiredTopics.All(t => _subscribedTopics.Contains(t));
        }
        finally
        {
            _subscriptionSemaphore.Release();
        }
    }

    private async Task OnConnectedAsync(MqttClientConnectedEventArgs args)
    {
        if (_disposed)
        {
            return;
        }

        Interlocked.Exchange(ref _reconnectAttempts, 0);

        try
        {
            _logger.LogInformation(
                "Connected to MQTT broker on connection '{Connection}'. Restoring topic subscriptions.",
                _connectionName);

            var allSubscribed = await UpdateTopicSubscriptionsAsync(resubscribeAll: true);
            if (!allSubscribed)
            {
                _logger.LogWarning(
                    "One or more MQTT topic subscriptions were not granted on connection '{Connection}'. Scheduling recovery.",
                    _connectionName);
                StartRecoveryLoop();
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex,
                "Failed to restore MQTT topic subscriptions on connection '{Connection}' after reconnect.",
                _connectionName);
            StartRecoveryLoop();
        }
    }

    private async Task OnDisconnectedAsync(MqttClientDisconnectedEventArgs args)
    {
        if (!args.ClientWasConnected || _disposed)
        {
            return;
        }

        await RunRecoveryLoopAsync();
    }

    private void StartRecoveryLoop()
    {
        if (_disposed || Volatile.Read(ref _recoveryLoopRunning) != 0)
        {
            return;
        }

        _ = RunRecoveryLoopAsync();
    }

    private async Task ReconnectWithTimeoutAsync(CancellationToken cancellationToken)
    {
        var timeout = _mqttClient.Options?.Timeout ?? Timeout.InfiniteTimeSpan;
        if (timeout <= TimeSpan.Zero || timeout == Timeout.InfiniteTimeSpan)
        {
            await _mqttClient.ReconnectAsync(cancellationToken);
            return;
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(timeout);
        await _mqttClient.ReconnectAsync(timeoutCts.Token);
    }

    private async Task RunRecoveryLoopAsync()
    {
        if (_disposed || Interlocked.CompareExchange(ref _recoveryLoopRunning, 1, 0) != 0)
        {
            return;
        }

        var restartIfDisconnected = false;
        try
        {
            CancellationToken cancellationToken;
            try
            {
                cancellationToken = _disposeCts.Token;
            }
            catch (ObjectDisposedException)
            {
                return;
            }

            var rejectedSubscriptionAttempts = 0;

            while (!_disposed)
            {
                var attempt = Interlocked.Increment(ref _reconnectAttempts);

                if (_maxReconnectAttempts > 0 && attempt > _maxReconnectAttempts)
                {
                    _logger.LogError(
                        "MQTT connection '{Connection}' could not be re-established after {MaxAttempts} attempt(s). Giving up.",
                        _connectionName, _maxReconnectAttempts);
                    return;
                }

                // Exponential back-off: base * 2^(attempt-1), capped at 5 minutes.
                var delaySeconds = Math.Min(_reconnectBaseDelay.TotalSeconds * Math.Pow(2, attempt - 1), 300);
                _logger.LogWarning(
                    "MQTT connection '{Connection}' was lost (attempt {Attempt}). Reconnecting in {Delay:F0}s.",
                    _connectionName, attempt, delaySeconds);

                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(delaySeconds), cancellationToken);
                }
                catch (OperationCanceledException) when (_disposed)
                {
                    return;
                }

                if (_disposed)
                {
                    return;
                }

                try
                {
                    var wasConnectedBeforeAttempt = _mqttClient.IsConnected;

                    if (_reconnectAsync is not null)
                    {
                        // When a publish has reconnected the client, this only waits until that is done, including OnConnectedAsync.
                        await _reconnectAsync(cancellationToken);
                    }
                    else if (!wasConnectedBeforeAttempt)
                    {
                        await ReconnectWithTimeoutAsync(cancellationToken);
                    }

                    // ReconnectAsync does not throw when the broker refuses the connection.
                    if (!_mqttClient.IsConnected)
                    {
                        rejectedSubscriptionAttempts = 0;
                        throw new InvalidOperationException($"MQTT connection '{_connectionName}' is still not connected.");
                    }

                    if (!wasConnectedBeforeAttempt)
                    {
                        rejectedSubscriptionAttempts = 0;
                    }

                    // OnConnectedAsync runs before the connect call returns and restores the subscriptions.
                    // This subscribes only to the topics that are missing because restoring them failed or was rejected.
                    var allSubscribed = await UpdateTopicSubscriptionsAsync();
                    if (!allSubscribed)
                    {
                        if (++rejectedSubscriptionAttempts >= MaxRejectedSubscriptionAttempts)
                        {
                            Interlocked.Exchange(ref _reconnectAttempts, 0);
                            _logger.LogError(
                                "MQTT broker repeatedly rejected one or more topic subscriptions on connection '{Connection}' after {MaxAttempts} attempt(s). Stopping subscription retries.",
                                _connectionName, MaxRejectedSubscriptionAttempts);
                            restartIfDisconnected = true;
                            return;
                        }

                        throw new InvalidOperationException($"One or more MQTT topic subscriptions on connection '{_connectionName}' are still missing.");
                    }

                    Interlocked.Exchange(ref _reconnectAttempts, 0);
                    _logger.LogInformation(
                        "MQTT connection '{Connection}' and its topic subscriptions are restored.",
                        _connectionName);

                    restartIfDisconnected = true;
                    return;
                }
                catch (OperationCanceledException) when (_disposed)
                {
                    return;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex,
                        "Failed to restore MQTT connection '{Connection}' or its topic subscriptions (attempt {Attempt}).",
                        _connectionName, attempt);
                }
            }
        }
        finally
        {
            Interlocked.Exchange(ref _recoveryLoopRunning, 0);

            if (restartIfDisconnected && !_disposed && !_mqttClient.IsConnected)
            {
                StartRecoveryLoop();
            }
        }
    }

    private async Task OnApplicationMessageReceivedAsync(MqttApplicationMessageReceivedEventArgs args)
    {
        var topic = args.ApplicationMessage.Topic;
        var payload = args.ApplicationMessage.ConvertPayloadToString() ?? string.Empty;
        var transportMessage = new MqttMessage(topic, payload);
        var notification = new MqttMessageReceivedNotification(this, transportMessage);

        await using var scope = _scopeFactory.CreateAsyncScope();
        var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();
        await mediator.SendAsync(notification);
    }
}
