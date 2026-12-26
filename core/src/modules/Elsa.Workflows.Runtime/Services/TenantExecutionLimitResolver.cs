using Elsa.Common.Multitenancy;
using Elsa.Workflows.Runtime.Options;
using Microsoft.Extensions.Options;

namespace Elsa.Workflows.Runtime;

/// <inheritdoc />
/// <remarks>
/// Limits are read through <see cref="IOptionsMonitor{TOptions}"/> on every resolve, so a configuration change
/// applies to new dispatches and executions without restarting the host. Work that is already queued, waiting for
/// a slot or executing keeps the limit it started with.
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
            MaxConcurrentInstances = overrides?.MaxConcurrentInstances ?? defaults.MaxConcurrentInstances,
            MaxQueueDepth = overrides?.MaxQueueDepth ?? defaults.MaxQueueDepth,
            MaxExecutionTime = overrides?.MaxExecutionTime ?? defaults.MaxExecutionTime
        };

        Validate(normalizedTenantId, nameof(TenantExecutionLimits.MaxConcurrentInstances), limits.MaxConcurrentInstances);
        Validate(normalizedTenantId, nameof(TenantExecutionLimits.MaxQueueDepth), limits.MaxQueueDepth);

        if (limits.MaxExecutionTime is { } maxExecutionTime && (maxExecutionTime <= TimeSpan.Zero || maxExecutionTime > TimeSpan.FromDays(24)))
            throw new InvalidOperationException($"Tenant execution limit {nameof(TenantExecutionLimits.MaxExecutionTime)} for tenant '{normalizedTenantId}' must be positive and at most 24 days when set, but was {maxExecutionTime}. Leave it unset for no limit.");

        return limits;
    }

    private static void Validate(string tenantId, string limitName, int? value)
    {
        if (value is <= 0)
            throw new InvalidOperationException($"Tenant execution limit {limitName} for tenant '{tenantId}' must be positive when set, but was {value}. Leave it unset for no limit.");
    }
}
