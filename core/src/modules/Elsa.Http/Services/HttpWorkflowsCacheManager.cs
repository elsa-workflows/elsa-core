using Elsa.Caching;
using Elsa.Common.Multitenancy;
using Elsa.Http.Bookmarks;
using Elsa.Workflows;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Http.Services;

/// <inheritdoc />
public class HttpWorkflowsCacheManager(ICacheManager cache, IHasher bookmarkHasher, ITenantAccessor tenantAccessor, IServiceScopeFactory? serviceScopeFactory = null) : IHttpWorkflowsCacheManager
{
    public static readonly string SharedChangeTokenKey = $"{typeof(HttpWorkflowsCacheManager).FullName}:shared:changeToken";

    /// <summary>
    /// Initializes a new instance without tenant-specific cache invalidation.
    /// </summary>
    public HttpWorkflowsCacheManager(ICacheManager cache, IHasher bookmarkHasher)
        : this(cache, bookmarkHasher, new DefaultTenantAccessor())
    {
    }

    /// <inheritdoc />
    public ICacheManager Cache => cache;

    /// <inheritdoc />
    public Task EvictWorkflowAsync(string workflowDefinitionId, CancellationToken cancellationToken = default) =>
        EvictAsync(GetWorkflowChangeTokenKey(workflowDefinitionId), cancellationToken);

    /// <inheritdoc />
    public Task EvictTriggerAsync(string bookmarkHash, CancellationToken cancellationToken = default) =>
        EvictAsync(GetTriggerChangeTokenKey(bookmarkHash), cancellationToken);

    /// <inheritdoc />
    public string GetWorkflowChangeTokenKey(string workflowDefinitionId) => TenantPrefix() + $"{GetType().FullName}:workflow:{workflowDefinitionId}:changeToken";

    /// <inheritdoc />
    public string GetTriggerChangeTokenKey(string bookmarkHash) => TenantPrefix() + $"{GetType().FullName}:trigger:{bookmarkHash}:changeToken";

    /// <inheritdoc />
    public string ComputeBookmarkHash(string path, string method)
    {
        var bookmarkPayload = new HttpEndpointBookmarkPayload(path, method);
        return bookmarkHasher.Hash(HttpStimulusNames.HttpEndpoint, bookmarkPayload);
    }

    private async Task EvictAsync(string changeTokenKey, CancellationToken cancellationToken)
    {
        await cache.TriggerTokenAsync(SharedChangeTokenKey, cancellationToken);

        if (tenantAccessor.Tenant != null || serviceScopeFactory == null)
        {
            await cache.TriggerTokenAsync(changeTokenKey, cancellationToken);
            return;
        }

        await cache.TriggerTokenAsync(changeTokenKey, cancellationToken);
        await using var scope = serviceScopeFactory.CreateAsyncScope();
        var tenantsProvider = scope.ServiceProvider.GetRequiredService<ITenantsProvider>();
        var tenantIds = (await tenantsProvider.ListAsync(cancellationToken)).Select(x => x.Id.NormalizeTenantId()).Append(Tenant.DefaultTenantId).Distinct();
        foreach (var tenantId in tenantIds)
            await cache.TriggerTokenAsync(TenantPrefix(tenantId) + changeTokenKey, cancellationToken);
    }

    private string TenantPrefix() => TenantPrefix(tenantAccessor.TenantId);

    private static string TenantPrefix(string? tenantId) => string.IsNullOrEmpty(tenantId) ? string.Empty : $"{tenantId}:";
}
