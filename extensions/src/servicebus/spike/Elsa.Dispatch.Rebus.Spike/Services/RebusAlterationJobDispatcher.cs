using Elsa.Alterations.Core.Contracts;
using Elsa.Common.Multitenancy;
using Elsa.Dispatch.Rebus.Spike.Messages;
using Rebus.Bus;

namespace Elsa.Dispatch.Rebus.Spike.Services;

public sealed class RebusAlterationJobDispatcher(IBus bus, ITenantAccessor tenantAccessor) : IAlterationJobDispatcher
{
    public async ValueTask DispatchAsync(string jobId, CancellationToken cancellationToken = default)
    {
        await bus.Send(new RunAlterationJobMessage(jobId), TenantHeaderScope.OutgoingHeaders(tenantAccessor));
    }
}
