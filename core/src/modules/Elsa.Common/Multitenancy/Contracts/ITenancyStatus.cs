namespace Elsa.Common.Multitenancy;

/// <summary>
/// Reports whether the Tenants module is installed and enabled.
/// Absence of this service means tenancy is off.
/// </summary>
public interface ITenancyStatus
{
    /// <summary>Whether tenant isolation is in effect.</summary>
    bool IsEnabled { get; }
}
