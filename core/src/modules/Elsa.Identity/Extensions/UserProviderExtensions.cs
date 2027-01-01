using Elsa.Common.Multitenancy;
using Elsa.Identity.Contracts;
using Elsa.Identity.Entities;
using Elsa.Identity.Models;

// ReSharper disable once CheckNamespace
namespace Elsa.Extensions;

/// <summary>
/// Provides extensions for <see cref="IUserProvider"/>.
/// </summary>
public static class UserProviderExtensions
{
    /// <summary>
    /// Finds the user with the specified name.
    /// </summary>
    /// <remarks>
    /// Name lookups can see both the ambient tenant's own user and a tenant-agnostic (<c>*</c>) user with
    /// the same name. The store has already matched by name using its collation, so every returned row is
    /// ranked rather than discarded: the tenant-owned user wins over a <c>*</c> user, and an ordinal exact
    /// match wins over a case variant within that scope. A <c>NULL</c> and a <c>''</c> tenant ID both count
    /// as the default tenant, matching <see cref="TenantsProviderExtensions.NormalizeTenantId"/>. When only
    /// one visible user matches, that user is returned.
    /// </remarks>
    /// <param name="userProvider">The user provider.</param>
    /// <param name="name">The name.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The user with the specified name.</returns>
    public static async Task<User?> FindByNameAsync(this IUserProvider userProvider, string name, CancellationToken cancellationToken = default)
    {
        var users = (await userProvider.FindManyAsync(new UserFilter
        {
            Name = name
        }, cancellationToken)).ToList();

        return users
            .OrderBy(user => user.TenantId.NormalizeTenantId() == Tenant.AgnosticTenantId)
            .ThenBy(user => !string.Equals(user.Name, name, StringComparison.Ordinal))
            .FirstOrDefault();
    }

    /// <summary>
    /// Finds the user with the specified identifier.
    /// </summary>
    /// <param name="userProvider">The user provider.</param>
    /// <param name="id">The identifier.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The user with the specified identifier.</returns>
    /// <remarks>
    /// Identity refresh looks users up by this id and relies on ids being globally unique.
    /// </remarks>
    public static Task<User?> FindByIdAsync(this IUserProvider userProvider, string id, CancellationToken cancellationToken = default)
    {
        return userProvider.FindAsync(new UserFilter
        {
            Id = id
        }, cancellationToken);
    }
}
