using Elsa.Mediator.Contracts;
using Elsa.Nats.Models;
using Elsa.Nats.Services;

namespace Elsa.Nats.Notifications;

/// <summary>
/// Published when a NATS message is received on a subscribed subject.
/// </summary>
public record NatsMessageReceivedNotification(NatsSubscriber Subscriber, NatsMessage TransportMessage, string? QueueGroup = null) : INotification;
