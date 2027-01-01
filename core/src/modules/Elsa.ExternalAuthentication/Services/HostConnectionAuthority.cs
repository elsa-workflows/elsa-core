using System.Security.Claims;
using Elsa.Common.Multitenancy;
using Microsoft.Extensions.Logging;

namespace Elsa.ExternalAuthentication.Services;

internal static class HostConnectionAuthority
{
    private static int _boundAdministratorRefusalLogged;

    public static bool CanManageHostConnections(ClaimsPrincipal? actor, bool tenancyEnabled, IEnumerable<string>? hostAdministratorTenantIds, ILogger? logger)
    {
        if (!tenancyEnabled)
        {
            return true;
        }

        if (TenantPrincipalClaims.HasHostAuthority(actor))
        {
            return true;
        }

        if (IsBoundToListedTenant(actor, hostAdministratorTenantIds))
        {
            return true;
        }

        LogBoundAdministratorRefusalOnce(actor, hostAdministratorTenantIds, logger);
        return false;
    }

    private static bool IsBoundToListedTenant(ClaimsPrincipal? actor, IEnumerable<string>? hostAdministratorTenantIds)
    {
        if (actor is null || hostAdministratorTenantIds is null)
        {
            return false;
        }

        var boundTenantIds = actor.Identities
            .Where(identity => identity.IsAuthenticated)
            .SelectMany(identity => identity.FindAll(TenantPrincipalClaims.BoundTenant))
            .Select(claim => claim.Value.NormalizeTenantId())
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        if (boundTenantIds.Length == 0)
        {
            return false;
        }

        var allowed = new HashSet<string>(hostAdministratorTenantIds.Select(id => id.NormalizeTenantId()), StringComparer.Ordinal);
        return boundTenantIds.All(allowed.Contains);
    }

    private static void LogBoundAdministratorRefusalOnce(ClaimsPrincipal? actor, IEnumerable<string>? hostAdministratorTenantIds, ILogger? logger)
    {
        if (logger is null)
        {
            return;
        }

        if (hostAdministratorTenantIds is not null && hostAdministratorTenantIds.Any())
        {
            return;
        }

        var boundTenantId = actor?.Identities
            .Where(identity => identity.IsAuthenticated)
            .SelectMany(identity => identity.FindAll(TenantPrincipalClaims.BoundTenant))
            .Select(claim => claim.Value.NormalizeTenantId())
            .FirstOrDefault();

        if (boundTenantId is null)
        {
            return;
        }

        if (Interlocked.Exchange(ref _boundAdministratorRefusalLogged, 1) != 0)
        {
            return;
        }

        var tenantLabel = boundTenantId.Length == 0 ? "default tenant" : $"tenant {boundTenantId}";
        logger.LogWarning(
            "A tenant-bound administrator ({TenantLabel}) was refused host-scoped identity provider connection management. Set ExternalAuthentication:HostAdministratorTenantIds to include that tenant when operators administer connections from it.",
            tenantLabel);
    }
}
