namespace Elsa.ServiceBus.Rebus.Messages;

/// <summary>
/// Sent to the work queue to deliver a stimulus to the workflows it starts or resumes.
/// </summary>
/// <param name="SerializedRequest">
/// The <c>DispatchStimulusRequest</c>, serialized with the workflow payload serializer so the type of the stimulus survives.
/// </param>
public record DispatchStimulusMessage(string SerializedRequest);
