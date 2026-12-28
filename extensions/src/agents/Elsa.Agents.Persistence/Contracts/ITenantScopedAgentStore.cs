namespace Elsa.Agents.Persistence.Contracts;

/// <summary>
/// Marks an <see cref="IAgentStore"/> whose reads return only the current tenant's agents when tenant filtering
/// is enabled.
/// </summary>
/// <remarks>
/// Agent activity descriptors loaded from a tenant-scoped store are cached per tenant, so a refresh or clear in one
/// tenant does not affect another tenant. A store that shares its agents across tenants (such as the default
/// in-memory store) keeps tenant-agnostic descriptors, so a change made in one tenant is visible to every tenant.
/// </remarks>
public interface ITenantScopedAgentStore : IAgentStore;
