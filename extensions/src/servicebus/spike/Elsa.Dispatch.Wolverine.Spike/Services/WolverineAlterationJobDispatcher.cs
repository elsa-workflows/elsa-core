using Elsa.Alterations.Core.Contracts;
using Elsa.Common.Multitenancy;
using Elsa.Dispatch.Wolverine.Spike.Messages;
using Wolverine;

namespace Elsa.Dispatch.Wolverine.Spike.Services;

public sealed class WolverineAlterationJobDispatcher(IMessageBus bus, ITenantAccessor tenantAccessor) : IAlterationJobDispatcher
{
    public async ValueTask DispatchAsync(string jobId, CancellationToken cancellationToken = default)
    {
        await bus.PublishAsync(new RunAlterationJobMessage(jobId), TenantHeaderScope.Outgoing(tenantAccessor));
    }
}
