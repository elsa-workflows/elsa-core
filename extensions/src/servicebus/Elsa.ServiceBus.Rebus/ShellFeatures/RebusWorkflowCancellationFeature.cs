using CShells.Features;
using Elsa.ServiceBus.Rebus.Extensions;
using Elsa.ServiceBus.Rebus.Handlers;
using Elsa.ServiceBus.Rebus.Services;
using Elsa.Workflows.Runtime;
using Elsa.Workflows.Runtime.Requests;
using Elsa.Workflows.Runtime.ShellFeatures;
using JetBrains.Annotations;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.ServiceBus.Rebus.ShellFeatures;

/// <summary>
/// Shell feature that dispatches workflow cancellations to every instance of the shell over the Rebus broadcast bus.
/// </summary>
[ShellFeature(
    DisplayName = "Rebus Workflow Cancellation",
    Description = "Broadcasts workflow cancellation requests to every instance of the shell",
    DependsOn = [typeof(WorkflowRuntimeFeature), typeof(RebusFeature)])]
[UsedImplicitly]
public class RebusWorkflowCancellationFeature : IShellFeature
{
    /// <inheritdoc />
    public void ConfigureServices(IServiceCollection services)
    {
        services.AddRebusBroadcastHandler<DispatchCancelWorkflowRequest, CancelWorkflowHandler>();

        // This feature depends on the runtime feature, so its registration comes later and wins.
        services.AddScoped<IWorkflowCancellationDispatcher, RebusWorkflowCancellationDispatcher>();
    }
}
