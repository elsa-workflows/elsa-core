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
    ITenantAccessor tenantAccessor,
    IServiceScopeFactory serviceScopeFactory,
    IOptions<PermissionStampOptions> options,
    ITenantScopeFactory? tenantScopeFactory = null,
    ILogger<PermissionStampValidator>? logger = null)
{
    /// <summary>
    /// Whether <paramref name="principal"/> still carries a current stamp. Returns <c>true</c> when the
    /// stamp is disabled. An absent stamp is accepted unless <see cref="PermissionStampOptions.RequireStamp"/>
    /// is set, so turning the check on does not reject tokens that predate stamps.
    /// </summary>
    public ValueTask<bool> IsCurrentAsync(ClaimsPrincipal principal, CancellationToken cancellationToken = default)
    {
        var tenantId = principal.FindFirst(TenantPrincipalClaims.BoundTenant)?.Value.NormalizeTenantId() ?? Tenant.DefaultTenantId;
        return IsCurrentAsync(principal, tenantId, cancellationToken);
    }

    /// <inheritdoc cref="IsCurrentAsync(ClaimsPrincipal, CancellationToken)"/>
    public async ValueTask<bool> IsCurrentAsync(ClaimsPrincipal principal, string tenantId, CancellationToken cancellationToken = default)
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
            logger?.LogDebug("The token's user could not be resolved.");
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
        var factory = tenantScopeFactory ?? new DefaultTenantScopeFactory(tenantAccessor, serviceScopeFactory);
        await using var scope = factory.CreateScope(new Tenant { Id = tenantId, Name = tenantId });
        var userProvider = scope.ServiceProvider.GetRequiredService<IUserProvider>();
        var calculator = scope.ServiceProvider.GetRequiredService<IPermissionStampCalculator>();
        var user = await userProvider.FindAsync(CreateFilter(userId, userName, tenantId), cancellationToken);

        if (user is null)
        {
            return null;
        }

        return await calculator.ComputeAsync(user, cancellationToken);
    }

    private static UserFilter CreateFilter(string? userId, string? userName, string tenantId)
    {
        if (!string.IsNullOrWhiteSpace(userId))
        {
            return new UserFilter { Id = userId };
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
