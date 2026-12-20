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

        var triggerFilter = new Workflows.Runtime.Filters.TriggerFilter { Name = ActivityTypeName };
        var bookmarkFilter = new Workflows.Runtime.Filters.BookmarkFilter { Name = ActivityTypeName };

        var triggers = await triggerStore.FindManyAsync(triggerFilter, cancellationToken);
        var bookmarks = await bookmarkStore.FindManyAsync(bookmarkFilter, cancellationToken);

        await BindTriggersAsync(triggers, cancellationToken);
        await BindBookmarksAsync(bookmarks, cancellationToken);
    }

    /// <inheritdoc />
    public async Task BindTriggersAsync(IEnumerable<StoredTrigger> triggers, CancellationToken cancellationToken = default)
    {
        var relevant = triggers.Where(t => t.Name == ActivityTypeName).ToList();

        if (relevant.Count == 0)
        {
            return;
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

        foreach (var trigger in relevant)
        {
            var stimulus = trigger.GetPayload<NatsMessageReceivedStimulus>();

            if (_subscribers.TryGetValue(stimulus.ConnectionName, out var subscriber))
            {
                await subscriber.UnbindTriggersAsync([trigger.Id]);
            }
        }
    }

    /// <inheritdoc />
    public async Task BindBookmarksAsync(IEnumerable<StoredBookmark> bookmarks, CancellationToken cancellationToken = default)
    {
        var relevant = bookmarks.Where(b => b.Name == ActivityTypeName).ToList();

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

        foreach (var bookmark in relevant)
        {
            var stimulus = bookmark.GetPayload<NatsMessageReceivedStimulus>();

            if (_subscribers.TryGetValue(stimulus.ConnectionName, out var subscriber))
            {
                await subscriber.UnbindBookmarksAsync([bookmark.Id]);
            }
        }
    }

    /// <inheritdoc />
    public async Task UnbindTenantAsync(string tenantId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        // Only the departing tenant's bindings are removed. Subscribers stay alive because other
        // tenants may still rely on them; unused subscriptions are released by the subscriber itself.
        foreach (var subscriber in _subscribers.Values)
        {
            await subscriber.UnbindTenantAsync(tenantId);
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
