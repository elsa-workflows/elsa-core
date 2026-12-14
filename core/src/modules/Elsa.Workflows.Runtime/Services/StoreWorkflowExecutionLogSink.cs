using Elsa.Mediator.Contracts;
using Elsa.Workflows.Runtime.Entities;
using Elsa.Workflows.Runtime.Notifications;
using Elsa.Workflows.Runtime.Options;
using Open.Linq.AsyncExtensions;
using Microsoft.Extensions.Options;

namespace Elsa.Workflows.Runtime;

/// <summary>
/// This implementation saves <see cref="WorkflowExecutionLogRecord"/> directly through the store.
/// </summary>
public class StoreWorkflowExecutionLogSink(IWorkflowExecutionLogStore store, ILogRecordExtractor<WorkflowExecutionLogRecord> extractor, INotificationSender notificationSender, IOptions<ExecutionLogRecordingOptions> recordingOptions) : ILogRecordSink<WorkflowExecutionLogRecord>
{
    /// <inheritdoc />
    public async Task PersistExecutionLogsAsync(WorkflowExecutionContext context, CancellationToken cancellationToken)
    {
        
        if (!recordingOptions.Value.IsWorkflowExecutionLogRecordingEnabled)
            return;

        var records = await extractor.ExtractLogRecordsAsync(context).ToList();
        
        if(records.Count == 0)
            return;
        
        await store.AddManyAsync(records, cancellationToken);
        await notificationSender.SendAsync(new WorkflowExecutionLogUpdated(context), cancellationToken);
    }
}