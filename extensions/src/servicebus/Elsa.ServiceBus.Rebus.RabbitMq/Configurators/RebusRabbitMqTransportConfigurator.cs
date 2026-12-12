using Elsa.ServiceBus.Rebus.RabbitMq.Options;
using Rebus.Config;
using Rebus.Transport;

namespace Elsa.ServiceBus.Rebus.RabbitMq.Configurators;

/// <summary>
/// Configures the Rebus RabbitMQ transport. It only uses the input queue name it is given; the name is resolved by
/// <c>RebusOptions</c> so that shells never share a queue.
/// </summary>
public static class RebusRabbitMqTransportConfigurator
{
    /// <summary>
    /// Configures the work queue as a durable quorum queue. Delivery is at-least-once.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <paramref name="maxMessagesToPrefetch"/> limits how many unacknowledged messages the broker sends to this instance. Pausing
    /// the work bus stops its workers but keeps the consumer subscribed, so a paused instance holds up to that many messages
    /// until the bus is disposed or receiving resumes; the broker then redelivers them. Keep it equal to the work bus's maximum
    /// parallelism so a running instance has one message per worker and a paused one holds no more than that.
    /// </para>
    /// <para>
    /// Rebus enforces <c>RebusOptions.MaxDeliveryAttempts</c>. A quorum queue reports a native delivery count with every
    /// message, which Rebus reads, so a message that failed on another node or before a restart still goes to the error queue
    /// once the count exceeds the limit.
    /// </para>
    /// <para>
    /// The queue does not declare <c>x-delivery-limit</c>. RabbitMQ rejects a declaration whose queue arguments differ from the
    /// existing queue, so putting the limit in the arguments would stop a shell from starting after
    /// <c>MaxDeliveryAttempts</c> changed. Without a limit the broker applies its default (20 on RabbitMQ 4.x). To set one, use
    /// a policy, which can change without recreating the queue, and keep it at least as high as <c>MaxDeliveryAttempts</c> so
    /// the broker never drops a message before Rebus moves it to the error queue, for example
    /// <c>rabbitmqctl set_policy --apply-to quorum_queues elsa-rebus-delivery-limit "\.elsa-work$" '{"delivery-limit": 10}'</c>.
    /// </para>
    /// </remarks>
    public static void Configure(StandardConfigurer<ITransport> transport, string inputQueueName, RebusRabbitMqOptions options, int maxMessagesToPrefetch)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(inputQueueName);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxMessagesToPrefetch, 1);

        transport
            .UseRabbitMq(options.GetConnectionString(), inputQueueName)
            .Prefetch(maxMessagesToPrefetch)
            .InputQueueOptions(queue => queue.SetArguments(QuorumQueueArguments()));
    }

    /// <summary>
    /// Configures the broadcast queue of one host instance as an exclusive, auto-delete, non-durable classic queue. The broker
    /// removes it when the instance's connection closes, so queues of instances that are gone do not pile up. Only the broadcast
    /// bus uses this; the work queue stays a quorum queue. Exclusive and auto-delete queues cannot be quorum queues, and nothing
    /// is lost by that: a broadcast that is sent while an instance is down is not meant for it.
    /// </summary>
    public static void ConfigureBroadcast(StandardConfigurer<ITransport> transport, string broadcastQueueName, RebusRabbitMqOptions options)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(broadcastQueueName);

        transport
            .UseRabbitMq(options.GetConnectionString(), broadcastQueueName)
            .InputQueueOptions(queue => queue
                .SetDurable(false)
                .SetExclusive(true)
                .SetAutoDelete(true)
                .SetArguments(new Dictionary<string, object>()));
    }

    // These replace the library defaults, which include a classic-queue mirroring argument that does not apply to quorum queues.
    internal static Dictionary<string, object> QuorumQueueArguments() => new() { ["x-queue-type"] = "quorum" };
}
