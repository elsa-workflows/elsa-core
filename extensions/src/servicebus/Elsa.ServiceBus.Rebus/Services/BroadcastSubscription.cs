namespace Elsa.ServiceBus.Rebus.Services;

/// <summary>
/// A message type that the broadcast bus subscribes to when it starts. Registered by <c>AddRebusBroadcastHandler</c>.
/// </summary>
public record BroadcastSubscription(Type MessageType);
