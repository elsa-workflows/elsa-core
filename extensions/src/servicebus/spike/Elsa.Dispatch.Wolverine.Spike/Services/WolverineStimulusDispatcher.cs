using Elsa.Common.Multitenancy;
using Elsa.Dispatch.Wolverine.Spike.Messages;
using Elsa.Workflows.Runtime;
using Elsa.Workflows.Runtime.Requests;
using Elsa.Workflows.Runtime.Responses;
using Wolverine;

namespace Elsa.Dispatch.Wolverine.Spike.Services;

public sealed class WolverineStimulusDispatcher(IMessageBus bus, ITenantAccessor tenantAccessor) : IStimulusDispatcher
{
    public async Task<DispatchStimulusResponse> SendAsync(DispatchStimulusRequest request, CancellationToken cancellationToken = default)
    {
        await bus.PublishAsync(new DispatchStimulusMessage(request.ActivityTypeName, request.StimulusHash), TenantHeaderScope.Outgoing(tenantAccessor));
        return DispatchStimulusResponse.Empty;
    }
}
