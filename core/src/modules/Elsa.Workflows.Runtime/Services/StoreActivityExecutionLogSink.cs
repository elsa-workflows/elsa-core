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
    /// <summary>
    /// Creates the sink with recording enabled. Prefer the constructor that accepts
    /// <see cref="IOptions{ExecutionLogRecordingOptions}"/> so recording can be controlled through configuration.
    /// </summary>
    [Obsolete("Use the constructor that accepts IOptions<ExecutionLogRecordingOptions>; this overload always enables recording.")]
    public StoreActivityExecutionLogSink(IActivityExecutionStore activityExecutionStore, INotificationSender notificationSender)
        : this(activityExecutionStore, notificationSender, Microsoft.Extensions.Options.Options.Create(new ExecutionLogRecordingOptions()))
    {
    }

    /// <inheritdoc />
    public async Task PersistExecutionLogsAsync(WorkflowExecutionContext context, CancellationToken cancellationToken = default)
    {
        if (!recordingOptions.Value.IsActivityExecutionRecordingEnabled)
            return;

        // Select tainted activity execution contexts to avoid saving untainted ones multiple times.
        var activityExecutionContexts = context.ActivityExecutionContexts.Where(x => x.IsDirty).ToList();

        if (activityExecutionContexts.Count == 0)
            return;

        var records = await Task.WhenAll(activityExecutionContexts.Select(x => x.GetOrMapCapturedActivityExecutionRecordAsync()));
        await activityExecutionStore.SaveManyAsync(records, cancellationToken);
        // DefaultCommitStateHandler clears taint after the commit transaction succeeds.
        await notificationSender.SendAsync(new ActivityExecutionLogUpdated(context, records), cancellationToken);
    }
}