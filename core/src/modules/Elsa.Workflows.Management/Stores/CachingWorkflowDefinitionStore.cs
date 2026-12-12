using Elsa.Caching;
using Elsa.Common.Models;
using Elsa.Common.Multitenancy;
using Elsa.Workflows.Management.Entities;
using Elsa.Workflows.Management.Filters;
using Elsa.Workflows.Management.Models;
using Elsa.Workflows.Management.Services;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Elsa.Workflows.Management.Stores;

/// <summary>
/// A decorator for <see cref="IWorkflowDefinitionStore"/> that caches workflow definitions.
/// </summary>
public class CachingWorkflowDefinitionStore(
    IWorkflowDefinitionStore decoratedStore,
    ICacheManager cacheManager,
    IHasher hasher,
    ITenantAccessor tenantAccessor,
    ILogger<CachingWorkflowDefinitionStore> logger) : IWorkflowDefinitionStore
{
    /// <summary>
    /// Initializes a new instance without a logger. Failures of the invalidation after an ambient transaction completes are not logged.
    /// </summary>
    public CachingWorkflowDefinitionStore(IWorkflowDefinitionStore decoratedStore, ICacheManager cacheManager, IHasher hasher, ITenantAccessor tenantAccessor)
        : this(decoratedStore, cacheManager, hasher, tenantAccessor, NullLogger<CachingWorkflowDefinitionStore>.Instance)
    {
    }

    private static readonly string CacheInvalidationTokenKey = typeof(CachingWorkflowDefinitionStore).FullName!;

    /// <summary>
    /// Gets the local reconciliation token for a tenant's workflow-definition view.
    /// </summary>
    internal static string GetTenantReconciliationTokenKey(string tenantId) => $"{CacheInvalidationTokenKey}:Reconcile:{tenantId}";

    /// <inheritdoc />
    public async Task<WorkflowDefinition?> FindAsync(WorkflowDefinitionFilter filter, CancellationToken cancellationToken = default)
    {
        var cacheKey = hasher.Hash(filter);
        return await GetOrCreateAsync(cacheKey, () => decoratedStore.FindAsync(filter, cancellationToken));
    }

    /// <inheritdoc />
    public async Task<WorkflowDefinition?> FindAsync<TOrderBy>(WorkflowDefinitionFilter filter, WorkflowDefinitionOrder<TOrderBy> order, CancellationToken cancellationToken = default)
    {
        var cacheKey = hasher.Hash(filter, order);
        return await GetOrCreateAsync(cacheKey, () => decoratedStore.FindAsync(filter, order, cancellationToken));
    }

    /// <inheritdoc />
    public async Task<Page<WorkflowDefinition>> FindManyAsync(WorkflowDefinitionFilter filter, PageArgs pageArgs, CancellationToken cancellationToken = default)
    {
        var cacheKey = hasher.Hash(filter, pageArgs);
        return (await GetOrCreateAsync(cacheKey, () => decoratedStore.FindManyAsync(filter, pageArgs, cancellationToken)))!;
    }

    /// <inheritdoc />
    public async Task<Page<WorkflowDefinition>> FindManyAsync<TOrderBy>(WorkflowDefinitionFilter filter, WorkflowDefinitionOrder<TOrderBy> order, PageArgs pageArgs, CancellationToken cancellationToken = default)
    {
        var cacheKey = hasher.Hash(filter, order, pageArgs);
        return (await GetOrCreateAsync(cacheKey, () => decoratedStore.FindManyAsync(filter, order, pageArgs, cancellationToken)))!;
    }

    /// <inheritdoc />
    public async Task<IEnumerable<WorkflowDefinition>> FindManyAsync(WorkflowDefinitionFilter filter, CancellationToken cancellationToken = default)
    {
        var cacheKey = hasher.Hash(filter);
        return (await GetOrCreateAsync(cacheKey, async () => (await decoratedStore.FindManyAsync(filter, cancellationToken)).ToList()))!;
    }

    /// <inheritdoc />
    public async Task<IEnumerable<WorkflowDefinition>> FindManyAsync<TOrderBy>(WorkflowDefinitionFilter filter, WorkflowDefinitionOrder<TOrderBy> order, CancellationToken cancellationToken = default)
    {
        var cacheKey = hasher.Hash(filter, order);
        return (await GetOrCreateAsync(cacheKey, async () => (await decoratedStore.FindManyAsync(filter, order, cancellationToken)).ToList()))!;
    }

    /// <inheritdoc />
    public async Task<Page<WorkflowDefinitionSummary>> FindSummariesAsync(WorkflowDefinitionFilter filter, PageArgs pageArgs, CancellationToken cancellationToken = default)
    {
        var cacheKey = hasher.Hash(filter, pageArgs);
        return (await GetOrCreateAsync(cacheKey, () => decoratedStore.FindSummariesAsync(filter, pageArgs, cancellationToken)))!;
    }

    /// <inheritdoc />
    public async Task<Page<WorkflowDefinitionSummary>> FindSummariesAsync<TOrderBy>(WorkflowDefinitionFilter filter, WorkflowDefinitionOrder<TOrderBy> order, PageArgs pageArgs, CancellationToken cancellationToken = default)
    {
        var cacheKey = hasher.Hash(filter, order, pageArgs);
        return (await GetOrCreateAsync(cacheKey, () => decoratedStore.FindSummariesAsync(filter, order, pageArgs, cancellationToken)))!;
    }

    /// <inheritdoc />
    public async Task<IEnumerable<WorkflowDefinitionSummary>> FindSummariesAsync(WorkflowDefinitionFilter filter, CancellationToken cancellationToken = default)
    {
        var cacheKey = hasher.Hash(filter);
        return (await GetOrCreateAsync(cacheKey, () => decoratedStore.FindSummariesAsync(filter, cancellationToken)))!;
    }

    /// <inheritdoc />
    public async Task<IEnumerable<WorkflowDefinitionSummary>> FindSummariesAsync<TOrderBy>(WorkflowDefinitionFilter filter, WorkflowDefinitionOrder<TOrderBy> order, CancellationToken cancellationToken = default)
    {
        var cacheKey = hasher.Hash(filter, order);
        return (await GetOrCreateAsync(cacheKey, () => decoratedStore.FindSummariesAsync(filter, order, cancellationToken)))!;
    }

    /// <inheritdoc />
    public async Task<WorkflowDefinition?> FindLastVersionAsync(WorkflowDefinitionFilter filter, CancellationToken cancellationToken)
    {
        var cacheKey = hasher.Hash(filter);
        return await GetOrCreateAsync(cacheKey, () => decoratedStore.FindLastVersionAsync(filter, cancellationToken));
    }

    /// <inheritdoc />
    public async Task SaveAsync(WorkflowDefinition definition, CancellationToken cancellationToken = default)
    {
        await decoratedStore.SaveAsync(definition, cancellationToken);
        await InvalidateAsync(cancellationToken);
    }

    /// <inheritdoc />
    public async Task<bool> TryAddAsync(WorkflowDefinition definition, CancellationToken cancellationToken = default)
    {
        var added = await decoratedStore.TryAddAsync(definition, cancellationToken);
        if (added)
            await InvalidateAsync(cancellationToken);

        return added;
    }

    /// <inheritdoc />
    public async Task<bool> TryRetractAsync(WorkflowDefinition expected, CancellationToken cancellationToken = default)
    {
        var retracted = await decoratedStore.TryRetractAsync(expected, cancellationToken);
        if (retracted)
            await InvalidateAsync(cancellationToken);

        return retracted;
    }

    /// <inheritdoc />
    public async Task<bool> TryPublishAsync(WorkflowDefinition definition, Func<IReadOnlyCollection<WorkflowDefinition>, bool> matchesExpected,
        CancellationToken cancellationToken = default)
    {
        var published = await decoratedStore.TryPublishAsync(definition, matchesExpected, cancellationToken);
        if (published)
            await InvalidateAsync(cancellationToken);

        return published;
    }

    /// <inheritdoc />
    public async Task<bool> TryPromoteExistingDraftAsync(WorkflowDefinition definition, Func<IReadOnlyCollection<WorkflowDefinition>, bool> matchesExpected,
        CancellationToken cancellationToken = default)
    {
        var promoted = await decoratedStore.TryPromoteExistingDraftAsync(definition, matchesExpected, cancellationToken);
        if (promoted)
        {
            await InvalidateAsync(cancellationToken);
        }

        return promoted;
    }

    /// <inheritdoc />
    public bool SupportsDeletion(WorkflowDefinitionDeletionPlan plan) => decoratedStore.SupportsDeletion(plan);

    /// <inheritdoc />
    public async Task<bool> TryDeleteAsync(WorkflowDefinitionDeletionPlan plan, CancellationToken cancellationToken = default)
    {
        var deleted = await decoratedStore.TryDeleteAsync(plan, cancellationToken);
        if (deleted)
            await InvalidateAsync(cancellationToken);

        return deleted;
    }

    /// <inheritdoc />
    public async Task<WorkflowDefinitionUpdateResult> TryUpdateLatestAsync(
        WorkflowDefinitionFilter filter,
        Func<WorkflowDefinition, bool> matchesExpected,
        Func<WorkflowDefinition, WorkflowDefinition> update,
        CancellationToken cancellationToken = default)
    {
        var result = await decoratedStore.TryUpdateLatestAsync(filter, matchesExpected, update, cancellationToken);

        if (result.Outcome == WorkflowDefinitionUpdateOutcome.Updated)
            await InvalidateAsync(cancellationToken);

        return result;
    }

    /// <inheritdoc />
    public async Task SaveManyAsync(IEnumerable<WorkflowDefinition> definitions, CancellationToken cancellationToken = default)
    {
        await decoratedStore.SaveManyAsync(definitions, cancellationToken);
        await InvalidateAsync(cancellationToken);
    }

    /// <inheritdoc />
    public async Task<long> DeleteAsync(WorkflowDefinitionFilter filter, CancellationToken cancellationToken = default)
    {
        var result = await decoratedStore.DeleteAsync(filter, cancellationToken);
        await InvalidateAsync(cancellationToken);
        return result;
    }

    /// <inheritdoc />
    public async Task<bool> AnyAsync(WorkflowDefinitionFilter filter, CancellationToken cancellationToken = default)
    {
        var cacheKey = hasher.Hash(nameof(AnyAsync), filter);
        return await GetOrCreateAsync(cacheKey, () => decoratedStore.AnyAsync(filter, cancellationToken));
    }

    /// <inheritdoc />
    public async Task<long> CountDistinctAsync(CancellationToken cancellationToken = default)
    {
        var cacheKey = hasher.Hash(nameof(CountDistinctAsync));
        return await GetOrCreateAsync(cacheKey, () => decoratedStore.CountDistinctAsync(cancellationToken));
    }

    /// <inheritdoc />
    public async Task<bool> GetIsNameUnique(string name, string? definitionId = null, CancellationToken cancellationToken = default)
    {
        var cacheKey = hasher.Hash(nameof(GetIsNameUnique), name, definitionId);
        return await GetOrCreateAsync(cacheKey, () => decoratedStore.GetIsNameUnique(name, definitionId, cancellationToken));
    }

    private ValueTask InvalidateAsync(CancellationToken cancellationToken) =>
        AmbientTransactionCaching.InvalidateAsync(ct => cacheManager.TriggerTokenAsync(CacheInvalidationTokenKey, ct), logger, cancellationToken);

    private async Task<T?> GetOrCreateAsync<T>(string key, Func<Task<T>> factory)
    {
        if (AmbientTransactionCaching.BypassesCache)
            return await factory();

        var tenantId = tenantAccessor.TenantId;
        var tenantIdPrefix = !string.IsNullOrEmpty(tenantId) ? $"{tenantId}:" : string.Empty;
        var internalKey = $"{tenantIdPrefix}{typeof(T).Name}:{key}";
        return await cacheManager.FindOrCreateAsync(internalKey, AmbientTransactionCaching.ScopeFactory<T>(cacheManager, async entry =>
        {
            entry.AddExpirationToken(cacheManager.GetToken(CacheInvalidationTokenKey));
            entry.AddExpirationToken(cacheManager.GetToken(GetTenantReconciliationTokenKey(tenantId)));
            entry.SetSlidingExpiration(cacheManager.CachingOptions.Value.CacheDuration);
            return await factory();
        }));
    }

}
