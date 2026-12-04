using Elsa.Caching.Distributed.Contracts;
using Elsa.Common.Multitenancy;
using Elsa.Dispatch.Rebus.Spike.Messages;
using Rebus.ServiceProvider;

namespace Elsa.Dispatch.Rebus.Spike.Services;

public sealed class RebusChangeTokenSignalPublisher(IBusRegistry buses, ITenantAccessor tenantAccessor) : IChangeTokenSignalPublisher
{
    public async ValueTask PublishAsync(string key, CancellationToken cancellationToken = default)
    {
        await buses.GetBus(RebusBusKeys.Broadcast).Publish(new TriggerChangeTokenSignalMessage(key), TenantHeaderScope.OutgoingHeaders(tenantAccessor));
    }
}
