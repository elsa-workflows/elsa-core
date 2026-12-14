using Elsa.Extensions;
using Elsa.Mediator.Contracts;
using Elsa.Workflows.Runtime.Entities;
using Elsa.Workflows.Runtime.Notifications;
using Elsa.Workflows.Runtime.Options;
using Microsoft.Extensions.Options;

namespace Elsa.Workflows.Runtime;

/// <summary>
/// This implementation saves <see cref="ActivityExecutionRecord"/> directly through the store.
/// </summary>
public class StoreActivityExecutionLogSink(
    IActivityExecutionStore activityExecutionStore,
    INotificationSender notificationSender,
    IOptions<ExecutionLogRecordingOptions> recordingOptions)
    : ILogRecordSink<ActivityExecutionRecord>
{
    /// <inheritdoc />
    public async Task PersistExecutionLogsAsync(WorkflowExecutionContext context, CancellationToken cancellationToken = default)
    {
        
        // Select tainted activity execution contexts to avoid saving untainted ones multiple times.
        if (!recordingOptions.Value.IsActivityExecutionRecordingEnabled)
            return;

        var activityExecutionContexts = context.ActivityExecutionContexts.Where(x => x.IsDirty).ToList();

        if (activityExecutionContexts.Count == 0)
            return;

        var records = await Task.WhenAll(activityExecutionContexts.Select(x => x.GetOrMapCapturedActivityExecutionRecordAsync()));
        await activityExecutionStore.SaveManyAsync(records, cancellationToken);
        // DefaultCommitStateHandler clears taint after the commit transaction succeeds.
        await notificationSender.SendAsync(new ActivityExecutionLogUpdated(context, records), cancellationToken);
    }
}