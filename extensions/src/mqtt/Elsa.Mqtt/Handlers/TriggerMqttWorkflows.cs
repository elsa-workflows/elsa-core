using Elsa.Common.Multitenancy;
using Elsa.Mediator.Contracts;
using Elsa.Mqtt.Activities;
using Elsa.Mqtt.Models;
using Elsa.Mqtt.Notifications;
using Elsa.Mqtt.Options;
using Elsa.Mqtt.Utilities;
using Elsa.Workflows.Helpers;
using Elsa.Workflows.Runtime;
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
    ILogger<TriggerMqttWorkflows> logger) :
    INotificationHandler<MqttMessageReceivedNotification>
{
    private static readonly string ActivityTypeName = ActivityTypeNameHelper.GenerateTypeName<MqttMessageReceived>();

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
        var owner = MqttTenantDelivery.ResolveOwner(
            topic,
            matchingTenantIds,
            options.Value.TopicTenantMappings);

        if (owner == null && (matchingTriggers.Count > 0 || matchingBookmarks.Count > 0))
        {
            var tenants = matchingTenantIds
                .Select(MqttTenantDelivery.Normalize)
                .Distinct(StringComparer.Ordinal);
            logger.LogWarning(
                "MQTT message on topic {Topic} was not delivered because bindings from more than one tenant matched and TopicTenantMappings did not name a single owner. Tenants: {TenantIds}",
                topic,
                string.Join(", ", tenants));
            return;
        }

        foreach (var binding in matchingTriggers.Where(b => MqttTenantDelivery.BelongsToTenant(b.TenantId, owner)))
        {
            using var tenantCtx = MqttTenantDelivery.RestoreIfNeeded(tenantAccessor, binding.Tenant);

            await triggerInvoker.InvokeAsync(new InvokeTriggerRequest
            {
                Workflow = binding.Workflow,
                ActivityId = binding.TriggerActivityId,
                Input = input,
            }, cancellationToken);
        }

        foreach (var binding in matchingBookmarks.Where(b => MqttTenantDelivery.BelongsToTenant(b.TenantId, owner)))
        {
            using var tenantCtx = MqttTenantDelivery.RestoreIfNeeded(tenantAccessor, binding.Tenant);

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
