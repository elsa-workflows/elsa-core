using System.Security.Claims;

namespace Elsa.Common.Multitenancy;

/// <summary>Trusted claims used to establish the tenant boundary for a principal.</summary>
public static class TenantPrincipalClaims
{
    /// <summary>The verified tenant ID bound to a credential.</summary>
    public const string BoundTenant = "elsa:bound_tenant";

    /// <summary>Indicates host registry authority when issued by a trusted authentication scheme.</summary>
    public const string HostAdministrator = "elsa:host_administrator";

    /// <summary>
    /// Whether <paramref name="user"/> holds host administrator standing: an authenticated identity with
    /// <see cref="HostAdministrator"/> set to <c>true</c> and no <see cref="BoundTenant"/> claim.
    /// </summary>
    public static bool HasHostAuthority(ClaimsPrincipal? user)
    {
        if (user is null)
        {
            return false;
        }

        var authenticatedIdentities = user.Identities.Where(identity => identity.IsAuthenticated).ToArray();
        if (authenticatedIdentities.Length == 0)
        {
            return false;
        }

        if (authenticatedIdentities.Any(identity => identity.HasClaim(claim => claim.Type == BoundTenant)))
        {
            return false;
        }

        return authenticatedIdentities.Any(identity => identity.HasClaim(HostAdministrator, "true"));
    }
}
