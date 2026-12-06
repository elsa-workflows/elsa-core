using Elsa.Caching.Distributed.Contracts;
using Elsa.Caching.Distributed.Rebus.Messages;
using Elsa.ServiceBus.Rebus.Services;

namespace Elsa.Caching.Distributed.Rebus.Services;

/// <summary>
/// Publishes change token signals to every instance of the shell on the Rebus broadcast bus.
/// </summary>
/// <remarks>
/// A port of the MassTransit publisher, which publishes to a temporary endpoint per instance that also receives while consumers
/// are disabled. The broadcast bus is the same: every running instance has its own queue, including the publisher, and pausing
/// the work bus at drain start does not pause it. A signal that is published while an instance is not running is not delivered
/// to it.
/// </remarks>
public class RebusChangeTokenSignalPublisher(RebusBroadcastBus broadcastBus) : IChangeTokenSignalPublisher
{
    /// <inheritdoc />
    public async ValueTask PublishAsync(string key, CancellationToken cancellationToken = default)
    {
        await broadcastBus.PublishAsync(new TriggerChangeTokenSignalMessage(key), cancellationToken);
    }
}
