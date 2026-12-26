namespace Elsa.Workflows.Runtime;

/// <summary>
/// Tracks queued and executing workflow work per tenant so that
/// <see cref="Options.TenantExecutionLimitOptions"/> can be enforced. The default implementation keeps counts in
/// memory, so limits apply per process; a host that needs shared counts across nodes can replace this service.
/// </summary>
public interface ITenantExecutionTracker
{
    /// <summary>
    /// Tries to reserve a queue slot for a dispatch of the tenant. Returns <see langword="false"/> without
    /// reserving anything when the tenant already has <paramref name="maxQueueDepth"/> queued dispatches.
    /// A <see langword="null"/> limit always succeeds. Successful reservations are counted even when unlimited,
    /// so counts stay accurate if a limit is configured later.
    /// </summary>
    bool TryAcquireQueueSlot(string tenantId, int? maxQueueDepth);

    /// <summary>
    /// Releases one queue slot of the tenant, for example because the dispatch command was picked up or the
    /// dispatch failed. Releasing when nothing is queued is a no-op.
    /// </summary>
    void ReleaseQueueSlot(string tenantId);

    /// <summary>
    /// Tries to acquire an execution slot for the tenant without waiting. Returns <see langword="false"/> when
    /// <paramref name="maxConcurrentInstances"/> instances of the tenant are already executing; the caller must
    /// reject or defer the execution instead of blocking a shared worker. A <see langword="null"/> limit always
    /// succeeds and is still counted, so enabling a limit at runtime accounts for work already in flight.
    /// Dispose the lease when execution ends to free the slot.
    /// </summary>
    bool TryAcquireExecutionSlot(string tenantId, int? maxConcurrentInstances, out IDisposable? lease);

    /// <summary>Gets a snapshot of the tenant's current counts, for diagnostics and tests.</summary>
    TenantExecutionCounts GetCounts(string tenantId);
}

/// <summary>A snapshot of one tenant's queued and executing workflow counts.</summary>
public record TenantExecutionCounts(int Queued, int Running);
