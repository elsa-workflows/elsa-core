using Elsa.Common.Multitenancy;
using Elsa.Workflows.Exceptions;

namespace Elsa.Workflows.Runtime;

/// <summary>
/// Enforces the per-tenant concurrency limit from <see cref="Options.TenantExecutionLimitOptions"/> as an
/// admission decision: the slot is acquired before a new instance is persisted (see
/// <see cref="IWorkflowExecutionAdmission"/>), so a rejected start leaves nothing behind and can be retried
/// as-is. Rejection is immediate instead of waiting, which would occupy a shared background worker (and, in
/// the distributed runtime, the instance lock) and stall other tenants queued behind it.
/// </summary>
/// <remarks>
/// An inline child of an admitted instance (its parent instance is admitted in the current execution flow)
/// holds no second slot, so a workflow invoking a child workflow inline cannot deadlock against its own
/// slot. Admission is tied to the instance chain, not just the tenant: unrelated work started from inside
/// an activity (for example via <see cref="Task.Run(Func{Task})"/>) still needs its own slot. Executions
/// are counted even while unlimited, so enabling a limit at runtime accounts for work already in flight.
/// </remarks>
public sealed class TenantExecutionAdmission(
    ITenantExecutionLimitResolver limitResolver,
    ITenantExecutionTracker executionTracker) : IWorkflowExecutionAdmission
{
    private static readonly AsyncLocal<HashSet<string>?> AdmittedInstanceIds = new();

    /// <inheritdoc />
    public IDisposable Acquire(WorkflowExecutionContext context)
    {
        var admitted = AdmittedInstanceIds.Value;
        var isNested = admitted != null &&
                       (admitted.Contains(context.Id) ||
                        (context.ParentWorkflowInstanceId != null && admitted.Contains(context.ParentWorkflowInstanceId)));

        IDisposable? slotLease = null;
        if (!isNested)
        {
            var tenantId = context.TenantId.NormalizeTenantId();
            var limits = limitResolver.Resolve(tenantId);
            if (!executionTracker.TryAcquireExecutionSlot(tenantId, limits.MaxConcurrentInstances, out slotLease))
            {
                throw new FaultException(
                    RuntimeFaultCodes.TenantExecutionLimitExceeded,
                    RuntimeFaultCategories.Dispatch,
                    DefaultFaultTypes.System,
                    $"Tenant '{tenantId}' already has {limits.MaxConcurrentInstances} workflow instances executing, which is its configured concurrency limit. The execution was rejected before anything was persisted or consumed and can be retried.");
            }
        }

        var previous = admitted;
        AdmittedInstanceIds.Value = previous == null ? [context.Id] : [.. previous, context.Id];
        return new AdmissionLease(slotLease, isNested, previous);
    }

    /// <summary>An admission lease; <see cref="IsNested"/> leases hold no execution slot of their own.</summary>
    internal sealed class AdmissionLease(IDisposable? slotLease, bool isNested, HashSet<string>? previous) : IDisposable
    {
        private int _disposed;

        public bool IsNested { get; } = isNested;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return;

            AdmittedInstanceIds.Value = previous;
            slotLease?.Dispose();
        }
    }
}