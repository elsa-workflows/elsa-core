using Elsa.Common.Multitenancy;
using Elsa.Workflows.Exceptions;
using Elsa.Workflows.Pipelines.WorkflowExecution;

namespace Elsa.Workflows.Runtime.Middleware.Workflows;

/// <summary>
/// Enforces the per-tenant concurrency and max execution time limits from
/// <see cref="Options.TenantExecutionLimitOptions"/> at the workflow execution boundary.
/// </summary>
/// <remarks>
/// An execution that would exceed the tenant's concurrency limit is rejected immediately with a
/// <see cref="RuntimeFaultCodes.TenantExecutionLimitExceeded"/> fault instead of waiting: waiting would occupy a
/// shared background worker (and, in the distributed runtime, the instance lock) and stall other tenants queued
/// behind it. The rejection happens before the pipeline runs and does not cancel the instance, so its committed
/// state and bookmarks are untouched and the execution can be retried once a slot frees up. Executions are counted
/// even while unlimited, so enabling a limit at runtime accounts for work already in flight. Nested synchronous
/// executions of the same tenant do not acquire a second slot, so a workflow invoking a child workflow inline
/// cannot deadlock against its own slot. When the max execution time is exceeded during execution the workflow is
/// cancelled via <see cref="WorkflowExecutionContext.Cancel"/>, ending the instance as cancelled.
/// </remarks>
public class TenantExecutionLimitMiddleware(
    WorkflowMiddlewareDelegate next,
    ITenantExecutionLimitResolver limitResolver,
    ITenantExecutionTracker executionTracker) : WorkflowExecutionMiddleware(next)
{
    private static readonly AsyncLocal<HashSet<string>?> ExecutingTenants = new();

    /// <inheritdoc />
    public override async ValueTask InvokeAsync(WorkflowExecutionContext context)
    {
        var tenantId = context.TenantId.NormalizeTenantId();
        var limits = limitResolver.Resolve(tenantId);

        if (ExecutingTenants.Value?.Contains(tenantId) == true)
        {
            await InvokeNextAsync(context, tenantId);
            return;
        }

        if (!executionTracker.TryAcquireExecutionSlot(tenantId, limits.MaxConcurrentInstances, out var lease))
        {
            throw new FaultException(
                RuntimeFaultCodes.TenantExecutionLimitExceeded,
                RuntimeFaultCategories.Dispatch,
                DefaultFaultTypes.System,
                $"Tenant '{tenantId}' already has {limits.MaxConcurrentInstances} workflow instances executing, which is its configured concurrency limit. The execution was rejected without cancelling the instance and can be retried.");
        }

        using (lease)
        using (var timeoutSource = limits.MaxExecutionTime is { } maxExecutionTime ? new CancellationTokenSource(maxExecutionTime) : null)
        using (timeoutSource?.Token.Register(context.Cancel))
        {
            try
            {
                await InvokeNextAsync(context, tenantId);
            }
            catch (OperationCanceledException) when (timeoutSource?.IsCancellationRequested == true && !context.CancellationToken.IsCancellationRequested)
            {
                // The execution time budget expired and Cancel() ended the instance as cancelled; an activity
                // observing its token surfaces that as OperationCanceledException. That is the intended timeout
                // outcome, not a fault to propagate. A cancelled caller token still propagates.
            }
        }
    }

    private async ValueTask InvokeNextAsync(WorkflowExecutionContext context, string tenantId)
    {
        var previous = ExecutingTenants.Value;
        ExecutingTenants.Value = previous == null ? [tenantId] : [..previous, tenantId];
        try
        {
            await Next(context);
        }
        finally
        {
            ExecutingTenants.Value = previous;
        }
    }
}
