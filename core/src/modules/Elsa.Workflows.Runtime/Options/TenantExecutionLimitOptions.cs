namespace Elsa.Workflows.Runtime.Options;

/// <summary>
/// Per-tenant execution limits for a shared host. The limit is opt-in: a <see langword="null"/> (unset) limit
/// means unlimited, which preserves the behaviour hosts have today.
/// </summary>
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
    /// Maximum wall-clock time a single execution cycle of the tenant may take. Must be positive and at most
    /// 24 days when set. When the limit is exceeded the workflow execution is cancelled, which ends the instance as
    /// cancelled. Time a workflow spends suspended at a bookmark does not count, because each execution cycle is
    /// measured separately.
    /// </summary>
    public TimeSpan? MaxExecutionTime { get; set; }

    /// <summary>
    /// Whether no limit is set, in which case enforcement is a no-op for the tenant.
    /// </summary>
    public bool IsUnlimited => MaxExecutionTime == null;
}
