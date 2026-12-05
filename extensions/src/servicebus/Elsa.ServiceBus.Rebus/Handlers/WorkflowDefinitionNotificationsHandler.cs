using Elsa.Mediator.Contracts;
using Elsa.ServiceBus.Rebus.Messages;
using Elsa.ServiceBus.Rebus.Services;
using Elsa.Workflows.Management.Notifications;
using JetBrains.Annotations;

namespace Elsa.ServiceBus.Rebus.Handlers;

/// <summary>
/// Broadcasts workflow definition notifications to the other instances of the shell.
/// </summary>
[UsedImplicitly]
public class WorkflowDefinitionNotificationsHandler(RebusBroadcastBus broadcastBus) : INotificationHandler<WorkflowDefinitionPublished>
{
    /// <inheritdoc />
    public Task HandleAsync(WorkflowDefinitionPublished notification, CancellationToken cancellationToken)
    {
        var definition = notification.WorkflowDefinition;
        return broadcastBus.PublishAsync(new WorkflowDefinitionPublishedMessage(definition.Id, definition.Options.UsableAsActivity.GetValueOrDefault()), cancellationToken);
    }
}
