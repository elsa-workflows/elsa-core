using Elsa.Common.Multitenancy;
using Elsa.Dispatch.Wolverine.Spike.Messages;
using Elsa.Workflows.Runtime;
using Elsa.Workflows.Runtime.Requests;
using Elsa.Workflows.Runtime.Responses;
using Wolverine;

namespace Elsa.Dispatch.Wolverine.Spike.Services;

public sealed class WolverineWorkflowCancellationDispatcher(IMessageBus bus, ITenantAccessor tenantAccessor) : IWorkflowCancellationDispatcher
{
    public async Task<DispatchCancelWorkflowsResponse> DispatchAsync(DispatchCancelWorkflowRequest request, CancellationToken cancellationToken = default)
    {
        await bus.PublishAsync(new CancelWorkflowMessage(request.WorkflowInstanceId), TenantHeaderScope.Outgoing(tenantAccessor));
        return new();
    }
}
