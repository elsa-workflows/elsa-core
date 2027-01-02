using System.Collections.Concurrent;
using Elsa.Extensions;
using Elsa.Nats.Contracts;
using Elsa.Nats.Models;
using Elsa.Nats.Stimuli;
using Elsa.Workflows.Helpers;
using Elsa.Workflows.Management;
using Elsa.Workflows.Runtime.Entities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Elsa.Nats.Services;

/// <summary>
/// Singleton service that manages one <see cref="NatsSubscriber"/> per named NATS connection
/// and keeps trigger/bookmark bindings in sync with registered workflows.
/// </summary>
internal class NatsSubscriberManager : INatsSubscriberManager
{
    private static readonly string ActivityTypeName = ActivityTypeNameHelper.GenerateTypeName<Activities.NatsMessageReceived>();

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILoggerFactory _loggerFactory;
    private readonly INatsConnectionFactory _connectionFactory;
    private readonly ConcurrentDictionary<string, NatsSubscriber> _subscribers = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _subscriberCreationLock = new(1, 1);

    // Serializes snapshot application with notification-driven binding changes. Without this lock, a snapshot
    // read before a removal notification completes could re-bind the removed entry afterwards, restoring it.
    private readonly SemaphoreSlim _syncLock = new(1, 1);

    public NatsSubscriberManager(
        IServiceScopeFactory scopeFactory,
        ILoggerFactory loggerFactory,
        INatsConnectionFactory connectionFactory)
    {
        _scopeFactory = scopeFactory;
        _loggerFactory = loggerFactory;
        _connectionFactory = connectionFactory;
    }

    /// <inheritdoc />
    public async Task UpdateSubscriptionsAsync(CancellationToken cancellationToken = default)
    {
        await using var scope = _scopeFactory.CreateAsyncScope();
        var triggerStore = scope.ServiceProvider.GetRequiredService<Workflows.Runtime.ITriggerStore>();
        var bookmarkStore = scope.ServiceProvider.GetRequiredService<Workflows.Runtime.IBookmarkStore>();

        await _syncLock.WaitAsync(cancellationToken);

        try
        {
            var triggerFilter = new Workflows.Runtime.Filters.TriggerFilter { Name = ActivityTypeName };
            var bookmarkFilter = new Workflows.Runtime.Filters.BookmarkFilter { Name = ActivityTypeName };

            // The snapshot is read and applied while holding the lock that removal notifications also take,
            // so a removal that completes before or during this scan can never be overwritten by a stale snapshot.
            var triggers = await triggerStore.FindManyAsync(triggerFilter, cancellationToken);
            var bookmarks = await bookmarkStore.FindManyAsync(bookmarkFilter, cancellationToken);

            await BindTriggersCoreAsync(triggers, cancellationToken, revalidateTriggerIds: triggers.Select(t => t.Id).ToHashSet(), triggerStore);
            await BindBookmarksCoreAsync(bookmarks, cancellationToken, revalidateBookmarkIds: bookmarks.Select(b => b.Id).ToHashSet(), bookmarkStore);
        }
        finally
        {
            _syncLock.Release();
        }
    }

    /// <inheritdoc />
    public async Task BindTriggersAsync(IEnumerable<StoredTrigger> triggers, CancellationToken cancellationToken = default)
    {
        // Filter before acquiring the lock so non-NATS notifications never wait for broker work.
        var relevant = triggers.Where(t => t.Name == ActivityTypeName).ToList();

        if (relevant.Count == 0)
        {
            return;
        }

        await _syncLock.WaitAsync(cancellationToken);

        try
        {
            await BindTriggersCoreAsync(relevant, cancellationToken);
        }
        finally
        {
            _syncLock.Release();
        }
    }

    private async Task BindTriggersCoreAsync(
        IEnumerable<StoredTrigger> triggers,
        CancellationToken cancellationToken,
        IReadOnlySet<string>? revalidateTriggerIds = null,
        Workflows.Runtime.ITriggerStore? triggerStore = null)
    {
        var relevant = triggers.Where(t => t.Name == ActivityTypeName).ToList();

        if (relevant.Count == 0)
        {
            return;
        }

        // When applying a store snapshot, entries that were removed between the snapshot read and this bind must not
        // be re-bound. The check runs under the same lock that removal notifications take, so a completed removal is
        // never undone here.
        if (revalidateTriggerIds != null && triggerStore != null)
        {
            var existingIds = (await triggerStore.FindManyAsync(new Workflows.Runtime.Filters.TriggerFilter { Ids = revalidateTriggerIds.ToList() }, cancellationToken))
                .Select(t => t.Id)
                .ToHashSet();
            relevant = relevant.Where(t => existingIds.Contains(t.Id)).ToList();

            if (relevant.Count == 0)
            {
                return;
            }
        }

        await using var scope = _scopeFactory.CreateAsyncScope();
        var workflowDefinitionService = scope.ServiceProvider.GetRequiredService<IWorkflowDefinitionService>();

        foreach (var trigger in relevant)
        {
            var stimulus = trigger.GetPayload<NatsMessageReceivedStimulus>();
            var subscriber = await GetOrCreateSubscriberAsync(stimulus.ConnectionName, cancellationToken);

            if (subscriber == null)
            {
                continue;
            }

            var workflow = await workflowDefinitionService.FindWorkflowAsync(
                definitionVersionId: trigger.WorkflowDefinitionVersionId,
                cancellationToken: cancellationToken);

            if (workflow == null)
            {
                continue;
            }

            await subscriber.BindTriggerAsync(new NatsTriggerBinding(workflow, trigger.Id, trigger.ActivityId, stimulus, trigger.TenantId ?? string.Empty));
        }
    }

