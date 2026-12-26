namespace Elsa.Workflows.Runtime.Options;

/// <summary>
/// Per-tenant execution limits for a shared host. Every limit is opt-in: a <see langword="null"/> (unset) limit
/// means unlimited, which preserves the behaviour hosts have today.
/// </summary>
/// <remarks>
/// Limits are enforced in-process only. On a multi-node host each node applies the limits to the work it executes,
/// so the effective cluster-wide limit is the configured limit multiplied by the number of nodes. Distributed
/// enforcement would require a shared store and is intentionally out of scope for this slice.
/// </remarks>
public class TenantExecutionLimitOptions
{
    /// <summary>
    /// Limits applied to every tenant that does not override them in <see cref="Tenants"/>.
    /// </summary>
    public TenantExecutionLimits Default { get; set; } = new();

    /// <summary>
    /// Per-tenant overrides, keyed by tenant ID. An override only replaces the limits it sets; limits left
    /// <see langword="null"/> fall back to <see cref="Default"/>.
    /// </summary>
    public IDictionary<string, TenantExecutionLimits> Tenants { get; set; } = new Dictionary<string, TenantExecutionLimits>();
}

/// <summary>
/// The execution limits for a single tenant. A <see langword="null"/> value means that limit is not enforced.
/// </summary>
public class TenantExecutionLimits
{
    /// <summary>
    /// Maximum number of workflow instances of the tenant executing concurrently in this process. Executions beyond
    /// the limit are rejected immediately with a tenant-execution-limit-exceeded fault, without cancelling the
    /// instance, so they can be retried; they never wait on a shared worker. Nested synchronous executions of the same tenant
    /// (for example a child workflow invoked inline by a running workflow) count as part of the outer execution so
    /// they cannot deadlock against the outer execution's slot.
    /// </summary>
    public int? MaxConcurrentInstances { get; set; }

    /// <summary>
    /// Maximum number of dispatched workflow requests of the tenant waiting to start executing in this process.
    /// Dispatches beyond the limit are rejected with a <see cref="RuntimeFaultCodes.TenantExecutionLimitExceeded"/>
    /// fault instead of being queued. A queued slot is released when the dispatch command is picked up, so this
    /// counts dispatch requests waiting to be picked up, and a request that starts several instances (for example
    /// a trigger dispatch) still occupies a single slot.
    /// </summary>
    public int? MaxQueueDepth { get; set; }

    /// <summary>
    /// Maximum wall-clock time a single execution cycle of the tenant may take. Must be positive and at most
    /// 24 days when set. When the limit is exceeded the workflow execution is cancelled, which ends the instance as
    /// cancelled. Time a workflow spends suspended at a bookmark does not count, because each execution cycle is
    /// measured separately.
    /// </summary>
    public TimeSpan? MaxExecutionTime { get; set; }

    /// <summary>
    /// Whether no limit is set, in which case enforcement is a no-op for the tenant.
    /// </summary>
    public bool IsUnlimited => MaxConcurrentInstances == null && MaxQueueDepth == null && MaxExecutionTime == null;
}
