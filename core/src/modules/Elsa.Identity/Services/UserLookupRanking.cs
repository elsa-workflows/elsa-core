using Elsa.Common.Multitenancy;
using Elsa.Identity.Entities;

namespace Elsa.Identity.Services;

/// <summary>
/// Ranks visible user candidates for name lookups so that a tenant-owned user wins over a
/// tenant-agnostic (<c>*</c>) user.
/// </summary>
internal static class UserLookupRanking
{
    /// <summary>
    /// Selects the preferred user from <paramref name="users"/>: a tenant-owned user wins over a
    /// tenant-agnostic (<c>*</c>) user, and when <paramref name="requestedName"/> is specified, an
    /// ordinal exact name match wins over a case variant within the same tenant scope. Remaining ties
    /// preserve the input order.
    /// </summary>
    public static User? SelectPreferred(IEnumerable<User> users, string? requestedName = null)
    {
        var ranked = users.OrderBy(static user => IsTenantAgnostic(user));

        if (requestedName is not null)
        {
            ranked = ranked.ThenBy(user => !string.Equals(user.Name, requestedName, StringComparison.Ordinal));
        }

        return ranked.FirstOrDefault();
    }

    public static bool IsTenantAgnostic(User user) =>
        user.TenantId.NormalizeTenantId() == Tenant.AgnosticTenantId;
}
