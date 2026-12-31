namespace Elsa.ServiceBus.Rebus.Messages;

/// <summary>
/// Broadcast to every instance of the shell when a workflow instance is cancelled, so the instance that is running it stops
/// the run in memory.
/// </summary>
/// <param name="WorkflowInstanceId">The ID of the cancelled workflow instance.</param>
public record CancelRunningWorkflowMessage(string WorkflowInstanceId);
