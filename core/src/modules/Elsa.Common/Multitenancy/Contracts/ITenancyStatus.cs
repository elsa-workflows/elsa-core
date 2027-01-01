namespace Elsa.Common.Multitenancy;

/// <summary>
/// Reports whether tenant isolation is in effect, matching <c>TenantsOptions.IsEnabled</c>.
/// Registered by the Tenants module and by features that read TenantsOptions. Each caller decides its own default when this service is not registered.
/// </summary>
public interface ITenancyStatus
{
    /// <summary>Whether tenant isolation is in effect.</summary>
    bool IsEnabled { get; }
}
