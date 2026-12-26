using System.Runtime.ExceptionServices;
using Elsa.Common;
using Elsa.Common.Multitenancy;
using Elsa.Mediator.Contracts;
using Elsa.Secrets.Management.Notifications;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Secrets.Management;

/// <summary>
/// Expires active secrets whose expiry time has passed.
/// When tenant services are available, each active tenant is scanned in its own scope so a tenant-scoped store only expires that tenant's secrets.
/// </summary>
public class DefaultExpiredSecretsUpdater : IExpiredSecretsUpdater
{
    private readonly ISecretStore _store;
    private readonly IMediator _mediator;
    private readonly ISystemClock _systemClock;
    private readonly ITenantService? _tenantService;
    private readonly ITenantScopeFactory? _tenantScopeFactory;

    public DefaultExpiredSecretsUpdater(ISecretStore store, IMediator mediator, ISystemClock systemClock)
        : this(store, mediator, systemClock, null, null)
    {
    }

    public DefaultExpiredSecretsUpdater(
        ISecretStore store,
        IMediator mediator,
        ISystemClock systemClock,
        ITenantService? tenantService,
        ITenantScopeFactory? tenantScopeFactory)
    {
        _store = store;
        _mediator = mediator;
        _systemClock = systemClock;
        _tenantService = tenantService;
        _tenantScopeFactory = tenantScopeFactory;
    }

    public async Task UpdateExpiredSecretsAsync(CancellationToken cancellationToken = default)
    {
        if (_tenantService is null || _tenantScopeFactory is null)
        {
            await UpdateExpiredSecretsAsync(_store, _mediator, null, true, cancellationToken);
            return;
        }

        var tenants = (await _tenantService.ListAsync(cancellationToken))
            .OrderBy(x => x.Id == Tenant.DefaultTenantId ? 0 : 1)
            .ThenBy(x => x.Id, StringComparer.Ordinal)
            .ToList();

        if (tenants.Count == 0)
        {
            await UpdateExpiredSecretsAsync(_store, _mediator, null, true, cancellationToken);
            return;
        }

        Exception? firstFailure = null;

        for (var i = 0; i < tenants.Count; i++)
        {
            var tenant = tenants[i];
            try
            {
                await using var scope = _tenantScopeFactory.CreateScope(tenant);
                var store = scope.ServiceProvider.GetRequiredService<ISecretStore>();
                var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();
                // The first pass (the default tenant when active) is the only one that takes tenantless secrets.
                await UpdateExpiredSecretsAsync(store, mediator, tenant.Id ?? Tenant.DefaultTenantId, i == 0, cancellationToken);
            }
            catch (Exception e) when (!e.IsFatal() && !(e is OperationCanceledException && cancellationToken.IsCancellationRequested))
            {
                firstFailure ??= e;
            }
        }

        if (firstFailure is not null)
            ExceptionDispatchInfo.Capture(firstFailure).Throw();
    }

    private async Task UpdateExpiredSecretsAsync(ISecretStore store, IMediator mediator, string? tenantId, bool includeTenantless, CancellationToken cancellationToken)
    {
        var now = _systemClock.UtcNow;

        var filter = new SecretFilter
        {
            Status = SecretStatus.Active,
            ExpiresAtLessThan = now
        };

        var secrets = (await store.FindManyAsync(filter, cancellationToken)).ToList();

        foreach (var secret in secrets)
        {
            // A shared store may return secrets of other tenants; each tenant's own pass updates and notifies them under its context.
            if (!BelongsToTenant(secret, tenantId, includeTenantless))
                continue;

            secret.Status = SecretStatus.Expired;
            secret.UpdatedAt = now;
            await store.UpdateAsync(secret, cancellationToken);
            await mediator.SendAsync(new SecretExpired(secret), cancellationToken);
        }
    }

    private static bool BelongsToTenant(Secret secret, string? tenantId, bool includeTenantless)
    {
        // A pass without tenant scopes (legacy fallback) is unrestricted.
        if (tenantId is null)
            return true;

        // Null, empty and "*" (tenant-agnostic) secrets have no individual tenant owner; only the designated first pass takes them.
        if (string.IsNullOrEmpty(secret.TenantId) || secret.TenantId == Tenant.AgnosticTenantId)
            return includeTenantless;

        return string.Equals(secret.TenantId, tenantId, StringComparison.Ordinal);
    }
}
