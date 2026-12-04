using Elsa.Common.Multitenancy;
using Elsa.Dispatch.Wolverine.Spike.Messages;
using Elsa.Mediator.Contracts;
using Elsa.Workflows.Management.Notifications;
using Wolverine;

namespace Elsa.Dispatch.Wolverine.Spike.Services;

public sealed class WolverineWorkflowDefinitionNotificationsHandler(IMessageBus bus, ITenantAccessor tenantAccessor) :
    INotificationHandler<WorkflowDefinitionPublished>
{
    public async Task HandleAsync(WorkflowDefinitionPublished notification, CancellationToken cancellationToken)
    {
        if (AmbientBroadcastScope.IsConsuming)
            return;

        var definition = notification.WorkflowDefinition;
        await bus.PublishAsync(
            new WorkflowDefinitionPublishedMessage(definition.Id, definition.Options.UsableAsActivity.GetValueOrDefault()),
            TenantHeaderScope.Outgoing(tenantAccessor));
    }
}
