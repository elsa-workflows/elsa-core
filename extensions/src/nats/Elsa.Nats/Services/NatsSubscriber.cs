using System.Collections.Concurrent;
using Elsa.Mediator.Contracts;
using Elsa.Nats.Models;
using Elsa.Nats.Notifications;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NATS.Client.Core;

namespace Elsa.Nats.Services;

/// <summary>
/// Manages the NATS subscriptions for a single named connection.
/// Maintains bindings between workflow triggers/bookmarks and NATS subject patterns,
/// and dispatches a <see cref="NatsMessageReceivedNotification"/> for each received message.
/// </summary>
/// <remarks>
/// Unlike MQTT, where one client subscription can carry many topic filters, each distinct
/// NATS subscription pattern is its own server-side subscription. Subscribing to every pattern
/// verbatim would deliver the same message once per overlapping pattern. To guarantee each
/// message is dispatched only once, patterns are grouped into disjoint subscription subjects:
/// patterns sharing a queue group and a literal first token share the subscriptions
/// <c>first-token</c> and/or <c>first-token.&gt;</c>; if any pattern starts with a wildcard,
/// a single <c>&gt;</c> subscription covers the group. Precise pattern matching still happens
/// when the notification is handled. The NATS client reconnects and restores subscriptions
/// automatically after a dropped connection.
/// </remarks>
public class NatsSubscriber : IDisposable
{
    private readonly string _connectionName;
    private readonly INatsConnection _connection;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<NatsSubscriber> _logger;
    private readonly SemaphoreSlim _subscriptionSemaphore = new(1, 1);
    private readonly ConcurrentDictionary<string, NatsTriggerBinding> _triggerBindings = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, NatsBookmarkBinding> _bookmarkBindings = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<(string QueueGroup, string Subject), SubscriptionHandle> _subscriptions = new();
    private bool _disposed;

    public NatsSubscriber(
        string connectionName,
        INatsConnection connection,
        IServiceScopeFactory scopeFactory,
        ILogger<NatsSubscriber> logger)
    {
        _connectionName = connectionName;
        _connection = connection;
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        foreach (var handle in _subscriptions.Values)
        {
            handle.Dispose();
        }

        _subscriptions.Clear();
        _subscriptionSemaphore.Dispose();
    }

    /// <summary>The name of the NATS connection this subscriber is bound to.</summary>
    public string ConnectionName => _connectionName;

    /// <summary>Active trigger bindings, keyed by trigger ID.</summary>
    public IDictionary<string, NatsTriggerBinding> TriggerBindings => _triggerBindings;

    /// <summary>Active bookmark bindings, keyed by bookmark ID.</summary>
    public IDictionary<string, NatsBookmarkBinding> BookmarkBindings => _bookmarkBindings;

    /// <summary>
    /// The subjects currently subscribed to on the connection.
    /// Exposed for diagnostics and tests.
    /// </summary>
    public ICollection<string> SubscribedSubjects => _subscriptions.Values.Select(h => h.Subject).ToList();

    /// <summary>Binds a trigger and creates any subscriptions it requires.</summary>
    public async Task BindTriggerAsync(NatsTriggerBinding binding)
    {
        _triggerBindings[binding.TriggerId] = binding;
        await UpdateSubscriptionsAsync();
    }

    /// <summary>Removes matching triggers and disposes subscriptions that are no longer needed.</summary>
    public async Task UnbindTriggersAsync(IEnumerable<string> triggerIds)
    {
        foreach (var id in triggerIds)
        {
            _triggerBindings.TryRemove(id, out _);
        }

        await UpdateSubscriptionsAsync();
    }

    /// <summary>Binds a bookmark and creates any subscriptions it requires.</summary>
    public async Task BindBookmarkAsync(NatsBookmarkBinding binding)
    {
        _bookmarkBindings[binding.BookmarkId] = binding;
        await UpdateSubscriptionsAsync();
    }

