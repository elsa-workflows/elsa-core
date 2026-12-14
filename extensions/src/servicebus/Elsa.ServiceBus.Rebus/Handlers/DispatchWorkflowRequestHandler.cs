using Elsa.ServiceBus.Rebus.Messages;
using Elsa.Workflows;
using Elsa.Workflows.Runtime;
using Elsa.Workflows.Runtime.Messages;
using Elsa.Workflows.Runtime.Requests;
using JetBrains.Annotations;
using Microsoft.Extensions.Logging;
using Rebus.Handlers;

namespace Elsa.ServiceBus.Rebus.Handlers;

/// <summary>
/// Runs the workflow instances that <c>RebusWorkflowDispatcher</c> sends to the work queue.
/// </summary>
/// <remarks>
/// A port of the MassTransit dispatch consumer. Delivery is at-least-once, so a pending instance is run only if it is still
/// pending and was created by the same delivery; the workflow client decides that under the instance lock. A failure is
/// rethrown, so Rebus retries the message and finally moves it to the work error queue.
/// </remarks>
[UsedImplicitly]
public class DispatchWorkflowRequestHandler(IWorkflowRuntime workflowRuntime, IPayloadSerializer payloadSerializer, ILogger<DispatchWorkflowRequestHandler> logger) :
    IHandleMessages<DispatchPendingWorkflowInstanceMessage>,
    IHandleMessages<DispatchWorkflowInstanceMessage>
{
    /// <inheritdoc />
    public async Task Handle(DispatchPendingWorkflowInstanceMessage message)
    {
        if (string.IsNullOrWhiteSpace(message.InstanceId)) throw new ArgumentException("The instance ID is required when dispatching an existing workflow instance.");

        var workflowClient = await workflowRuntime.CreateClientAsync(message.InstanceId);
        var request = new RunWorkflowInstanceRequest
        {
            TriggerActivityId = message.TriggerActivityId,
            StartDeliveryId = message.StartDeliveryId
        };

        // The pending guard is decided by the client under the instance lock: reading the sub-status here would be stale by
        // the time the run takes the lock.
        var response = await workflowClient.RunInstanceIfPendingAsync(request);
        if (response == null)
            logger.LogDebug("Skipping existing-instance dispatch of {InstanceId}: it is no longer pending.", message.InstanceId);
    }

    /// <inheritdoc />
    public async Task Handle(DispatchWorkflowInstanceMessage message)
    {
        var dispatch = payloadSerializer.Deserialize<DispatchWorkflowInstanceRequest>(message.SerializedRequest);
        var request = new RunWorkflowInstanceRequest
        {
            BookmarkId = dispatch.BookmarkId,
            ActivityHandle = dispatch.ActivityHandle,
            Input = dispatch.Input,
            Properties = dispatch.Properties
        };
        var workflowClient = await workflowRuntime.CreateClientAsync(dispatch.InstanceId);
        await workflowClient.RunInstanceAsync(request);
    }
}
