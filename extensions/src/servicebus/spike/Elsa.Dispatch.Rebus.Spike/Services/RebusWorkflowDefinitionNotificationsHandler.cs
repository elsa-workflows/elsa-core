using Elsa.Common.Multitenancy;
using Elsa.Dispatch.Rebus.Spike.Messages;
using Elsa.Mediator.Contracts;
using Elsa.Workflows.Management.Notifications;
using Rebus.ServiceProvider;

namespace Elsa.Dispatch.Rebus.Spike.Services;

public sealed class RebusWorkflowDefinitionNotificationsHandler(IBusRegistry buses, ITenantAccessor tenantAccessor) :
    INotificationHandler<WorkflowDefinitionPublished>
{
    public async Task HandleAsync(WorkflowDefinitionPublished notification, CancellationToken cancellationToken)
    {
        if (AmbientBroadcastScope.IsConsuming)
            return;

        var definition = notification.WorkflowDefinition;
        await buses.GetBus(RebusBusKeys.Broadcast).Publish(
            new WorkflowDefinitionPublishedMessage(definition.Id, definition.Options.UsableAsActivity.GetValueOrDefault()),
            TenantHeaderScope.OutgoingHeaders(tenantAccessor));
    }
}
