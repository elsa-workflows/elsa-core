namespace Elsa.Common.Multitenancy;

/// <summary>
/// Reports whether tenant isolation is in effect, matching <c>TenantsOptions.IsEnabled</c>.
/// Absence of this service means tenancy is off.
/// </summary>
public interface ITenancyStatus
{
    /// <summary>Whether tenant isolation is in effect.</summary>
    bool IsEnabled { get; }
}
