using System.Runtime.ExceptionServices;
using Elsa.Mediator.Contracts;
using Elsa.Workflows.CommitStates;
using Elsa.Workflows.Management;
using Elsa.Workflows.Management.Entities;
using Elsa.Workflows.Runtime.Entities;
using Elsa.Workflows.Runtime.Notifications;
using Elsa.Workflows.Runtime.Requests;
using Elsa.Workflows.State;

namespace Elsa.Workflows.Runtime;

public class DefaultCommitStateHandler(
    IWorkflowInstanceManager workflowInstanceManager,
    IBookmarksPersister bookmarkPersister,
    IVariablePersistenceManager variablePersistenceManager,
    IWorkflowCommitTransaction workflowCommitTransaction,
    IWorkflowCommitNotificationBuffer workflowCommitNotificationBuffer,
    INotificationSender notificationSender,
    ILogRecordSink<ActivityExecutionRecord> activityExecutionLogRecordSink,
    ILogRecordSink<WorkflowExecutionLogRecord> workflowExecutionLogRecordSink) : ICommitStateHandler
{
    public async Task CommitAsync(WorkflowExecutionContext workflowExecutionContext, CancellationToken cancellationToken = default)
    {
        var workflowState = workflowInstanceManager.ExtractWorkflowState(workflowExecutionContext);
        await CommitAsync(workflowExecutionContext, workflowState, cancellationToken);
    }

    public async Task CommitAsync(WorkflowExecutionContext workflowExecutionContext, WorkflowState workflowState, CancellationToken cancellationToken = default)
    {
        // No cancellation check here: the state being committed is already extracted, and a cancelled
        // execution token (e.g. a tenant execution-time timeout cancelling an inline child) must not strand
        // the instance in its pre-execution snapshot. Persisting the terminal state is the commit's job;
        // abandoning it halfway is what strands instances.
        WorkflowInstance? workflowInstance = null;
        using var notificationScope = workflowCommitNotificationBuffer.Begin();
        // A partial commit strands the instance (e.g. bookmarks deleted but state not saved), so once started the commit runs to completion.
        await workflowCommitTransaction.ExecuteAsync(async _ =>
        {
            var updateBookmarksRequest = new UpdateBookmarksRequest(workflowExecutionContext, workflowExecutionContext.BookmarksDiff, workflowExecutionContext.CorrelationId);
            await bookmarkPersister.PersistBookmarksAsync(updateBookmarksRequest);
            await activityExecutionLogRecordSink.PersistExecutionLogsAsync(workflowExecutionContext, CancellationToken.None);
            await workflowExecutionLogRecordSink.PersistExecutionLogsAsync(workflowExecutionContext, CancellationToken.None);
            await variablePersistenceManager.SaveVariablesAsync(workflowExecutionContext, CancellationToken.None);
            workflowInstance = await workflowInstanceManager.SaveAsync(workflowState, CancellationToken.None);
        }, CancellationToken.None);

        ClearActivityExecutionContextTaint(workflowExecutionContext);
        workflowExecutionContext.ExecutionLog.Clear();
        workflowExecutionContext.ClearCompletedActivityExecutionContexts();
        ExceptionDispatchInfo? flushException = null;
        try
        {
            await notificationScope.FlushAsync(CancellationToken.None);
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
        {
            flushException = ExceptionDispatchInfo.Capture(ex);
        }

        await workflowExecutionContext.ExecuteDeferredTasksAsync();
        await notificationSender.SendAsync(new WorkflowStateCommitted(workflowExecutionContext, workflowState, workflowInstance!), CancellationToken.None);
        flushException?.Throw();
    }

    private static void ClearActivityExecutionContextTaint(WorkflowExecutionContext workflowExecutionContext)
    {
        foreach (var activityExecutionContext in workflowExecutionContext.ActivityExecutionContexts.Where(x => x.IsDirty))
            activityExecutionContext.ClearTaint();
    }
}