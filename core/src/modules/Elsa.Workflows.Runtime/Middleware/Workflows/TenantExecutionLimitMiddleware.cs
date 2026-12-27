using Elsa.Common.Multitenancy;
using Elsa.Workflows.Pipelines.WorkflowExecution;
using Elsa.Workflows.Runtime.Options;

namespace Elsa.Workflows.Runtime.Middleware.Workflows;

/// <summary>
/// Enforces the per-tenant max execution time limit from <see cref="Options.TenantExecutionLimitOptions"/>
/// at the workflow execution boundary, and acquires concurrency admission for executions that reach the
/// pipeline without going through the runner (which normally acquires it before persisting a new instance;
/// see <see cref="TenantExecutionAdmission"/>).
/// </summary>
/// <remarks>
/// An inline child of an admitted instance shares the outer execution-time budget instead of acquiring a
/// second slot. When the max execution time is exceeded during execution the workflow is cancelled via
/// <see cref="WorkflowExecutionContext.Cancel"/>, ending the instance as cancelled.
/// </remarks>
public class TenantExecutionLimitMiddleware(
    WorkflowMiddlewareDelegate next,
    ITenantExecutionLimitResolver limitResolver,
    TenantExecutionAdmission admission) : WorkflowExecutionMiddleware(next)
{
    private static readonly AsyncLocal<TimeoutScope?> CurrentTimeoutScope = new();
    private static readonly AsyncLocal<HashSet<string>?> PipelineInstanceIds = new();

    /// <inheritdoc />
    public override async ValueTask InvokeAsync(WorkflowExecutionContext context)
    {
        var tenantId = context.TenantId.NormalizeTenantId();
        var limits = limitResolver.Resolve(tenantId);

        // The runner normally holds admission already; acquiring again here is a nested lease that holds
        // no second slot. Direct pipeline executions acquire their slot here instead.
        using var lease = (TenantExecutionAdmission.AdmissionLease)admission.Acquire(context);

        // The runner acquiring admission for this same instance also looks nested. Only re-entering an
        // entered pipeline, or an inline child of an entered instance, shares the outer time budget.
        // An unrelated runner invocation from inside another pipeline has its own admission and must
        // keep its own execution-time budget even though an enclosing pipeline exists.
        var entered = PipelineInstanceIds.Value;
        var isNested = lease.IsNested && entered != null &&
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
            // Inline child of an execution already holding a slot. It shares the outer execution-time budget:
            // when that budget expires, the outer Cancel() also cancels this child, and the resulting
            // OperationCanceledException must end here so the child runner can commit its cancelled state
            // instead of stranding the child in its start snapshot. Genuine caller cancellation propagates.
            var parentScope = CurrentTimeoutScope.Value;
            try
            {
                await Next(context);
            }
            catch (OperationCanceledException) when (parentScope?.TimeoutFired == true)
            {
                // The timeout outcome is handled below; the child runner commits its cancelled state.
            }

            if (parentScope?.TimeoutFired == true)
            {
                // The child's caller token is the parent's execution token, which the timeout cancelled.
                // That also makes the activity pipeline treat the child's cancellation as a fault and
                // swallow it, so this cannot rely on an OperationCanceledException reaching here.
                // Mark the context so the runner commits the cancelled child state instead of treating
                // this as genuine caller cancellation (which must not commit). See WorkflowRunner.
                context.Properties[WorkflowRunner.TenantTimeoutCancelledProperty] = true;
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