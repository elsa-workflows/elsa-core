using System.Collections.Concurrent;
using Elsa.Common.Multitenancy;
using Elsa.Extensions;
using Elsa.Mqtt.Contracts;
using Elsa.Mqtt.Models;
using Elsa.Mqtt.Options;
using Elsa.Mqtt.Stimuli;
using Elsa.Mqtt.Utilities;
using Elsa.Tenants.Options;
using Elsa.Workflows.Helpers;
using Elsa.Workflows.Management;
using Elsa.Workflows.Runtime.Entities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Elsa.Mqtt.Services;

/// <summary>
/// Singleton service that manages one <see cref="MqttSubscriber"/> per named MQTT connection
/// and keeps trigger/bookmark bindings in sync with registered workflows.
/// </summary>
internal class MqttSubscriberManager : IMqttSubscriberManager, IAsyncDisposable, IDisposable
{
    private static readonly string ActivityTypeName = ActivityTypeNameHelper.GenerateTypeName<Activities.MqttMessageReceived>();
    
    private readonly MqttOptions _options;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILoggerFactory _loggerFactory;
    private readonly ILogger<MqttSubscriberManager> _logger;
    private readonly IMqttClientFactory _mqttClientFactory;
    private readonly ITenantAccessor? _tenantAccessor;
    private readonly ITenantFinder? _tenantFinder;
    private readonly bool _tenancyEnabled;
    private readonly ConcurrentDictionary<string, MqttSubscriber> _subscribers = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _subscriberCreationLock = new(1, 1);
    private int _disposed;

    public MqttSubscriberManager(
        IOptions<MqttOptions> options,
        IServiceScopeFactory scopeFactory,
        ILoggerFactory loggerFactory,
        ILogger<MqttSubscriberManager> logger,
        IMqttClientFactory mqttClientFactory,
        ITenantAccessor? tenantAccessor = null,
        ITenantFinder? tenantFinder = null,
        IOptions<TenantsOptions>? tenantsOptions = null)
    {
        _options = options.Value;
        _scopeFactory = scopeFactory;
        _loggerFactory = loggerFactory;
        _logger = logger;
        _mqttClientFactory = mqttClientFactory;
        _tenantAccessor = tenantAccessor;
        _tenantFinder = tenantFinder;
        _tenancyEnabled = tenantsOptions?.Value.IsEnabled == true;
    }

    /// <inheritdoc/>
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

    /// <inheritdoc/>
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
            var stimulus = trigger.GetPayload<MqttMessageReceivedStimulus>();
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