    /// <summary>Removes matching bookmarks and disposes subscriptions that are no longer needed.</summary>
    public async Task UnbindBookmarksAsync(IEnumerable<string> bookmarkIds)
    {
        foreach (var id in bookmarkIds)
        {
            _bookmarkBindings.TryRemove(id, out _);
        }

        await UpdateSubscriptionsAsync();
    }

    /// <summary>
    /// Removes all bindings owned by the specified tenant and disposes subscriptions that are no longer needed.
    /// Bindings owned by other tenants are untouched.
    /// </summary>
    public async Task UnbindTenantAsync(string tenantId)
    {
        foreach (var binding in _triggerBindings.Values.Where(b => string.Equals(b.TenantId ?? string.Empty, tenantId, StringComparison.Ordinal)).ToList())
        {
            _triggerBindings.TryRemove(binding.TriggerId, out _);
        }

        foreach (var binding in _bookmarkBindings.Values.Where(b => string.Equals(b.TenantId ?? string.Empty, tenantId, StringComparison.Ordinal)).ToList())
        {
            _bookmarkBindings.TryRemove(binding.BookmarkId, out _);
        }

        await UpdateSubscriptionsAsync();
    }

    private async Task UpdateSubscriptionsAsync()
    {
        await _subscriptionSemaphore.WaitAsync();
        try
        {
            if (_disposed)
            {
                return;
            }

            var required = GetRequiredSubscriptions();

            foreach (var key in _subscriptions.Keys.Except(required.Keys).ToList())
            {
                if (_subscriptions.TryRemove(key, out var handle))
                {
                    _logger.LogInformation("Unsubscribing from NATS subject '{Subject}' on connection '{Connection}'", handle.Subject, _connectionName);
                    handle.Dispose();
                }
            }

            foreach (var (key, requiredSubscription) in required)
            {
                if (_subscriptions.ContainsKey(key))
                {
                    continue;
                }

                var subscription = await _connection.SubscribeCoreAsync<byte[]>(
                    subject: requiredSubscription.Subject,
                    queueGroup: requiredSubscription.QueueGroup,
                    cancellationToken: default);

                var cancellationTokenSource = new CancellationTokenSource();
                var handle = new SubscriptionHandle(key, requiredSubscription.Subject, requiredSubscription.QueueGroup, subscription, cancellationTokenSource);
                _subscriptions[key] = handle;

                _logger.LogInformation("Subscribed to NATS subject '{Subject}' on connection '{Connection}'", requiredSubscription.Subject, _connectionName);

                handle.ReadLoopTask = Task.Run(() => ReadLoopAsync(handle));
            }
        }
        finally
        {
            _subscriptionSemaphore.Release();
        }
    }

    private Dictionary<(string QueueGroup, string Subject), RequiredSubscription> GetRequiredSubscriptions()
    {
        var patterns = _triggerBindings.Values
            .SelectMany(b => b.Stimulus.Subjects.Select(subject => (Subject: subject, QueueGroup: b.Stimulus.QueueGroup)))
            .Concat(_bookmarkBindings.Values.SelectMany(b => b.Stimulus.Subjects.Select(subject => (Subject: subject, QueueGroup: b.Stimulus.QueueGroup))))
            .ToList();

        var required = new Dictionary<(string QueueGroup, string Subject), RequiredSubscription>();

        foreach (var group in patterns.GroupBy(p => p.QueueGroup ?? string.Empty, StringComparer.Ordinal))
        {
            var queueGroup = string.IsNullOrEmpty(group.Key) ? null : group.Key;
            var groupSubjects = group.Select(p => p.Subject).Distinct(StringComparer.Ordinal).ToList();

            foreach (var subject in GetSubscriptionSubjects(groupSubjects))
            {
                required[(group.Key, subject)] = new RequiredSubscription(subject, queueGroup);
            }
        }

        return required;
    }

