using Elsa.Workflows.Runtime.Options;
using Microsoft.Extensions.Options;

// ReSharper disable once CheckNamespace
namespace Elsa.Extensions;

/// <summary>Validates <see cref="TenantExecutionLimitOptions"/> so invalid limits fail at startup, not at dispatch.</summary>
public class ValidateTenantExecutionLimitOptions : IValidateOptions<TenantExecutionLimitOptions>
{
    /// <inheritdoc />
    public ValidateOptionsResult Validate(string? name, TenantExecutionLimitOptions options)
    {
        var failures = new List<string>();
        ValidateLimits("Default", options.Default, failures);
        foreach (var (tenantId, limits) in options.Tenants)
            ValidateLimits($"Tenants[{tenantId}]", limits, failures);
        return failures.Count > 0 ? ValidateOptionsResult.Fail(failures) : ValidateOptionsResult.Success;
    }

    private static void ValidateLimits(string path, TenantExecutionLimits limits, List<string> failures)
    {
        if (limits.MaxConcurrentInstances is <= 0)
            failures.Add($"{path}.{nameof(TenantExecutionLimits.MaxConcurrentInstances)} must be null (unlimited) or greater than zero.");
        if (limits.MaxQueueDepth is <= 0)
            failures.Add($"{path}.{nameof(TenantExecutionLimits.MaxQueueDepth)} must be null (unlimited) or greater than zero.");
        if (limits.MaxExecutionTime is { } maxExecutionTime && (maxExecutionTime <= TimeSpan.Zero || maxExecutionTime > TimeSpan.FromDays(24)))
            failures.Add($"{path}.{nameof(TenantExecutionLimits.MaxExecutionTime)} must be null (unlimited), greater than zero and at most 24 days.");
    }
}
