using Elsa.Common.Multitenancy;
using Elsa.Dispatch.Rebus.Spike.Messages;
using Elsa.Workflows.Runtime;
using Elsa.Workflows.Runtime.Requests;
using Elsa.Workflows.Runtime.Responses;
using Rebus.Bus;
using Rebus.ServiceProvider;

namespace Elsa.Dispatch.Rebus.Spike.Services;

public sealed class RebusWorkflowCancellationDispatcher(IBusRegistry buses, ITenantAccessor tenantAccessor) : IWorkflowCancellationDispatcher
{
    public async Task<DispatchCancelWorkflowsResponse> DispatchAsync(DispatchCancelWorkflowRequest request, CancellationToken cancellationToken = default)
    {
        await buses.GetBus(RebusBusKeys.Broadcast).Publish(new CancelWorkflowMessage(request.WorkflowInstanceId), TenantHeaderScope.OutgoingHeaders(tenantAccessor));
        return new();
    }
}
