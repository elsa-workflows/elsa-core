using Elsa.Common.Multitenancy;
using Elsa.Dispatch.Rebus.Spike.Messages;
using Elsa.Workflows.Runtime;
using Elsa.Workflows.Runtime.Requests;
using Elsa.Workflows.Runtime.Responses;
using Rebus.Bus;

namespace Elsa.Dispatch.Rebus.Spike.Services;

public sealed class RebusStimulusDispatcher(IBus bus, ITenantAccessor tenantAccessor) : IStimulusDispatcher
{
    public async Task<DispatchStimulusResponse> SendAsync(DispatchStimulusRequest request, CancellationToken cancellationToken = default)
    {
        await bus.Send(new DispatchStimulusMessage(request.ActivityTypeName, request.StimulusHash), TenantHeaderScope.OutgoingHeaders(tenantAccessor));
        return DispatchStimulusResponse.Empty;
    }
}
