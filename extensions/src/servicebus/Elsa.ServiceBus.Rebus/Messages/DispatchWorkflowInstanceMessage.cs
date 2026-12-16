namespace Elsa.ServiceBus.Rebus.Messages;

/// <summary>
/// Sent to the work queue to run an existing workflow instance, for example to resume a bookmark.
/// </summary>
/// <param name="SerializedRequest">
/// The <c>DispatchWorkflowInstanceRequest</c>, serialized with the workflow payload serializer so the types of its input and
/// property values survive.
/// </param>
public record DispatchWorkflowInstanceMessage(string SerializedRequest);
