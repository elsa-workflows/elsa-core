using Elsa.ServiceBus.Rebus.AzureServiceBus.Options;
using Rebus.AzureServiceBus.NameFormat;
using Rebus.Config;
using Rebus.Transport;

namespace Elsa.ServiceBus.Rebus.AzureServiceBus.Configurators;

/// <summary>
/// Configures the Rebus Azure Service Bus transport. It only uses the queue name it is given; the name is resolved by
/// <c>RebusOptions</c> so that shells never share a queue.
/// </summary>
public static class RebusAzureServiceBusTransportConfigurator
{
    /// <summary>How long a broadcast queue may sit unused before Azure Service Bus deletes it. A running instance keeps receiving.</summary>
    internal static readonly TimeSpan BroadcastQueueIdleTimeout = TimeSpan.FromDays(1);

    /// <summary>
    /// Configures the work queue. Delivery is at-least-once.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Prefetching is deliberately left off, which is the transport's default: it only turns on when
    /// <c>AzureServiceBusTransportSettings.EnablePrefetching</c> is called (Rebus.AzureServiceBus 10.6.0). With prefetching,
    /// messages that were received but not yet handled sit under a peek lock, and the transport stops renewing locks. Pausing the work bus at drain start stops the
    /// workers but not the receiver, so those locks can expire during the pause. Each expiry raises the message's delivery count and
    /// can move it to the dead-letter queue. Without prefetching, a paused instance holds only the messages its workers are
    /// handling, and drain waits for those.
    /// </para>
    /// <para>
    /// The peek lock of a message that is being handled is renewed automatically, because running a workflow can take longer than
    /// the lock duration, and a message whose lock expired would be delivered again while it is still running. The native delivery
    /// count is passed to Rebus, so a message that failed on another node or before a restart still goes to the error queue once
    /// the count exceeds <c>RebusOptions.MaxDeliveryAttempts</c>.
    /// </para>
    /// <para>
    /// Rebus creates the queue with the broker's maximum delivery count set high, so Rebus moves a failed message to the error queue
    /// before the broker would dead-letter it. If queue creation is turned off, or the emulator is used, the queues must exist
    /// already and be set up the same way.
    /// </para>
    /// </remarks>
    /// <returns>The transport settings, so a caller can add to them.</returns>
    public static AzureServiceBusTransportSettings Configure(StandardConfigurer<ITransport> transport, string inputQueueName, RebusAzureServiceBusOptions options)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(inputQueueName);

        return transport
            .UseAzureServiceBus(options.GetConnectionString(), inputQueueName)
            .AutomaticallyRenewPeekLock()
            .UseNativeMessageDeliveryCount();
    }

    /// <summary>
    /// Configures the broadcast queue of one host instance. The queue name is unique to the instance, and Rebus subscribes it to
    /// the broadcast topics of the shell by creating one subscription per topic that forwards to the queue. The queue is deleted
    /// after <see cref="BroadcastQueueIdleTimeout"/> without use, so queues of instances that are gone do not pile up.
    /// </summary>
    /// <remarks>
    /// A clean stop unsubscribes, which deletes this instance's Azure Service Bus subscriptions. An instance that is killed or
    /// crashes never unsubscribes, so those subscriptions stay on the topics and keep receiving broadcasts they can no longer
    /// forward. Rebus.AzureServiceBus 10.6.0 cannot set AutoDeleteOnIdle on a subscription: <c>SetAutoDeleteOnIdle</c> applies
    /// only to the input queue, and <c>AzureServiceBusTransport.GetOrCreateSubscription</c> creates the subscription with only
    /// <c>ForwardTo</c> set. Remove leftover subscriptions with the namespace's own tooling if
    /// instances are often killed. Subscription names are limited to 50 characters, so longer ones are shortened by
    /// <see cref="ShortSubscriptionNameFormatter"/>. A broadcast that is sent while an instance is down is not meant for it.
    /// </remarks>
    /// <returns>The transport settings, so a caller can add to them.</returns>
    public static AzureServiceBusTransportSettings ConfigureBroadcast(StandardConfigurer<ITransport> transport, string broadcastQueueName, RebusAzureServiceBusOptions options)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(broadcastQueueName);

        var settings = transport
            .UseAzureServiceBus(options.GetConnectionString(), broadcastQueueName)
            .SetAutoDeleteOnIdle(BroadcastQueueIdleTimeout);

        transport.OtherService<INameFormatter>().Decorate(context => new ShortSubscriptionNameFormatter(context.Get<INameFormatter>()));
        return settings;
    }
}
