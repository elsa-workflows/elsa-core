using CShells.Features;
using Elsa.ServiceBus.Rebus.Handlers;
using Elsa.ServiceBus.Rebus.Services;
using Elsa.Workflows.Runtime;
using Elsa.Workflows.Runtime.ShellFeatures;
using JetBrains.Annotations;
using Microsoft.Extensions.DependencyInjection;
using Rebus.Config;

namespace Elsa.ServiceBus.Rebus.ShellFeatures;

/// <summary>
/// Shell feature that dispatches workflows to the Rebus work queue, where exactly one instance of the shell runs each one.
/// </summary>
/// <remarks>
/// <see cref="RebusWorkflowDispatcher"/> becomes the inner workflow dispatcher, so the runtime's validating and transactional
/// dispatchers and the workflow dispatch outbox all deliver through the work bus. Pausing the work bus at drain start also
/// pauses dispatched runs. Every dispatcher channel uses the same work queue.
/// </remarks>
[ShellFeature(
    DisplayName = "Rebus Workflow Dispatcher",
    Description = "Dispatches workflows to the work queue, so one instance runs each dispatched workflow",
    DependsOn = [typeof(WorkflowRuntimeFeature), typeof(RebusFeature)])]
[UsedImplicitly]
public class RebusWorkflowDispatcherFeature : IShellFeature
{
    /// <inheritdoc />
    public void ConfigureServices(IServiceCollection services)
    {
        services.AddRebusHandler<DispatchWorkflowRequestHandler>();
        services.AddScoped<RebusWorkflowDispatcher>();

        // This feature depends on the runtime feature, so its registration comes later and wins. The runtime's default
        // dispatcher decorates the inner one, and the workflow dispatch outbox delivers through it.
        services.AddKeyedScoped<IWorkflowDispatcher>(WorkflowDispatcherServiceKeys.Inner, (sp, _) => sp.GetRequiredService<RebusWorkflowDispatcher>());
    }
}