    /// <inheritdoc />
    public async Task UnbindTriggersAsync(IEnumerable<StoredTrigger> triggers, CancellationToken cancellationToken = default)
    {
        var relevant = triggers.Where(t => t.Name == ActivityTypeName).ToList();

        if (relevant.Count == 0)
        {
            return;
        }

        await _syncLock.WaitAsync(cancellationToken);

        try
        {
            foreach (var trigger in relevant)
            {
                var stimulus = trigger.GetPayload<NatsMessageReceivedStimulus>();

                if (_subscribers.TryGetValue(stimulus.ConnectionName, out var subscriber))
                {
                    await subscriber.UnbindTriggersAsync([trigger.Id]);
                }
            }
        }
        finally
        {
            _syncLock.Release();
        }
    }

    /// <inheritdoc />
    public async Task BindBookmarksAsync(IEnumerable<StoredBookmark> bookmarks, CancellationToken cancellationToken = default)
    {
        // Filter before acquiring the lock so non-NATS notifications never wait for broker work.
        var relevant = bookmarks.Where(b => b.Name == ActivityTypeName).ToList();

        if (relevant.Count == 0)
        {
            return;
        }

        await _syncLock.WaitAsync(cancellationToken);

        try
        {
            await BindBookmarksCoreAsync(relevant, cancellationToken);
        }
        finally
        {
            _syncLock.Release();
        }
    }

    private async Task BindBookmarksCoreAsync(
        IEnumerable<StoredBookmark> bookmarks,
        CancellationToken cancellationToken,
        IReadOnlySet<string>? revalidateBookmarkIds = null,
        Workflows.Runtime.IBookmarkStore? bookmarkStore = null)
    {
        var relevant = bookmarks.Where(b => b.Name == ActivityTypeName).ToList();

        if (relevant.Count == 0)
        {
            return;
        }

        // Same coordination as for triggers: a removal that completed before the snapshot is applied must not be undone.
        if (revalidateBookmarkIds != null && bookmarkStore != null)
        {
            var existingIds = (await bookmarkStore.FindManyAsync(new Workflows.Runtime.Filters.BookmarkFilter { BookmarkIds = revalidateBookmarkIds.ToList() }, cancellationToken))
                .Select(b => b.Id)
                .ToHashSet();
            relevant = relevant.Where(b => existingIds.Contains(b.Id)).ToList();

            if (relevant.Count == 0)
            {
                return;
            }
        }

        foreach (var bookmark in relevant)
        {
            var stimulus = bookmark.GetPayload<NatsMessageReceivedStimulus>();
            var subscriber = _subscribers.TryGetValue(stimulus.ConnectionName, out var existing)
                ? existing
                : await GetOrCreateSubscriberAsync(stimulus.ConnectionName, cancellationToken);

            if (subscriber == null)
            {
                continue;
            }

            await subscriber.BindBookmarkAsync(new NatsBookmarkBinding(
                WorkflowInstanceId: bookmark.WorkflowInstanceId,
                CorrelationId: bookmark.CorrelationId,
                BookmarkId: bookmark.Id,
                Stimulus: stimulus,
                TenantId: bookmark.TenantId ?? string.Empty));
        }
    }

    /// <inheritdoc />
    public async Task UnbindBookmarksAsync(IEnumerable<StoredBookmark> bookmarks, CancellationToken cancellationToken = default)
    {
        var relevant = bookmarks.Where(b => b.Name == ActivityTypeName).ToList();

        if (relevant.Count == 0)
        {
            return;
        }

        await _syncLock.WaitAsync(cancellationToken);

        try
        {
            foreach (var bookmark in relevant)
            {
                var stimulus = bookmark.GetPayload<NatsMessageReceivedStimulus>();

                if (_subscribers.TryGetValue(stimulus.ConnectionName, out var subscriber))
                {
                    await subscriber.UnbindBookmarksAsync([bookmark.Id]);
                }
            }
        }
        finally
        {
            _syncLock.Release();
        }
    }

    /// <inheritdoc />
    public async Task UnbindTenantAsync(string tenantId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await _syncLock.WaitAsync(cancellationToken);

        try
        {
            // Only the departing tenant's bindings are removed. Subscribers stay alive because other
            // tenants may still rely on them; unused subscriptions are released by the subscriber itself.
            foreach (var subscriber in _subscribers.Values)
            {
                await subscriber.UnbindTenantAsync(tenantId);
            }
        }
        finally
        {
            _syncLock.Release();
        }
    }

    private async Task<NatsSubscriber?> GetOrCreateSubscriberAsync(string connectionName, CancellationToken cancellationToken)
    {
        if (_subscribers.TryGetValue(connectionName, out var existing))
        {
            return existing;
        }

        await _subscriberCreationLock.WaitAsync(cancellationToken);

        try
        {
            if (_subscribers.TryGetValue(connectionName, out existing))
            {
                return existing;
            }

            var connection = await _connectionFactory.CreateConnectionAsync(connectionName, cancellationToken);

            var subscriberLogger = _loggerFactory.CreateLogger<NatsSubscriber>();
            var subscriber = new NatsSubscriber(
                connectionName: connectionName,
                connection: connection,
                scopeFactory: _scopeFactory,
                logger: subscriberLogger);

            _subscribers[connectionName] = subscriber;

            return subscriber;
        }
        finally
        {
            _subscriberCreationLock.Release();
        }
    }
}
