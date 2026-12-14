namespace Elsa.ServiceBus.Rebus.Messages;

/// <summary>
/// Broadcast to every instance of the shell when a workflow definition version is published.
/// </summary>
/// <param name="Id">The version ID of the published workflow definition.</param>
/// <param name="UsableAsActivity">Whether the published workflow definition is usable as an activity.</param>
public record WorkflowDefinitionPublishedMessage(string Id, bool UsableAsActivity);
