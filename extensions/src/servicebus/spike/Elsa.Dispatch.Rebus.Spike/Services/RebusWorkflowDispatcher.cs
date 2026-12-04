using Elsa.Common.Multitenancy;
using Elsa.Dispatch.Rebus.Spike.Messages;
using Elsa.Workflows.Runtime;
using Elsa.Workflows.Runtime.Requests;
using Elsa.Workflows.Runtime.Responses;
using Rebus.Bus;

namespace Elsa.Dispatch.Rebus.Spike.Services;

public sealed class RebusWorkflowDispatcher(IBus bus, ITenantAccessor tenantAccessor) : IWorkflowDispatcher
{
    public Task<DispatchWorkflowResponse> DispatchAsync(DispatchWorkflowDefinitionRequest request, DispatchWorkflowOptions? options, CancellationToken cancellationToken = default)
        => Send(new DispatchWorkflowDefinitionMessage(request.DefinitionVersionId, request.InstanceId), cancellationToken);

    public Task<DispatchWorkflowResponse> DispatchAsync(DispatchWorkflowInstanceRequest request, DispatchWorkflowOptions? options, CancellationToken cancellationToken = default)
        => Send(new DispatchWorkflowInstanceMessage(request.InstanceId, request.BookmarkId), cancellationToken);

    public Task<DispatchWorkflowResponse> DispatchAsync(DispatchTriggerWorkflowsRequest request, DispatchWorkflowOptions? options, CancellationToken cancellationToken = default)
        => Task.FromResult(DispatchWorkflowResponse.Success());

    public Task<DispatchWorkflowResponse> DispatchAsync(DispatchResumeWorkflowsRequest request, DispatchWorkflowOptions? options, CancellationToken cancellationToken = default)
        => Task.FromResult(DispatchWorkflowResponse.Success());

    private async Task<DispatchWorkflowResponse> Send(object message, CancellationToken cancellationToken)
    {
        await bus.Send(message, TenantHeaderScope.OutgoingHeaders(tenantAccessor));
        return DispatchWorkflowResponse.Success();
    }
}
