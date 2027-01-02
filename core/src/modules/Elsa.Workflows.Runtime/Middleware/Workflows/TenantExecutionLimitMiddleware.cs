using Elsa.Common.Multitenancy;
using Elsa.Workflows.Pipelines.WorkflowExecution;
using Elsa.Workflows.Runtime.Options;

namespace Elsa.Workflows.Runtime.Middleware.Workflows;

/// <summary>
/// Enforces the per-tenant max execution time limit from <see cref="Options.TenantExecutionLimitOptions"/>
/// at the workflow execution boundary.
/// </summary>
/// <remarks>
/// An inline child of an executing instance shares the outer execution-time budget instead of starting a
/// second one. When the max execution time is exceeded during execution the workflow is cancelled via
/// <see cref="WorkflowExecutionContext.Cancel"/>, ending the instance as cancelled. Tenants without a
/// configured limit run exactly as before: no timer is started and nothing is cancelled.
/// </remarks>
public class TenantExecutionLimitMiddleware(
    WorkflowMiddlewareDelegate next,
    ITenantExecutionLimitResolver limitResolver) : WorkflowExecutionMiddleware(next)
{
    private static readonly AsyncLocal<TimeoutScope?> CurrentTimeoutScope = new();
    private static readonly AsyncLocal<HashSet<string>?> PipelineInstanceIds = new();

    /// <inheritdoc />
    public override async ValueTask InvokeAsync(WorkflowExecutionContext context)
    {
        var tenantId = context.TenantId.NormalizeTenantId();
        var limits = limitResolver.Resolve(tenantId);

        // Only re-entering an entered pipeline, or an inline child of an entered instance, shares the outer
        // time budget. An unrelated runner invocation from inside another pipeline must keep its own
        // execution-time budget even though an enclosing pipeline exists.
        var entered = PipelineInstanceIds.Value;
        var isNested = entered != null &&
                       (entered.Contains(context.Id) ||
                        (context.ParentWorkflowInstanceId != null && entered.Contains(context.ParentWorkflowInstanceId)));
        var previousEntered = entered;
        PipelineInstanceIds.Value = entered == null ? [context.Id] : [.. entered, context.Id];
        try
        {
            await InvokeCoreAsync(context, limits, isNested);
        }
        finally
        {
            PipelineInstanceIds.Value = previousEntered;
        }
    }

    private async ValueTask InvokeCoreAsync(WorkflowExecutionContext context, TenantExecutionLimits limits, bool isNested)
    {
        if (isNested)
        {
            // Inline child of an execution already in the pipeline. It shares the outer execution-time budget:
            // when that budget expires, the outer Cancel() also cancels this child, and the resulting
            // OperationCanceledException must end here so the child runner can commit its cancelled state
            // instead of stranding the child in its start snapshot. Genuine caller cancellation propagates.
            var parentScope = CurrentTimeoutScope.Value;
            if (parentScope != null)
            {
                // Probe the parent scope live so IsExecutionCancellation can see TimeoutFired before any
                // token callback or continuation runs. Setting a flag after Next returns is too late:
                // the activity pipeline has already classified the OperationCanceledException.
                context.TenantTimeoutProbe = () => parentScope.TimeoutFired;
            }

            try
            {
                await Next(context);
            }
            catch (OperationCanceledException) when (parentScope?.TimeoutFired == true)
            {
                // The timeout outcome is handled below; the child runner commits its cancelled state.
            }
            finally
            {
                // Drop the capturing probe so the context does not keep the parent scope alive.
                // Keep a constant true probe when the timeout fired, because the runner still
                // reads TenantTimeoutCancelled after this middleware returns and must commit.
                var timeoutFired = parentScope?.TimeoutFired == true;
                context.TenantTimeoutProbe = timeoutFired ? static () => true : null;
            }

            return;
        }

        using var timeoutSource = limits.MaxExecutionTime is { } maxExecutionTime ? new CancellationTokenSource(maxExecutionTime) : null;
        using var timeoutRegistration = timeoutSource?.Token.Register(context.Cancel);
        var parent = CurrentTimeoutScope.Value;
        var scope = new TimeoutScope(timeoutSource, parent, parent?.RootCallerToken ?? context.CancellationToken);
        CurrentTimeoutScope.Value = scope;
        try
        {
            await Next(context);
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
            CurrentTimeoutScope.Value = parent;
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
}
