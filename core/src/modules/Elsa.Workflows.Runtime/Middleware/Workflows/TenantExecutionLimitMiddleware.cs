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
    private static readonly AsyncLocal<TimeoutScope?> CurrentTimeoutScope = new();

    /// <inheritdoc />
    public override async ValueTask InvokeAsync(WorkflowExecutionContext context)
    {
        var tenantId = context.TenantId.NormalizeTenantId();
        var limits = limitResolver.Resolve(tenantId);

        if (ExecutingTenants.Value?.Contains(tenantId) == true)
        {
            // Inline child of an execution already holding a slot. It shares the outer execution-time budget:
            // when that budget expires, the outer Cancel() also cancels this child, and the resulting
            // OperationCanceledException must end here so the child runner can commit its cancelled state
            // instead of stranding the child in its start snapshot. Genuine caller cancellation propagates.
            var parentScope = CurrentTimeoutScope.Value;
            try
            {
                await InvokeNextAsync(context, tenantId);
            }
            catch (OperationCanceledException) when (parentScope?.TimeoutFired == true)
            {
            }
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
            var parentScope = CurrentTimeoutScope.Value;
            var scope = new TimeoutScope(timeoutSource, parentScope, parentScope?.RootCallerToken ?? context.CancellationToken);
            CurrentTimeoutScope.Value = scope;
            try
            {
                await InvokeNextAsync(context, tenantId);
            }
            catch (OperationCanceledException) when (scope.TimeoutFired)
            {
                // The execution time budget expired (here or in an enclosing execution) and Cancel() ended the
                // instance as cancelled; an activity observing its token surfaces that as
                // OperationCanceledException. That is the intended timeout outcome, not a fault to propagate,
                // so the runner can commit the cancelled state. A cancelled root caller token still propagates.
            }
            finally
            {
                CurrentTimeoutScope.Value = parentScope;
            }
        }
    }

    /// <summary>
    /// One execution's time budget, linked to the enclosing execution's budget for inline children. A timeout
    /// counts as fired only when some budget in the chain expired and the root caller's token did not, which
    /// distinguishes a tenant execution-time timeout from genuine caller cancellation.
    /// </summary>
    private sealed class TimeoutScope(CancellationTokenSource? source, TimeoutScope? parent, CancellationToken rootCallerToken)
    {
        public CancellationToken RootCallerToken { get; } = rootCallerToken;

        public bool TimeoutFired =>
            !RootCallerToken.IsCancellationRequested &&
            (source?.IsCancellationRequested == true || parent?.TimeoutFired == true);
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
