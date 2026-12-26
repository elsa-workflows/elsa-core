using Elsa.Common.Multitenancy;
using Elsa.Workflows.Runtime.Requests;
using Elsa.Workflows.Runtime.Responses;

namespace Elsa.Workflows.Runtime;

/// <summary>
/// Decorates <see cref="IWorkflowDispatcher"/> with the per-tenant queue depth limit from
/// <see cref="Options.TenantExecutionLimitOptions"/>: a dispatch is rejected with a
/// <see cref="RuntimeFaultCodes.TenantExecutionLimitExceeded"/> fault when the tenant already has the maximum
/// number of queued requests in this process. Rejection is per tenant, so one tenant at its limit does not
/// affect dispatches of other tenants. When no queue depth limit is configured this decorator only counts.
/// </summary>
/// <remarks>
/// This decorator wraps only the in-process inner dispatcher, so acquire and release belong to the same delivery
/// path: the transactional outbox acquires when it delivers through the inner dispatcher (not when the item is
/// written), and transports that replace the dispatcher chain (MassTransit, Rebus) are not queue-depth limited.
/// A successfully dispatched request keeps its queue slot until the dispatch command is picked up by
/// <c>DispatchWorkflowCommandHandler</c>, which releases it before doing any work, so commands that end without
/// executing cannot leak slots. Requests that are dispatched but never picked up in this process (for example
/// because the host stops) keep their slot until restart; the counts are in-memory by design.
/// </remarks>
public class TenantExecutionLimitingWorkflowDispatcher(
    IWorkflowDispatcher decoratedService,
    ITenantAccessor tenantAccessor,
    ITenantExecutionLimitResolver limitResolver,
    ITenantExecutionTracker executionTracker) : IWorkflowDispatcher
{
    /// <inheritdoc />
    public Task<DispatchWorkflowResponse> DispatchAsync(DispatchWorkflowDefinitionRequest request, DispatchWorkflowOptions? options, CancellationToken cancellationToken = default) =>
        DispatchAsync(() => decoratedService.DispatchAsync(request, options, cancellationToken));

    /// <inheritdoc />
    public Task<DispatchWorkflowResponse> DispatchAsync(DispatchWorkflowInstanceRequest request, DispatchWorkflowOptions? options, CancellationToken cancellationToken = default) =>
        DispatchAsync(() => decoratedService.DispatchAsync(request, options, cancellationToken));

    /// <inheritdoc />
    public Task<DispatchWorkflowResponse> DispatchAsync(DispatchTriggerWorkflowsRequest request, DispatchWorkflowOptions? options, CancellationToken cancellationToken = default) =>
        DispatchAsync(() => decoratedService.DispatchAsync(request, options, cancellationToken));

    /// <inheritdoc />
    public Task<DispatchWorkflowResponse> DispatchAsync(DispatchResumeWorkflowsRequest request, DispatchWorkflowOptions? options, CancellationToken cancellationToken = default) =>
        DispatchAsync(() => decoratedService.DispatchAsync(request, options, cancellationToken));

    private async Task<DispatchWorkflowResponse> DispatchAsync(Func<Task<DispatchWorkflowResponse>> dispatch)
    {
        var tenantId = tenantAccessor.TenantId.NormalizeTenantId();
        var limits = limitResolver.Resolve(tenantId);

        if (!executionTracker.TryAcquireQueueSlot(tenantId, limits.MaxQueueDepth))
            return DispatchWorkflowResponse.TenantExecutionLimitExceeded(tenantId, limits.MaxQueueDepth!.Value);

        try
        {
            var response = await dispatch();

            // A faulted dispatch will never be picked up, so it must not keep its queue slot. A successful one
            // keeps the slot until the dispatch command is picked up.
            if (!response.Succeeded)
                executionTracker.ReleaseQueueSlot(tenantId);

            return response;
        }
        catch
        {
            executionTracker.ReleaseQueueSlot(tenantId);
            throw;
        }
    }
}
