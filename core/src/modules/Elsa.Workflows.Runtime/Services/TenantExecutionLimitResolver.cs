using Elsa.Common.Multitenancy;
using Elsa.Workflows.Runtime.Options;
using Microsoft.Extensions.Options;

namespace Elsa.Workflows.Runtime;

/// <inheritdoc />
/// <remarks>
/// Limits are read through <see cref="IOptionsMonitor{TOptions}"/> on every resolve, so a configuration change
/// applies to new executions without restarting the host. Work that is already executing keeps the limit it
/// started with.
/// </remarks>
public class TenantExecutionLimitResolver(IOptionsMonitor<TenantExecutionLimitOptions> optionsMonitor) : ITenantExecutionLimitResolver
{
    /// <inheritdoc />
    public TenantExecutionLimits Resolve(string? tenantId)
    {
        var options = optionsMonitor.CurrentValue;
        var normalizedTenantId = tenantId.NormalizeTenantId();
        options.Tenants.TryGetValue(normalizedTenantId, out var overrides);
        var defaults = options.Default;

        var limits = new TenantExecutionLimits
        {
            MaxExecutionTime = overrides?.MaxExecutionTime ?? defaults.MaxExecutionTime
        };

        if (limits.MaxExecutionTime is { } maxExecutionTime && (maxExecutionTime <= TimeSpan.Zero || maxExecutionTime > TimeSpan.FromDays(24)))
            throw new InvalidOperationException($"Tenant execution limit {nameof(TenantExecutionLimits.MaxExecutionTime)} for tenant '{normalizedTenantId}' must be positive and at most 24 days when set, but was {maxExecutionTime}. Leave it unset for no limit.");

        return limits;
    }
}
