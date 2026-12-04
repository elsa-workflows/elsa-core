using Elsa.Common.Multitenancy;
using Elsa.Dispatch.Wolverine.Spike.Messages;
using Elsa.Workflows.Runtime;
using Elsa.Workflows.Runtime.Requests;
using Elsa.Workflows.Runtime.Responses;
using Wolverine;

namespace Elsa.Dispatch.Wolverine.Spike.Services;

public sealed class WolverineWorkflowDispatcher(IMessageBus bus, ITenantAccessor tenantAccessor) : IWorkflowDispatcher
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
        await bus.PublishAsync(message, TenantHeaderScope.Outgoing(tenantAccessor));
        return DispatchWorkflowResponse.Success();
    }
}
