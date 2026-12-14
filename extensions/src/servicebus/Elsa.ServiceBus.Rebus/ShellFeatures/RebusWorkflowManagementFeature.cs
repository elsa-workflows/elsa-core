using CShells.Features;
using Elsa.ServiceBus.Rebus.Extensions;
using Elsa.ServiceBus.Rebus.Handlers;
using Elsa.ServiceBus.Rebus.Messages;
using Elsa.Workflows.Management.ShellFeatures;
using JetBrains.Annotations;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.ServiceBus.Rebus.ShellFeatures;

/// <summary>
/// Shell feature that tells the other instances of the shell, over the Rebus broadcast bus, when a workflow definition is published.
/// </summary>
[ShellFeature(
    DisplayName = "Rebus Workflow Management",
    Description = "Broadcasts workflow definition updates to every instance of the shell",
    DependsOn = [typeof(WorkflowManagementFeature), typeof(RebusFeature)])]
[UsedImplicitly]
public class RebusWorkflowManagementFeature : IShellFeature
{
    /// <inheritdoc />
    public void ConfigureServices(IServiceCollection services)
    {
        services.AddRebusBroadcastHandler<WorkflowDefinitionPublishedMessage, WorkflowDefinitionPublishedHandler>();
        services.AddNotificationHandlersFrom(GetType());
    }
}