            await subscriber.BindTriggerAsync(new MqttTriggerBinding(workflow, trigger.Id, trigger.ActivityId, stimulus)
            {
                Tenant = await ResolveBindingTenantAsync(trigger.TenantId, cancellationToken)
            });
        }
    }

    /// <inheritdoc/>
    public async Task UnbindTriggersAsync(IEnumerable<StoredTrigger> triggers, CancellationToken cancellationToken = default)
    {
        var relevant = triggers.Where(t => t.Name == ActivityTypeName).ToList();

        foreach (var trigger in relevant)
        {
            var stimulus = trigger.GetPayload<MqttMessageReceivedStimulus>();

            if (_subscribers.TryGetValue(stimulus.ConnectionName, out var subscriber))
            {
                await subscriber.UnbindTriggersAsync([trigger.Id]);
            }
        }
    }

    /// <inheritdoc/>
    public async Task BindBookmarksAsync(IEnumerable<StoredBookmark> bookmarks, CancellationToken cancellationToken = default)
    {
        var relevant = bookmarks.Where(b => b.Name == ActivityTypeName).ToList();

        foreach (var bookmark in relevant)
        {
            var stimulus = bookmark.GetPayload<MqttMessageReceivedStimulus>();
            var subscriber = _subscribers.TryGetValue(stimulus.ConnectionName, out var existing)
                ? existing
                : await GetOrCreateSubscriberAsync(stimulus.ConnectionName, cancellationToken);

            if (subscriber == null)
            {
                continue;
            }

            await subscriber.BindBookmarkAsync(new MqttBookmarkBinding(
                WorkflowInstanceId: bookmark.WorkflowInstanceId,
                CorrelationId: bookmark.CorrelationId,
                BookmarkId: bookmark.Id,
                Stimulus: stimulus)
            {
                Tenant = await ResolveBindingTenantAsync(bookmark.TenantId, cancellationToken)
            });
        }
    }

    /// <inheritdoc/>
    public async Task UnbindBookmarksAsync(IEnumerable<StoredBookmark> bookmarks, CancellationToken cancellationToken = default)
    {
        var relevant = bookmarks.Where(b => b.Name == ActivityTypeName).ToList();

        foreach (var bookmark in relevant)
        {
            var stimulus = bookmark.GetPayload<MqttMessageReceivedStimulus>();

            if (_subscribers.TryGetValue(stimulus.ConnectionName, out var subscriber))
            {
                await subscriber.UnbindBookmarksAsync([bookmark.Id]);
            }
        }
    }

    /// <inheritdoc/>
    public async Task StopAllAsync(CancellationToken cancellationToken = default)
    {
        await _subscriberCreationLock.WaitAsync(cancellationToken);

        try
        {
            foreach (var subscriber in _subscribers.Values)
            {
                subscriber.Dispose();
            }

            _subscribers.Clear();
        }
        finally
        {
            _subscriberCreationLock.Release();
        }
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        DisposeAsync().AsTask().GetAwaiter().GetResult();
        GC.SuppressFinalize(this);
    }

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        await StopAllAsync();
        _subscriberCreationLock.Dispose();
    }

    /// <inheritdoc/>
    public async Task StopCurrentTenantBindingsAsync(CancellationToken cancellationToken = default)
    {
        var tenantId = CurrentTenantId();

        // Drop every binding for this tenant first so a later broker call cannot leave
        // leftovers that would be restored on reconnect. Then refresh subscriptions.
        foreach (var subscriber in _subscribers.Values)
        {
            var triggerIds = subscriber.TriggerBindings
                .Where(pair => MqttTenantDelivery.BindingBelongsToStoppingTenant(pair.Value.TenantId, tenantId))
                .Select(pair => pair.Key)
                .ToList();
            var bookmarkIds = subscriber.BookmarkBindings
                .Where(pair => MqttTenantDelivery.BindingBelongsToStoppingTenant(pair.Value.TenantId, tenantId))
                .Select(pair => pair.Key)
                .ToList();

            subscriber.RemoveTriggerBindings(triggerIds);
            subscriber.RemoveBookmarkBindings(bookmarkIds);
        }

        foreach (var subscriber in _subscribers.Values)
        {
            try
            {
                await subscriber.RefreshSubscriptionsAsync();
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex,
                    "Failed to update MQTT subscriptions on connection '{Connection}' after removing tenant bindings.",
                    subscriber.ConnectionName);
            }
        }
    }

    private string? CurrentTenantId() => _tenantAccessor?.TenantId;

    private async Task<Tenant?> ResolveBindingTenantAsync(string? storedTenantId, CancellationToken cancellationToken)
    {
        var ownerId = MqttTenantDelivery.OwnerTenantId(storedTenantId, _tenantAccessor?.TenantId, _tenancyEnabled);

        if (string.Equals(MqttTenantDelivery.Normalize(_tenantAccessor?.TenantId), ownerId, StringComparison.Ordinal))
            return _tenantAccessor?.Tenant ?? Tenant.Default;

        if (string.IsNullOrEmpty(ownerId))
            return Tenant.Default;

        if (_tenantFinder != null)
        {
            var found = await _tenantFinder.FindByIdAsync(ownerId, cancellationToken);
            if (found != null)
                return found;
        }

        return new Tenant { Id = ownerId, Name = ownerId };
    }

    private async Task<MqttSubscriber?> GetOrCreateSubscriberAsync(string connectionName, CancellationToken cancellationToken)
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

            var mqttClient = await _mqttClientFactory.CreateClientAsync(connectionName, cancellationToken);

            var subscriberLogger = _loggerFactory.CreateLogger<MqttSubscriber>();
            var subscriber = new MqttSubscriber(
                connectionName: connectionName,
                mqttClient: mqttClient,
                scopeFactory: _scopeFactory,
                logger: subscriberLogger,
                maxReconnectAttempts: _options.MaxReconnectAttempts,
                reconnectBaseDelay: _options.ReconnectBaseDelay,
                reconnectAsync: ct => _mqttClientFactory.CreateClientAsync(connectionName, ct));

            _subscribers[connectionName] = subscriber;

            return subscriber;
        }
        finally
        {
            _subscriberCreationLock.Release();
        }
    }
}
