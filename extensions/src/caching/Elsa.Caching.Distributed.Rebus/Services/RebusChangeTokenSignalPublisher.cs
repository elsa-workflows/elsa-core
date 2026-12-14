using Elsa.Caching.Distributed.Contracts;
using Elsa.Caching.Distributed.Rebus.Messages;
using Elsa.ServiceBus.Rebus.Services;
using Microsoft.Extensions.Logging;

namespace Elsa.Caching.Distributed.Rebus.Services;

/// <summary>
/// Publishes change token signals to every instance of the shell on the Rebus broadcast bus.
/// </summary>
/// <remarks>
/// A port of the MassTransit publisher, which publishes to a temporary endpoint per instance that also receives while consumers
/// are disabled. The broadcast bus is the same: every running instance has its own queue, including the publisher, and pausing
/// the work bus at drain start does not pause it. A signal that is published while an instance is not running is not delivered
/// to it.
/// When the broadcast bus is not running, the publish is skipped and logged at debug. That happens on every normal startup:
/// tenant activation runs in the Default phase, before the bus starts, and a registries reload triggers tokens on this
/// instance. The local token has already been triggered, and every peer does the same on its own activation, so nothing needs
/// broadcasting before Start. After stop, a skipped publish likewise cannot fail its caller.
/// </remarks>
public class RebusChangeTokenSignalPublisher(RebusBroadcastBus broadcastBus, ILogger<RebusChangeTokenSignalPublisher> logger) : IChangeTokenSignalPublisher
{
    /// <inheritdoc />
    public async ValueTask PublishAsync(string key, CancellationToken cancellationToken = default)
    {
        if (!broadcastBus.IsRunning)
        {
            logger.LogDebug("Skipping change token signal for {Key}: the Rebus broadcast bus is not running.", key);
            return;
        }

        await broadcastBus.PublishAsync(new TriggerChangeTokenSignalMessage(key), cancellationToken);
    }
}
