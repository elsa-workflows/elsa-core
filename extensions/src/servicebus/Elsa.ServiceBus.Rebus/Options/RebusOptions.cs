using Rebus.Config;
using Rebus.Transport;

namespace Elsa.ServiceBus.Rebus.Options;

/// <summary>
/// Configures the shell-scoped Rebus work bus, including queue names and the retry bound.
/// </summary>
/// <remarks>
/// Delivery is at-least-once: a message may be handled more than once if a handler fails or the process stops before
/// the message is acknowledged. After <see cref="MaxDeliveryAttempts"/> failed deliveries the message is moved to the
/// resolved error queue and is not retried again.
/// </remarks>
public class RebusOptions
{
    /// <summary>Default unprefixed name of the work (input) queue.</summary>
    public const string DefaultInputQueueName = "elsa-work";

    /// <summary>Default unprefixed name of the error queue.</summary>
    public const string DefaultErrorQueueName = "elsa-error";

    /// <summary>
    /// Default number of delivery attempts before a failed message is moved to the error queue.
    /// This is set explicitly when the bus is configured; it is not left to the library default.
    /// </summary>
    public const int DefaultMaxDeliveryAttempts = 5;

    /// <summary>
    /// Number of Rebus workers started when the shell activates and restored when receiving resumes after a pause.
    /// Must be at least 1.
    /// </summary>
    public int NumberOfWorkers { get; set; } = global::Rebus.Config.Options.DefaultNumberOfWorkers;

    /// <summary>
    /// Optional prefix prepended to queue names, together with the shell id. When unset, only the shell id is used.
    /// Two shells with the same options still get distinct queues because the shell id is always included.
    /// </summary>
    public string? QueueNamePrefix { get; set; }

    /// <summary>
    /// Unprefixed name of the work (input) queue. The resolved name is
    /// <c>{QueueNamePrefix}.{shellId}.{InputQueueName}</c>, omitting a missing prefix.
    /// </summary>
    public string InputQueueName { get; set; } = DefaultInputQueueName;

    /// <summary>
    /// Unprefixed name of the error queue that receives messages after <see cref="MaxDeliveryAttempts"/> failed
    /// deliveries. The resolved name uses the same prefix and shell id as the input queue.
    /// </summary>
    public string ErrorQueueName { get; set; } = DefaultErrorQueueName;

    /// <summary>
    /// Number of delivery attempts for a message before it is moved to the error queue. Must be at least 1.
    /// </summary>
    public int MaxDeliveryAttempts { get; set; } = DefaultMaxDeliveryAttempts;

    /// <summary>
    /// Configures the Rebus transport. Required: there is no default transport, and the bus fails to start without one.
    /// The second argument is the resolved input queue name; the transport must use it and must not choose its own.
    /// RabbitMQ and Azure Service Bus transports are configured by their own packages; an in-memory transport is meant for tests only.
    /// </summary>
    public Action<StandardConfigurer<ITransport>, string>? ConfigureTransport { get; set; }

    /// <summary>
    /// Builds the queue name that this shell will use: an optional <see cref="QueueNamePrefix"/>, the shell id, then
    /// <paramref name="queueName"/>.
    /// </summary>
    public string ResolveQueueName(string queueName, string shellId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(queueName);
        ArgumentException.ThrowIfNullOrWhiteSpace(shellId);

        return string.IsNullOrWhiteSpace(QueueNamePrefix)
            ? $"{shellId}.{queueName}"
            : $"{QueueNamePrefix}.{shellId}.{queueName}";
    }
}
