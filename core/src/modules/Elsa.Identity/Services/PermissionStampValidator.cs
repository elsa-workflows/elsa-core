using System.Security.Claims;
using Elsa.Common.Multitenancy;
using Elsa.Identity.Contracts;
using Elsa.Identity.Models;
using Elsa.Identity.Options;
using JetBrains.Annotations;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;

namespace Elsa.Identity.Services;

/// <summary>Rejects a token whose permission stamp no longer matches the user's current grants.</summary>
[UsedImplicitly]
public class PermissionStampValidator(
    IMemoryCache cache,
    IServiceScopeFactory serviceScopeFactory,
    IOptions<PermissionStampOptions> options,
    ITenantScopeFactory? tenantScopeFactory = null,
    ITenantService? tenantService = null,
    ITenantsProvider? tenantsProvider = null,
    ILogger<PermissionStampValidator>? logger = null)
{
    /// <summary>
    /// Whether <paramref name="principal"/> still carries a current stamp. Returns <c>true</c> when the
    /// stamp is disabled. An absent stamp is accepted unless <see cref="PermissionStampOptions.RequireStamp"/>
    /// is set, so turning the check on does not reject tokens that predate stamps.
    /// </summary>
    public async ValueTask<bool> IsCurrentAsync(ClaimsPrincipal principal, CancellationToken cancellationToken = default)
    {
        if (!options.Value.IsEnabled)
        {
            return true;
        }

        var presented = principal.FindFirst(PermissionStampCalculator.ClaimType)?.Value;

        if (string.IsNullOrWhiteSpace(presented))
        {
            if (!options.Value.RequireStamp)
            {
                return true;
            }

            logger?.LogDebug("The token does not carry a permission stamp.");
            return false;
        }

        var tenantId = principal.FindFirst(TenantPrincipalClaims.BoundTenant)?.Value.NormalizeTenantId() ?? Tenant.DefaultTenantId;
        var userId = RefreshTokenSubject.FindUserId(principal);
        var userName = FindUserName(principal);
        var cacheIdentity = userId ?? userName;

        if (string.IsNullOrWhiteSpace(cacheIdentity))
        {
            logger?.LogDebug("The token does not identify a user.");
            return false;
        }

        var current = await cache.GetOrCreateAsync($"elsa:permission-stamp:access:{tenantId}:{cacheIdentity}", async entry =>
        {
            entry.AbsoluteExpirationRelativeToNow = options.Value.CacheLifetime;
            return await ComputeCurrentStampAsync(userId, userName, tenantId, cancellationToken);
        });

        if (current is null)
        {
            return false;
        }

        if (!string.Equals(current, presented, StringComparison.Ordinal))
        {
            logger?.LogDebug("The token's permission stamp does not match the user's current stamp.");
            return false;
        }

        return true;
    }

    private async Task<string?> ComputeCurrentStampAsync(string? userId, string? userName, string tenantId, CancellationToken cancellationToken)
    {
        Tenant? tenant = null;
        var hasTenantLookup = tenantService is not null || tenantsProvider is not null;

        if (hasTenantLookup)
        {
            tenant = await FindTenantAsync(tenantId, cancellationToken);

            if (tenant is null)
            {
                logger?.LogDebug("The token's tenant could not be resolved.");
                return null;
            }
        }

        if (tenantScopeFactory is not null)
        {
            await using var tenantScope = tenantScopeFactory.CreateScope(tenant);
            return await ComputeStampInScopeAsync(tenantScope.ServiceProvider, userId, userName, tenantId, cancellationToken);
        }

        await using var serviceScope = serviceScopeFactory.CreateAsyncScope();
        return await ComputeStampInScopeAsync(serviceScope.ServiceProvider, userId, userName, tenantId, cancellationToken);
    }

    private async Task<Tenant?> FindTenantAsync(string tenantId, CancellationToken cancellationToken)
    {
        if (tenantService is not null)
        {
            var tenant = await tenantService.FindAsync(tenantId, cancellationToken);

            if (tenant is not null)
            {
                return tenant;
            }
        }

        if (tenantsProvider is not null)
        {
            return await tenantsProvider.FindAsync(TenantFilter.ById(tenantId), cancellationToken);
        }

        return null;
    }

    private async Task<string?> ComputeStampInScopeAsync(
        IServiceProvider services,
        string? userId,
        string? userName,
        string tenantId,
        CancellationToken cancellationToken)
    {
        var userProvider = services.GetRequiredService<IUserProvider>();
        var calculator = services.GetRequiredService<IPermissionStampCalculator>();
        var user = await userProvider.FindAsync(CreateFilter(userId, userName, tenantId), cancellationToken);

        if (user is null)
        {
            logger?.LogDebug("The token's user could not be resolved.");
            return null;
        }

        return await calculator.ComputeAsync(user, cancellationToken);
    }

    private static UserFilter CreateFilter(string? userId, string? userName, string tenantId)
    {
        if (!string.IsNullOrWhiteSpace(userId))
        {
            return new UserFilter { Id = userId, TenantId = tenantId };
        }

        return new UserFilter { Name = userName, TenantId = tenantId };
    }

    private static string? FindUserName(ClaimsPrincipal principal)
    {
        if (!string.IsNullOrWhiteSpace(principal.Identity?.Name))
        {
            return principal.Identity.Name;
        }

        var name = principal.FindFirst(JwtRegisteredClaimNames.Name)?.Value ?? principal.FindFirst(ClaimTypes.Name)?.Value;
        return string.IsNullOrWhiteSpace(name) ? null : name;
    }
}
