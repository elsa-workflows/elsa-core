using Elsa.Common;
using Elsa.Workflows;
using Elsa.Workflows.Management;
using Elsa.Workflows.Runtime;
using Elsa.Workflows.Runtime.Requests;
using JetBrains.Annotations;
using Microsoft.Extensions.Logging;
using Rebus.Handlers;

namespace Elsa.ServiceBus.Rebus.Handlers;

/// <summary>
/// Handles a broadcast <see cref="DispatchCancelWorkflowRequest"/> by cancelling the workflow instance.
/// </summary>
/// <remarks>
/// The request reaches every instance of the shell. Cancelling is idempotent and the runtime decides which instance can do it,
/// so an instance that cannot cancel the workflow instance does nothing harmful.
/// </remarks>
[UsedImplicitly]
public class CancelWorkflowHandler(
    IWorkflowRuntime workflowRuntime,
    IWorkflowInstanceStore workflowInstanceStore,
    ISystemClock systemClock,
    ILogger<CancelWorkflowHandler> logger) : IHandleMessages<DispatchCancelWorkflowRequest>
{
    /// <inheritdoc />
    public async Task Handle(DispatchCancelWorkflowRequest request)
    {
        try
        {
            var client = await workflowRuntime.CreateClientAsync(request.WorkflowInstanceId);
            await client.CancelAsync();
        }
        catch (Exception exception)
        {
            // Roll the interim Cancelling mark back, then rethrow so Rebus retries or moves the message to the error queue.
            // A retry cancels from the restored sub-status. The compare-and-swap does nothing if Cancelled was already committed.
            //
            // The row can flicker Cancelling, then the previous sub-status, then Cancelled. That flicker is expected. Do not
            // skip the restore to hide it: a terminal attempt that never reaches Cancelled must not leave the instance stuck
            // in Cancelling.
            await RestoreIfMarkedAsync(request, exception);
            throw;
        }
    }

    private async Task RestoreIfMarkedAsync(DispatchCancelWorkflowRequest request, Exception failure)
    {
        if (request.PreviousSubStatus is not { } previousSubStatus || request.CancellingAt is not { } cancellingAt)
            return;

        try
        {
            var restored = await workflowInstanceStore.TryTransitionSubStatusAsync(
                request.WorkflowInstanceId,
                WorkflowSubStatus.Cancelling,
                cancellingAt,
                previousSubStatus,
                systemClock.UtcNow.TruncateToMilliseconds(),
                CancellationToken.None);

            if (!restored)
            {
                logger.LogDebug(
                    failure,
                    "Cancellation of workflow instance {WorkflowInstanceId} failed, and the Cancelling mark was no longer current.",
                    request.WorkflowInstanceId);
            }
        }
        catch (Exception restoreFailure)
        {
            logger.LogError(
                restoreFailure,
                "Failed to restore workflow instance {WorkflowInstanceId} after cancellation failed.",
                request.WorkflowInstanceId);
        }
    }
}
