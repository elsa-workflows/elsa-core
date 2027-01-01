namespace Elsa.Common.Multitenancy;

/// <summary>
/// Reports whether tenant isolation is in effect, matching <c>TenantsOptions.IsEnabled</c>.
/// Registered by the Tenants module and by features that read TenantsOptions. Callers that relax tenant isolation must treat a missing registration as enforced.
/// </summary>
public interface ITenancyStatus
{
    /// <summary>Whether tenant isolation is in effect.</summary>
    bool IsEnabled { get; }
}
