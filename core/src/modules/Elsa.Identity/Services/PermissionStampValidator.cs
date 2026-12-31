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
public class PermissionStampValidator
{
    private readonly IMemoryCache _cache;
    private readonly IServiceScopeFactory? _serviceScopeFactory;
    private readonly IOptions<PermissionStampOptions> _options;
    private readonly ITenantScopeFactory? _tenantScopeFactory;
    private readonly ITenantService? _tenantService;
    private readonly ITenantsProvider? _tenantsProvider;
    private readonly IUserProvider? _userProvider;
    private readonly IPermissionStampCalculator? _calculator;
    private readonly ILogger<PermissionStampValidator>? _logger;

    /// <summary>
    /// Initializes a new instance that looks the user up in the current scope.
    /// </summary>
    [Obsolete("Use the constructor that accepts IServiceScopeFactory so the lookup runs in a tenant scope. Removed in the next major version.")]
    public PermissionStampValidator(
        IUserProvider userProvider,
        IPermissionStampCalculator calculator,
        IMemoryCache cache,
        ITenantAccessor tenantAccessor,
        IOptions<PermissionStampOptions> options)
    {
        _userProvider = userProvider;
        _calculator = calculator;
        _cache = cache;
        _options = options;
        _ = tenantAccessor;
    }

    /// <summary>
    /// Initializes a new instance that resolves the bound tenant and looks the user up in a tenant scope.
    /// </summary>
    [ActivatorUtilitiesConstructor]
    public PermissionStampValidator(
        IMemoryCache cache,
        IServiceScopeFactory serviceScopeFactory,
        IOptions<PermissionStampOptions> options,
        ITenantScopeFactory? tenantScopeFactory = null,
        ITenantService? tenantService = null,
        ITenantsProvider? tenantsProvider = null,
        ILogger<PermissionStampValidator>? logger = null)
    {
        _cache = cache;
        _serviceScopeFactory = serviceScopeFactory;
        _options = options;
        _tenantScopeFactory = tenantScopeFactory;
        _tenantService = tenantService;
        _tenantsProvider = tenantsProvider;
        _logger = logger;
    }

    /// <summary>
    /// Whether <paramref name="principal"/> still carries a current stamp. Returns <c>true</c> when the
    /// stamp is disabled. An absent stamp is accepted unless <see cref="PermissionStampOptions.RequireStamp"/>
    /// is set, so turning the check on does not reject tokens that predate stamps.
    /// </summary>
    public async ValueTask<bool> IsCurrentAsync(ClaimsPrincipal principal, CancellationToken cancellationToken = default)
    {
        if (!_options.Value.IsEnabled)
        {
            return true;
        }

        var presented = principal.FindFirst(PermissionStampCalculator.ClaimType)?.Value;

        if (string.IsNullOrWhiteSpace(presented))
        {
            if (!_options.Value.RequireStamp)
            {
                return true;
            }

            _logger?.LogDebug("The token does not carry a permission stamp.");
            return false;
        }

        var tenantId = principal.FindFirst(TenantPrincipalClaims.BoundTenant)?.Value.NormalizeTenantId() ?? Tenant.DefaultTenantId;
        var userId = RefreshTokenSubject.FindUserId(principal);
        var userName = FindUserName(principal);

        if (string.IsNullOrWhiteSpace(userId) && string.IsNullOrWhiteSpace(userName))
        {
            _logger?.LogDebug("The token does not identify a user.");
            return false;
        }

        var cacheKey = !string.IsNullOrWhiteSpace(userId)
            ? $"elsa:permission-stamp:access:{Uri.EscapeDataString(tenantId)}:id:{Uri.EscapeDataString(userId)}"
            : $"elsa:permission-stamp:access:{Uri.EscapeDataString(tenantId)}:name:{Uri.EscapeDataString(userName!)}";
        var current = await _cache.GetOrCreateAsync(cacheKey, async entry =>
        {
            entry.AbsoluteExpirationRelativeToNow = _options.Value.CacheLifetime;
            return await ComputeCurrentStampAsync(userId, userName, tenantId, cancellationToken);
        });

        if (current is null)
        {
            return false;
        }

        if (!string.Equals(current, presented, StringComparison.Ordinal))
        {
            _logger?.LogDebug("The token's permission stamp does not match the user's current stamp.");
            return false;
        }

        return true;
    }

    private async Task<string?> ComputeCurrentStampAsync(string? userId, string? userName, string tenantId, CancellationToken cancellationToken)
    {
        if (_userProvider is not null && _calculator is not null)
        {
            return await ComputeStampFromUserAsync(_userProvider, _calculator, userId, userName, tenantId, cancellationToken);
        }

        Tenant? tenant = null;
        var hasTenantLookup = _tenantService is not null || _tenantsProvider is not null;

        if (hasTenantLookup)
        {
            tenant = await FindTenantAsync(tenantId, cancellationToken);

            if (tenant is null)
            {
                _logger?.LogDebug("The token's tenant could not be resolved.");
                return null;
            }
        }

        if (_tenantScopeFactory is not null)
        {
            await using var tenantScope = _tenantScopeFactory.CreateScope(tenant);
            return await ComputeStampInScopeAsync(tenantScope.ServiceProvider, userId, userName, tenantId, cancellationToken);
        }

        await using var serviceScope = _serviceScopeFactory!.CreateAsyncScope();
        return await ComputeStampInScopeAsync(serviceScope.ServiceProvider, userId, userName, tenantId, cancellationToken);
    }

    private async Task<Tenant?> FindTenantAsync(string tenantId, CancellationToken cancellationToken)
    {
        if (_tenantService is not null)
        {
            var tenant = await _tenantService.FindAsync(tenantId, cancellationToken);

            if (tenant is not null)
            {
                return tenant;
            }
        }

        if (_tenantsProvider is not null)
        {
            return await _tenantsProvider.FindAsync(TenantFilter.ById(tenantId), cancellationToken);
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
        return await ComputeStampFromUserAsync(userProvider, calculator, userId, userName, tenantId, cancellationToken);
    }

    private async Task<string?> ComputeStampFromUserAsync(
        IUserProvider userProvider,
        IPermissionStampCalculator calculator,
        string? userId,
        string? userName,
        string tenantId,
        CancellationToken cancellationToken)
    {
        var user = await userProvider.FindAsync(CreateFilter(userId, userName, tenantId), cancellationToken);

        if (user is null)
        {
            _logger?.LogDebug("The token's user could not be resolved.");
            return null;
        }

        if (tenantId == Tenant.DefaultTenantId && !string.IsNullOrEmpty(user.TenantId))
        {
            _logger?.LogDebug("The token's user could not be resolved.");
            return null;
        }

        return await calculator.ComputeAsync(user, cancellationToken);
    }

    private static UserFilter CreateFilter(string? userId, string? userName, string tenantId)
    {
        var tenantIdOnFilter = tenantId == Tenant.DefaultTenantId ? null : tenantId;

        if (!string.IsNullOrWhiteSpace(userId))
        {
            return new UserFilter { Id = userId, TenantId = tenantIdOnFilter };
        }

        return new UserFilter { Name = userName, TenantId = tenantIdOnFilter };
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
