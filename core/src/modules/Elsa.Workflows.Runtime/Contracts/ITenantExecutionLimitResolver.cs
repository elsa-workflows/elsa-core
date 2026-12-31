using Elsa.Workflows.Runtime.Options;

namespace Elsa.Workflows.Runtime;

/// <summary>
/// Resolves the effective <see cref="TenantExecutionLimits"/> for a tenant from
/// <see cref="TenantExecutionLimitOptions"/>, merging per-tenant overrides over the configured defaults.
/// </summary>
public interface ITenantExecutionLimitResolver
{
    /// <summary>
    /// Gets the effective limits for the specified tenant. A <see langword="null"/> tenant ID is treated as the
    /// default tenant. Unset limits in the result are unlimited.
    /// </summary>
    TenantExecutionLimits Resolve(string? tenantId);
}
