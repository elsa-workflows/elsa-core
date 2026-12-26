using Elsa.Common.Multitenancy;
using Elsa.Workflows.Pipelines.WorkflowExecution;

namespace Elsa.Workflows.Runtime.Middleware.Workflows;

/// <summary>
/// Enforces the per-tenant concurrency and max execution time limits from
/// <see cref="Options.TenantExecutionLimitOptions"/> at the workflow execution boundary. Tenants without
/// configured limits pass through unchanged.
/// </summary>
/// <remarks>
/// An execution that would exceed the tenant's concurrency limit waits for a slot instead of being rejected;
/// queue depth rejection happens earlier, at dispatch time. When the max execution time is exceeded the workflow
/// is cancelled via <see cref="WorkflowExecutionContext.Cancel"/>, ending the instance as cancelled. Nested
/// synchronous executions of the same tenant do not acquire a second slot, so a workflow invoking a child workflow
/// inline cannot deadlock against its own slot; background dispatches run in a separate async flow and do acquire
/// their own slot.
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

        var isNested = ExecutingTenants.Value?.Contains(tenantId) == true;

        if (limits.IsUnlimited || isNested)
        {
            await InvokeNextAsync(context, tenantId);
            return;
        }

        using var timeoutSource = limits.MaxExecutionTime is { } maxExecutionTime
            ? new CancellationTokenSource(maxExecutionTime)
            : null;
        using var timeoutRegistration = timeoutSource?.Token.Register(context.Cancel);
        using var linkedSource = timeoutSource == null
            ? null
            : CancellationTokenSource.CreateLinkedTokenSource(context.CancellationToken, timeoutSource.Token);

        IDisposable lease;

        try
        {
            lease = await executionTracker.AcquireExecutionSlotAsync(tenantId, limits.MaxConcurrentInstances, linkedSource?.Token ?? context.CancellationToken);
        }
        catch (OperationCanceledException) when (timeoutSource?.IsCancellationRequested == true && !context.CancellationToken.IsCancellationRequested)
        {
            // The execution time budget was spent waiting for a concurrency slot. Cancel the workflow the same
            // way the timeout registration would have during execution, and do not run the pipeline.
            context.Cancel();
            return;
        }

        using (lease)
            await InvokeNextAsync(context, tenantId);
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
