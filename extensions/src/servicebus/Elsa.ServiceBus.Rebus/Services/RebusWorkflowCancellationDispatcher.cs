using Elsa.Workflows.Runtime;
using Elsa.Workflows.Runtime.Requests;
using Elsa.Workflows.Runtime.Responses;

namespace Elsa.ServiceBus.Rebus.Services;

/// <summary>
/// Dispatches workflow cancellation requests to every instance of the shell over the broadcast bus, so the instance that runs
/// the workflow instance can cancel it.
/// </summary>
public class RebusWorkflowCancellationDispatcher(RebusBroadcastBus broadcastBus) : IWorkflowCancellationDispatcher
{
    /// <inheritdoc />
    public async Task<DispatchCancelWorkflowsResponse> DispatchAsync(DispatchCancelWorkflowRequest request, CancellationToken cancellationToken = default)
    {
        await broadcastBus.PublishAsync(request, cancellationToken);
        return new();
    }
}
