using Elsa.Caching.Distributed.Contracts;
using Elsa.Common.Multitenancy;
using Elsa.Dispatch.Wolverine.Spike.Messages;
using Wolverine;

namespace Elsa.Dispatch.Wolverine.Spike.Services;

public sealed class WolverineChangeTokenSignalPublisher(IMessageBus bus, ITenantAccessor tenantAccessor) : IChangeTokenSignalPublisher
{
    public async ValueTask PublishAsync(string key, CancellationToken cancellationToken = default)
    {
        await bus.PublishAsync(new TriggerChangeTokenSignalMessage(key), TenantHeaderScope.Outgoing(tenantAccessor));
    }
}
