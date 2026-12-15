using Elsa.Extensions;
using Elsa.Mediator.Contracts;
using Elsa.Workflows.Notifications;
using Elsa.Workflows.Runtime.Options;
using JetBrains.Annotations;
using Microsoft.Extensions.Options;

namespace Elsa.Workflows.Runtime.Handlers;

/// <summary>
/// Captures the execution state of an activity when it completes.
/// </summary>
[UsedImplicitly]
public class CaptureActivityExecutionState(IOptions<ExecutionLogRecordingOptions> recordingOptions) : INotificationHandler<ActivityCompleted>
{
    public async Task HandleAsync(ActivityCompleted notification, CancellationToken cancellationToken)
    {
        // Skip the mapping and serialization cost when the record will never be persisted.
        if (!recordingOptions.Value.IsActivityExecutionRecordingEnabled)
            return;

        var context = notification.ActivityExecutionContext;
        await context.CaptureActivityExecutionRecordAsync();
    }
}
