using Elsa.Workflows.Runtime;
using Elsa.Workflows.Runtime.Requests;
using Elsa.Workflows.Runtime.Responses;
using Rebus.Bus;

namespace Elsa.ServiceBus.Rebus.Services;

/// <summary>
/// Dispatches a workflow cancellation request to the shell's work queue, which every instance of the shell consumes as
/// competing consumers. Exactly one instance handles each request, like the in-process dispatcher does on the instance that
/// received it. It is deliberately not broadcast: every instance would then cancel the same workflow instance, the ones that
/// lose the contention would fail, roll the Cancelling mark back and be retried.
/// </summary>
public class RebusWorkflowCancellationDispatcher(IBus workBus) : IWorkflowCancellationDispatcher
{
    /// <inheritdoc />
    public async Task<DispatchCancelWorkflowsResponse> DispatchAsync(DispatchCancelWorkflowRequest request, CancellationToken cancellationToken = default)
    {
        await workBus.SendLocal(request).WaitAsync(cancellationToken);
        return new();
    }
}
