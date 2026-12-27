using Elsa.ServiceBus.Rebus.Messages;
using Elsa.Workflows.Runtime;
using JetBrains.Annotations;
using Microsoft.Extensions.Logging;
using Rebus.Handlers;

namespace Elsa.ServiceBus.Rebus.Handlers;

/// <summary>
/// Cancels this instance's in-memory run of a workflow instance that another instance cancelled.
/// </summary>
/// <remarks>
/// The run is found in the execution-cycle registry, and cancelled the same way a forced drain cancels it: the workflow
/// execution context is cancelled, so the run stops scheduling activities and its own commits record it as cancelled. This
/// handler never persists or restores anything; <see cref="CancelWorkflowHandler"/> persists the cancellation from the work
/// queue. An instance that is not running the workflow instance has nothing to do.
/// </remarks>
[UsedImplicitly]
public class CancelRunningWorkflowHandler(IExecutionCycleRegistry executionCycles, ILogger<CancelRunningWorkflowHandler> logger) : IHandleMessages<CancelRunningWorkflowMessage>
{
    /// <inheritdoc />
    public Task Handle(CancelRunningWorkflowMessage message)
    {
        var cancelled = 0;
        foreach (var cycle in executionCycles.ListActiveCycles())
        {
            if (cycle.WorkflowInstanceId == message.WorkflowInstanceId && cycle.TryCancel())
                cancelled++;
        }

        if (cancelled == 0)
            logger.LogDebug("Workflow instance {WorkflowInstanceId} is not running on this instance. Nothing to cancel.", message.WorkflowInstanceId);
        else
            logger.LogInformation("Cancelled the run of workflow instance {WorkflowInstanceId} on this instance.", message.WorkflowInstanceId);

        return Task.CompletedTask;
    }
}
