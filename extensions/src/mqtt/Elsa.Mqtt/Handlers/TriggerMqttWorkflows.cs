using Elsa.Common.Multitenancy;
using Elsa.Mediator.Contracts;
using Elsa.Mqtt.Activities;
using Elsa.Mqtt.Models;
using Elsa.Mqtt.Notifications;
using Elsa.Mqtt.Options;
using Elsa.Mqtt.Utilities;
using Elsa.Tenants.Options;
using Elsa.Workflows.Helpers;
using Elsa.Workflows.Runtime;
using Elsa.Workflows.Runtime.Filters;
using Elsa.Workflows.Runtime.Options;
using JetBrains.Annotations;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Elsa.Mqtt.Handlers;

/// <summary>
/// Handles <see cref="MqttMessageReceivedNotification"/> and invokes matching workflow triggers and bookmarks.
/// </summary>
[UsedImplicitly]
internal class TriggerMqttWorkflows(
    ITriggerInvoker triggerInvoker,
    IBookmarkQueue bookmarkQueue,
    ITenantAccessor tenantAccessor,
    IOptions<MqttOptions> options,
    ILogger<TriggerMqttWorkflows> logger,
    IOptions<TenantsOptions>? tenantsOptions = null,
    ITenantService? tenantService = null,
    ITriggerStore? triggerStore = null) :
    INotificationHandler<MqttMessageReceivedNotification>
{
    private static readonly string ActivityTypeName = ActivityTypeNameHelper.GenerateTypeName<MqttMessageReceived>();
    private long _lastUnmappedWarningTicks;
    private const long UnmappedWarningIntervalMs = 30_000;

    public async Task HandleAsync(MqttMessageReceivedNotification notification, CancellationToken cancellationToken)
    {
        var subscriber = notification.Subscriber;
        var transportMessage = notification.TransportMessage;
        var topic = transportMessage.Topic;

        var input = new Dictionary<string, object>
        {
            [MqttMessageReceived.InputKey] = transportMessage
        };

        var matchingTriggers = subscriber.TriggerBindings.Values
            .Where(b => b.Stimulus.Topics.Any(filter => MqttTopicMatcher.IsMatch(filter, topic)))
            .ToList();

        var matchingBookmarks = subscriber.BookmarkBindings.Values
            .Where(b => b.Stimulus.Topics.Any(filter => MqttTopicMatcher.IsMatch(filter, topic)))
            .ToList();

        var matchingTenantIds = matchingTriggers.Select(b => b.TenantId).Concat(matchingBookmarks.Select(b => b.TenantId)).ToList();
        var tenancyEnabled = tenantsOptions?.Value.IsEnabled == true;
        var owner = MqttTenantDelivery.ResolveOwner(
            topic,
            matchingTenantIds,
            options.Value.TopicTenantMappings,
            tenancyEnabled,
            options.Value.AllowUnmappedSoleListener);

        if (owner == null && (matchingTriggers.Count > 0 || matchingBookmarks.Count > 0))
        {
            if (tenancyEnabled && !options.Value.AllowUnmappedSoleListener && !HasMapping(topic))
                WarnUnmapped(topic);
            else
            {
                var tenants = matchingTenantIds
                    .Select(MqttTenantDelivery.Normalize)
                    .Distinct(StringComparer.Ordinal);
                logger.LogWarning(
                    "MQTT message on topic {Topic} was not delivered because bindings from more than one tenant matched and TopicTenantMappings did not name a single owner. Tenants: {TenantIds}",
                    topic,
                    string.Join(", ", tenants));
            }

            return;
        }

        var hasShared = matchingTriggers.Any(b => MqttTenantDelivery.IsShared(b.TenantId))
            || matchingBookmarks.Any(b => MqttTenantDelivery.IsShared(b.TenantId));
        Tenant? sharedDeliveryTenant = null;
        if (hasShared)
            sharedDeliveryTenant = await ResolveActiveDeliveryTenantAsync(owner, cancellationToken);

        foreach (var binding in matchingTriggers.Where(b => MqttTenantDelivery.BelongsToTenant(b.TenantId, owner)))
        {
            Tenant? bound;
            if (MqttTenantDelivery.IsShared(binding.TenantId))
            {
                if (sharedDeliveryTenant == null)
                    continue;
                if (!await SharedTriggerIsVisibleAsync(binding.TriggerId, sharedDeliveryTenant, cancellationToken))
                    continue;
                bound = sharedDeliveryTenant;
            }
            else
                bound = binding.Tenant;

            using (MqttTenantDelivery.RestoreIfNeeded(tenantAccessor, bound))
            {
                await triggerInvoker.InvokeAsync(new InvokeTriggerRequest
                {
                    Workflow = binding.Workflow,
                    ActivityId = binding.TriggerActivityId,
                    Input = input,
                }, cancellationToken);
            }
        }

        foreach (var binding in matchingBookmarks.Where(b => MqttTenantDelivery.BelongsToTenant(b.TenantId, owner)))
        {
            Tenant? bound;
            if (MqttTenantDelivery.IsShared(binding.TenantId))
            {
                if (sharedDeliveryTenant == null)
                    continue;
                bound = sharedDeliveryTenant;
            }
            else
                bound = binding.Tenant;

            using (MqttTenantDelivery.RestoreIfNeeded(tenantAccessor, bound))
            {
                await bookmarkQueue.EnqueueAsync(new NewBookmarkQueueItem
                {
                    WorkflowInstanceId = binding.WorkflowInstanceId,
                    BookmarkId = binding.BookmarkId,
                    Options = new ResumeBookmarkOptions
                    {
                        Input = input,
                    },
                    ActivityTypeName = ActivityTypeName,
                }, cancellationToken);
            }
        }
    }

    private bool HasMapping(string topic) =>
        options.Value.TopicTenantMappings.Keys.Any(filter => MqttTopicMatcher.IsMatch(filter, topic));

    private void WarnUnmapped(string topic)
    {
        var now = Environment.TickCount64;
        var last = Interlocked.Read(ref _lastUnmappedWarningTicks);
        if (last != 0 && now - last < UnmappedWarningIntervalMs)
            return;

        Interlocked.Exchange(ref _lastUnmappedWarningTicks, now);
        logger.LogWarning(
            "MQTT message on topic {Topic} was not delivered because tenancy is enabled and TopicTenantMappings does not name an owner. Configure MqttOptions.TopicTenantMappings for this topic, or set MqttOptions.AllowUnmappedSoleListener to true.",
            topic);
    }

    private async Task<Tenant?> ResolveActiveDeliveryTenantAsync(string? owner, CancellationToken cancellationToken)
    {
        if (MqttTenantDelivery.IsShared(owner) || tenantService == null)
            return null;

        return await tenantService.FindAsync(owner ?? string.Empty, cancellationToken);
    }

    private async Task<bool> SharedTriggerIsVisibleAsync(string triggerId, Tenant deliveryTenant, CancellationToken cancellationToken)
    {
        if (triggerStore == null)
            return true;

        using (MqttTenantDelivery.RestoreIfNeeded(tenantAccessor, deliveryTenant))
        {
            var found = await triggerStore.FindAsync(new TriggerFilter { Id = triggerId }, cancellationToken);
            return found != null;
        }
    }
}
