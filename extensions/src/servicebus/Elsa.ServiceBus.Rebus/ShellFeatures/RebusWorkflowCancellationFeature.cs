using CShells.Features;
using Elsa.ServiceBus.Rebus.Handlers;
using Elsa.ServiceBus.Rebus.Services;
using Elsa.Workflows.Runtime;
using Elsa.Workflows.Runtime.ShellFeatures;
using JetBrains.Annotations;
using Microsoft.Extensions.DependencyInjection;
using Rebus.ServiceProvider;

namespace Elsa.ServiceBus.Rebus.ShellFeatures;

/// <summary>
/// Shell feature that dispatches workflow cancellations to the Rebus work queue, where exactly one instance of the shell handles each request.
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

        // This feature depends on the runtime feature, so its registration comes later and wins.
        services.AddScoped<IWorkflowCancellationDispatcher, RebusWorkflowCancellationDispatcher>();
    }
}
