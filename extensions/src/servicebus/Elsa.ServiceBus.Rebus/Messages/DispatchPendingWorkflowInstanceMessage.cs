namespace Elsa.ServiceBus.Rebus.Messages;

/// <summary>
/// Sent to the work queue to run a workflow instance that a definition or trigger dispatch created and left pending.
/// </summary>
/// <param name="InstanceId">The ID of the pending workflow instance.</param>
/// <param name="TriggerActivityId">The ID of the activity that triggered the workflow, if any.</param>
/// <param name="StartDeliveryId">The delivery that created the pending instance. Only that delivery may start it.</param>
public record DispatchPendingWorkflowInstanceMessage(string InstanceId, string? TriggerActivityId, string StartDeliveryId);
