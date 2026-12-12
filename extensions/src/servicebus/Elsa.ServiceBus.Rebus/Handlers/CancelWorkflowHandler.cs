using Elsa.Common;
using Elsa.Common.DistributedHosting;
using Elsa.ServiceBus.Rebus.Messages;
using Elsa.ServiceBus.Rebus.Services;
using Elsa.Workflows;
using Elsa.Workflows.Management;
using Elsa.Workflows.Management.Filters;
using Elsa.Workflows.Runtime;
using Elsa.Workflows.Runtime.Requests;
using JetBrains.Annotations;
using Medallion.Threading;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Rebus.Handlers;

namespace Elsa.ServiceBus.Rebus.Handlers;

/// <summary>
/// Handles a <see cref="DispatchCancelWorkflowRequest"/> from the work queue by cancelling the workflow instance.
/// </summary>
/// <remarks>
/// Exactly one instance receives each request. Delivery is at-least-once, so a redelivered request finds the workflow instance
/// already finished, which cancelling treats as nothing to do and does not throw. A genuine failure restores the Cancelling
/// mark and rethrows, so Rebus retries the request and finally moves it to the error queue, which can be replayed.
/// <para>
/// Before cancelling, the handler broadcasts a <see cref="CancelRunningWorkflowMessage"/>, so an instance that is running the
/// workflow instance stops the run in memory (see <see cref="CancelRunningWorkflowHandler"/>). The broadcast is best effort:
/// if it cannot be published, the failure is logged and the cancellation is still persisted.
/// </para>
/// <para>
/// The cancellation is persisted under the per-workflow-instance lock that the distributed workflow runtime holds for a whole
/// execution burst, through its final commit. The persist therefore waits for a run that is still going to finish and commit
/// first, and then cancels from what that run left behind, so the run's commits cannot overwrite Cancelled. This holds even if
/// the broadcast signal never reaches the running instance. It relies on the distributed workflow runtime: the local runtime
/// takes no such lock, and then the lock only serializes cancellations. The lock is acquired before the workflow client
/// cancels, and the client does not take it itself. If the workflow instance is already <see cref="WorkflowStatus.Finished"/>,
/// the handler returns without waiting for the lock or cancelling, and logs that at Debug.
/// </para>
/// </remarks>
[UsedImplicitly]
public class CancelWorkflowHandler(
    IWorkflowRuntime workflowRuntime,
    IWorkflowInstanceStore workflowInstanceStore,
    ISystemClock systemClock,
    RebusBroadcastBus broadcastBus,
    IDistributedLockProvider distributedLockProvider,
    IOptions<DistributedLockingOptions> distributedLockingOptions,
    ILogger<CancelWorkflowHandler> logger) : IHandleMessages<DispatchCancelWorkflowRequest>
{
    /// <inheritdoc />
    public async Task Handle(DispatchCancelWorkflowRequest request)
    {
        await SignalRunningInstanceAsync(request.WorkflowInstanceId);

        try
        {
            if (await IsAlreadyFinishedAsync(request.WorkflowInstanceId))
                return;

            // The key and provider are the ones the distributed workflow runtime uses around a run.
            await using var runLock = await distributedLockProvider.AcquireLockAsync(
                WorkflowInstanceLock.GetKey(request.WorkflowInstanceId),
                distributedLockingOptions.Value.LockAcquisitionTimeout);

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

    private async Task<bool> IsAlreadyFinishedAsync(string workflowInstanceId)
    {
        var instance = await workflowInstanceStore.FindAsync(new WorkflowInstanceFilter { Id = workflowInstanceId });
        if (instance is not { Status: WorkflowStatus.Finished })
            return false;

        logger.LogDebug(
            "Workflow instance {WorkflowInstanceId} is already {Status} ({SubStatus}). Skipping cancellation.",
            workflowInstanceId,
            instance.Status,
            instance.SubStatus);
        return true;
    }

    private async Task SignalRunningInstanceAsync(string workflowInstanceId)
    {
        try
        {
            await broadcastBus.PublishAsync(new CancelRunningWorkflowMessage(workflowInstanceId));
        }
        catch (Exception exception)
        {
            logger.LogWarning(
                exception,
                "Could not broadcast the cancellation of workflow instance {WorkflowInstanceId}. An instance that is running it is not told to stop the run.",
                workflowInstanceId);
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
