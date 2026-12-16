using CShells.Features;
using Elsa.ServiceBus.Rebus.Extensions;
using Elsa.ServiceBus.Rebus.Handlers;
using Elsa.ServiceBus.Rebus.Messages;
using Elsa.ServiceBus.Rebus.Services;
using Elsa.Workflows.Runtime;
using Elsa.Workflows.Runtime.ShellFeatures;
using JetBrains.Annotations;
using Microsoft.Extensions.DependencyInjection;
using Rebus.Config;

namespace Elsa.ServiceBus.Rebus.ShellFeatures;

/// <summary>
/// Shell feature that dispatches workflow cancellations to the Rebus work queue, where exactly one instance of the shell handles each request.
/// That instance also broadcasts the cancellation, so the instance that is running the workflow instance stops the run in memory.
/// </summary>
[ShellFeature(
    DisplayName = "Rebus Workflow Cancellation",
    Description = "Dispatches workflow cancellation requests to the work queue, so one instance handles each request",
    DependsOn = [typeof(WorkflowRuntimeFeature), typeof(RebusFeature)])]
[UsedImplicitly]
public class RebusWorkflowCancellationFeature : IShellFeature
{
    /// <inheritdoc />
    public void ConfigureServices(IServiceCollection services)
    {
        services.AddRebusHandler<CancelWorkflowHandler>();
        services.AddRebusBroadcastHandler<CancelRunningWorkflowMessage, CancelRunningWorkflowHandler>();

        // This feature depends on the runtime feature, so its registration comes later and wins.
        services.AddScoped<IWorkflowCancellationDispatcher, RebusWorkflowCancellationDispatcher>();
    }
}