    private static IEnumerable<string> GetSubscriptionSubjects(ICollection<string> patterns)
    {
        var firstTokens = patterns.Select(p => p.Split('.')[0]).ToList();

        if (firstTokens.Any(t => t is "*" or ">"))
        {
            // A wildcard-first pattern can match any subject, so a single catch-all subscription covers the group.
            yield return ">";
            yield break;
        }

        foreach (var group in firstTokens.GroupBy(t => t, StringComparer.Ordinal))
        {
            var groupPatterns = patterns.Where(p => string.Equals(p.Split('.')[0], group.Key, StringComparison.Ordinal)).ToList();

            // 'token' and 'token.>' are disjoint (the latter requires at least one more token),
            // so each kind of pattern needs its own subscription.
            if (groupPatterns.Any(p => !p.Contains('.')))
            {
                yield return group.Key;
            }

            if (groupPatterns.Any(static p => p.Contains('.')))
            {
                yield return $"{group.Key}.>";
            }
        }
    }

    private async Task ReadLoopAsync(SubscriptionHandle handle)
    {
        var terminated = false;

        try
        {
            await foreach (var message in handle.Subscription.Msgs.ReadAllAsync(handle.CancellationTokenSource.Token))
            {
                var transportMessage = message.ToNatsMessage();
                var notification = new NatsMessageReceivedNotification(this, transportMessage, handle.QueueGroup);

                try
                {
                    await using var scope = _scopeFactory.CreateAsyncScope();
                    var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();
                    await mediator.SendAsync(notification, handle.CancellationTokenSource.Token);
                }
                catch (OperationCanceledException) when (handle.CancellationTokenSource.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    // A dispatch failure must not terminate the read loop; reconciliation can otherwise
                    // never recover this subscription and later messages would never be dispatched.
                    _logger.LogError(ex, "Error dispatching NATS message on subject '{Subject}' on connection '{Connection}'", transportMessage.Subject, _connectionName);
                }
            }

            terminated = true;
        }
        catch (OperationCanceledException)
        {
            // The subscription was disposed.
        }
        catch (Exception ex)
        {
            terminated = true;

            if (!handle.CancellationTokenSource.IsCancellationRequested)
            {
                _logger.LogError(ex, "Error reading NATS messages for subject '{Subject}' on connection '{Connection}'", handle.Subject, _connectionName);
            }
        }

        if (terminated)
        {
            // The reader stopped without being asked to: remove the handle so reconciliation can re-subscribe.
            // The removal must only succeed if the entry is still this reader's handle; a concurrent
            // rebind may have replaced it, and the replacement must not be removed or disposed here.
            if (((ICollection<KeyValuePair<(string QueueGroup, string Subject), SubscriptionHandle>>)_subscriptions)
                .Remove(new KeyValuePair<(string QueueGroup, string Subject), SubscriptionHandle>(handle.Key, handle)))
            {
                handle.Dispose();
            }
        }
    }

    private sealed record RequiredSubscription(string Subject, string? QueueGroup);

    private sealed class SubscriptionHandle((string QueueGroup, string Subject) key, string subject, string? queueGroup, INatsSub<byte[]> subscription, CancellationTokenSource cancellationTokenSource) : IDisposable
    {
        public (string QueueGroup, string Subject) Key { get; } = key;
        public string Subject { get; } = subject;
        public string? QueueGroup { get; } = queueGroup;
        public INatsSub<byte[]> Subscription { get; } = subscription;
        public CancellationTokenSource CancellationTokenSource { get; } = cancellationTokenSource;
        public Task? ReadLoopTask { get; set; }

        public void Dispose()
        {
            CancellationTokenSource.Cancel();

            // Disposal of the underlying subscription is asynchronous; the read loop observes the cancelled token.
            _ = Subscription.DisposeAsync();

            CancellationTokenSource.Dispose();
        }
    }
}
