using Elsa.ServiceBus.Rebus.Messages;
using Elsa.Workflows.Management.Contracts;
using JetBrains.Annotations;
using Rebus.Handlers;

namespace Elsa.ServiceBus.Rebus.Handlers;

/// <summary>
/// Updates this instance's activity registry when another instance publishes a workflow definition.
/// </summary>
[UsedImplicitly]
public class WorkflowDefinitionPublishedHandler(IWorkflowDefinitionActivityRegistryUpdater registryUpdater) : IHandleMessages<WorkflowDefinitionPublishedMessage>
{
    /// <inheritdoc />
    public Task Handle(WorkflowDefinitionPublishedMessage message)
    {
        // Once a workflow has been published, it should remain in the activity registry unless no longer being marked as an activity.
        if (message.UsableAsActivity)
            return registryUpdater.AddToRegistry(message.Id);

        registryUpdater.RemoveDefinitionVersionFromRegistry(message.Id);
        return Task.CompletedTask;
    }
}
