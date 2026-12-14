using Elsa.Common.Models;
using Elsa.Workflows.Management.Entities;
using Elsa.Workflows.Management.Filters;
using Elsa.Workflows.Management.Models;
using Elsa.Workflows.Models;
using JetBrains.Annotations;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Primitives;

namespace Elsa.Workflows.Management.Services;

/// <summary>
/// Decorates an <see cref="IWorkflowDefinitionService"/> with caching capabilities.
/// </summary>
[UsedImplicitly]
public class CachingWorkflowDefinitionService(
    IWorkflowDefinitionService decoratedService, 
    IWorkflowDefinitionCacheManager cacheManager, 
    IWorkflowDefinitionStore workflowDefinitionStore,
    IMaterializerRegistry materializerRegistry) : IWorkflowDefinitionService
{
    /// <inheritdoc />
    public Task<WorkflowGraph> MaterializeWorkflowAsync(WorkflowDefinition definition, CancellationToken cancellationToken = default)
    {
        return decoratedService.MaterializeWorkflowAsync(definition, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<WorkflowDefinition?> FindWorkflowDefinitionAsync(string definitionId, VersionOptions versionOptions, CancellationToken cancellationToken = default)
    {
        var cacheKey = cacheManager.CreateWorkflowDefinitionVersionCacheKey(definitionId, versionOptions);

        var (definition, _) = await FindFromCacheAsync(cacheKey,
            () => decoratedService.FindWorkflowDefinitionAsync(definitionId, versionOptions, cancellationToken),
            x => x.DefinitionId,
            definitionId);
        return definition;
    }

    /// <inheritdoc />
    public async Task<WorkflowDefinition?> FindWorkflowDefinitionAsync(string definitionVersionId, CancellationToken cancellationToken = default)
    {
        var cacheKey = cacheManager.CreateWorkflowDefinitionVersionCacheKey(definitionVersionId);
        var (definition, _) = await FindFromCacheAsync(cacheKey,
            () => decoratedService.FindWorkflowDefinitionAsync(definitionVersionId, cancellationToken),
            x => x.DefinitionId);
        return definition;
    }

    /// <inheritdoc />
    public Task<WorkflowDefinition?> FindWorkflowDefinitionAsync(WorkflowDefinitionHandle handle, CancellationToken cancellationToken = default)
    {
        var filter = handle.ToFilter();
        return FindWorkflowDefinitionAsync(filter, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<WorkflowDefinition?> FindWorkflowDefinitionAsync(WorkflowDefinitionFilter filter, CancellationToken cancellationToken = default)
    {
        var cacheKey = cacheManager.CreateWorkflowDefinitionFilterCacheKey(filter);
        var (definition, _) = await FindFromCacheAsync(cacheKey,
            () => decoratedService.FindWorkflowDefinitionAsync(filter, cancellationToken),
            x => x.DefinitionId);
        return definition;
    }

    /// <inheritdoc />
    public async Task<WorkflowGraph?> FindWorkflowGraphAsync(string definitionId, VersionOptions versionOptions, CancellationToken cancellationToken = default)
    {
        var cacheKey = cacheManager.CreateWorkflowVersionCacheKey(definitionId, versionOptions);
        var (graph, _) = await FindFromCacheAsync(cacheKey,
            () => decoratedService.FindWorkflowGraphAsync(definitionId, versionOptions, cancellationToken),
            x => x.Workflow.Identity.DefinitionId,
            definitionId);
        return graph;
    }

    /// <inheritdoc />
    public async Task<WorkflowGraph?> FindWorkflowGraphAsync(string definitionVersionId, CancellationToken cancellationToken = default)
    {
        // The version-id definition lookup re-reads the row. Materialize once under the shared per-version-id key,
        // instead of sending FindWorkflowGraphAsync (store read plus materialization) through that re-read.
        var (definition, changeToken) = await FindCachedDefinitionAsync(definitionVersionId, cancellationToken);
        return await FindWorkflowGraphForDefinitionAsync(definition, changeToken, cancellationToken);
    }

    /// <inheritdoc />
    public Task<WorkflowGraph?> FindWorkflowGraphAsync(WorkflowDefinitionHandle definitionHandle, CancellationToken cancellationToken = default)
    {
        var filter = definitionHandle.ToFilter();
        return FindWorkflowGraphAsync(filter, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<WorkflowGraph?> FindWorkflowGraphAsync(WorkflowDefinitionFilter filter, CancellationToken cancellationToken = default)
    {
        // Resolve the definition first (already cached by FindWorkflowDefinitionAsync) so the
        // WorkflowGraph ends up under the stable per-version-ID key rather than a filter-hash key
        // that can never be shared with the other FindWorkflowGraphAsync overloads.
        var (definition, changeToken) = await FindCachedDefinitionAsync(filter, cancellationToken);
        return await FindWorkflowGraphForDefinitionAsync(definition, changeToken, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<IEnumerable<WorkflowGraph>> FindWorkflowGraphsAsync(WorkflowDefinitionFilter filter, CancellationToken cancellationToken = default)
    {
        var workflowDefinitions = await workflowDefinitionStore.FindManyAsync(filter, cancellationToken);
        var workflowGraphs = new List<WorkflowGraph>();
        foreach (var workflowDefinition in workflowDefinitions)
        {
            var workflowGraph = await FindWorkflowGraphForDefinitionAsync(workflowDefinition, resolutionToken: null, cancellationToken);
            if (workflowGraph != null)
                workflowGraphs.Add(workflowGraph);
        }

        return workflowGraphs;
    }

    /// <inheritdoc />
    public async Task<WorkflowGraphFindResult> TryFindWorkflowGraphAsync(string definitionId, VersionOptions versionOptions, CancellationToken cancellationToken = default)
    {
        var (definition, changeToken) = await FindCachedDefinitionAsync(definitionId, versionOptions, cancellationToken);
        var workflowGraph = await FindWorkflowGraphForDefinitionAsync(definition, changeToken, cancellationToken);
        return new(definition, workflowGraph);
    }

    /// <inheritdoc />
    public async Task<WorkflowGraphFindResult> TryFindWorkflowGraphAsync(string definitionVersionId, CancellationToken cancellationToken = default)
    {
        var (definition, changeToken) = await FindCachedDefinitionAsync(definitionVersionId, cancellationToken);
        var workflowGraph = await FindWorkflowGraphForDefinitionAsync(definition, changeToken, cancellationToken);
        return new(definition, workflowGraph);
    }

    /// <inheritdoc />
    public Task<WorkflowGraphFindResult> TryFindWorkflowGraphAsync(WorkflowDefinitionHandle definitionHandle, CancellationToken cancellationToken = default)
    {
        var filter = definitionHandle.ToFilter();
        return TryFindWorkflowGraphAsync(filter, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<WorkflowGraphFindResult> TryFindWorkflowGraphAsync(WorkflowDefinitionFilter filter, CancellationToken cancellationToken = default)
    {
        var (definition, changeToken) = await FindCachedDefinitionAsync(filter, cancellationToken);
        var workflowGraph = await FindWorkflowGraphForDefinitionAsync(definition, changeToken, cancellationToken);
        return new(definition, workflowGraph);
    }

    /// <inheritdoc />
    public async Task<IEnumerable<WorkflowGraphFindResult>> TryFindWorkflowGraphsAsync(WorkflowDefinitionFilter filter, CancellationToken cancellationToken = default)
    {
        var workflowDefinitions = await workflowDefinitionStore.FindManyAsync(filter, cancellationToken);
        var results = new List<WorkflowGraphFindResult>();
        foreach (var workflowDefinition in workflowDefinitions)
        {
            var workflowGraph = await FindWorkflowGraphForDefinitionAsync(workflowDefinition, resolutionToken: null, cancellationToken);
            results.Add(new WorkflowGraphFindResult(workflowDefinition, workflowGraph));
        }

        return results;
    }

    private Task<(WorkflowDefinition? Value, IChangeToken? ChangeToken)> FindCachedDefinitionAsync(string definitionId, VersionOptions versionOptions, CancellationToken cancellationToken)
    {
        var cacheKey = cacheManager.CreateWorkflowDefinitionVersionCacheKey(definitionId, versionOptions);
        return FindFromCacheAsync(cacheKey,
            () => decoratedService.FindWorkflowDefinitionAsync(definitionId, versionOptions, cancellationToken),
            static x => x.DefinitionId,
            definitionId);
    }

    private Task<(WorkflowDefinition? Value, IChangeToken? ChangeToken)> FindCachedDefinitionAsync(string definitionVersionId, CancellationToken cancellationToken)
    {
        var cacheKey = cacheManager.CreateWorkflowDefinitionVersionCacheKey(definitionVersionId);
        return FindFromCacheAsync(cacheKey,
            () => decoratedService.FindWorkflowDefinitionAsync(definitionVersionId, cancellationToken),
            static x => x.DefinitionId);
    }

    private Task<(WorkflowDefinition? Value, IChangeToken? ChangeToken)> FindCachedDefinitionAsync(WorkflowDefinitionFilter filter, CancellationToken cancellationToken)
    {
        var cacheKey = cacheManager.CreateWorkflowDefinitionFilterCacheKey(filter);
        return FindFromCacheAsync(cacheKey,
            () => decoratedService.FindWorkflowDefinitionAsync(filter, cancellationToken),
            static x => x.DefinitionId);
    }

    private async Task<(T? Value, IChangeToken? ChangeToken)> FindFromCacheAsync<T>(string cacheKey, Func<Task<T?>> getObjectFunc, Func<T, string> getChangeTokenKeyFunc, string? knownDefinitionId = null) where T : class
    {
        if (AmbientTransactionCaching.BypassesCache)
            return (await getObjectFunc(), null);

        var cache = cacheManager.Cache;
        IChangeToken? boundToken = null;
        var value = await cache.FindOrCreateAsync(cacheKey, AmbientTransactionCaching.ScopeFactory<T?>(cache, async entry =>
        {
            entry.SetAbsoluteExpiration(cache.CachingOptions.Value.CacheDuration);

            // Take the token before the read when the definition id is already known. A publish,
            // retract or delete during the read then cancels this token instead of leaving the
            // stale row bound to a fresh one (the late-read race). Version-id and filter lookups
            // pass null and learn the id from the stored row.
            IChangeToken? preReadToken = null;
            if (knownDefinitionId != null)
            {
                preReadToken = cache.GetToken(cacheManager.CreateWorkflowDefinitionChangeTokenKey(knownDefinitionId));
            }

            var obj = await getObjectFunc();
            if (obj == null)
            {
                // Don't cache "not found": no change token can be bound to it, so it would outlive a later publish.
                DoNotCache(entry);
                boundToken = preReadToken;
                return obj;
            }

            if (preReadToken != null)
            {
                entry.AddExpirationToken(preReadToken);
                boundToken = preReadToken;
                return obj;
            }

            // Version-id and filter lookups learn the definition id from the row, so the token can only be
            // taken after the first read. The second read is deliberate: a signal during the first read
            // replaces the token, and the later row is what shows that. It repeats a definition read, not
            // graph materialization.
            var changeTokenKey = cacheManager.CreateWorkflowDefinitionChangeTokenKey(getChangeTokenKeyFunc(obj));
            var changeToken = cache.GetToken(changeTokenKey);
            var confirmed = await getObjectFunc();
            if (confirmed == null || changeToken.HasChanged || getChangeTokenKeyFunc(confirmed) != getChangeTokenKeyFunc(obj))
            {
                DoNotCache(entry);
                boundToken = changeToken.HasChanged
                    ? changeToken
                    : new CancellationChangeToken(new CancellationToken(canceled: true));
                return confirmed;
            }

            entry.AddExpirationToken(changeToken);
            boundToken = changeToken;
            return confirmed;
        }));

        return (value, boundToken);
    }

    /// <summary>
    /// Expires the entry on commit so the value is returned to this caller and not stored.
    /// </summary>
    private static void DoNotCache(ICacheEntry entry)
    {
        entry.AddExpirationToken(new CancellationChangeToken(new CancellationToken(canceled: true)));
    }

    /// <summary>
    /// Returns the <see cref="WorkflowGraph"/> for the given definition, using the per-version-ID cache entry
    /// that is shared with <see cref="FindWorkflowGraphAsync(string,CancellationToken)"/>.
    /// Returns <c>null</c> when the definition is <c>null</c> or its materializer is unavailable.
    /// <paramref name="resolutionToken"/> is the token that covered the definition read. A signal during that
    /// read has already cancelled it; binding a fresh token would cache a stale graph.
    /// </summary>
    private async Task<WorkflowGraph?> FindWorkflowGraphForDefinitionAsync(WorkflowDefinition? definition, IChangeToken? resolutionToken, CancellationToken cancellationToken)
    {
        if (definition == null)
            return null;

        if (!materializerRegistry.IsMaterializerAvailable(definition.MaterializerName))
            return null;

        if (AmbientTransactionCaching.BypassesCache)
            return await MaterializeWorkflowAsync(definition, cancellationToken);

        var cacheKey = cacheManager.CreateWorkflowVersionCacheKey(definition.Id);
        var cache = cacheManager.Cache;
        return await cache.GetOrCreateAsync(cacheKey, AmbientTransactionCaching.ScopeFactory<WorkflowGraph>(cache, async entry =>
        {
            entry.SetAbsoluteExpiration(cache.CachingOptions.Value.CacheDuration);

            // Carry the definition read's token. Store reads (FindMany) have none, so take one
            // before materializing; a signal during materialization then drops the entry.
            var changeToken = resolutionToken ?? cache.GetToken(cacheManager.CreateWorkflowDefinitionChangeTokenKey(definition.DefinitionId));
            var graph = await MaterializeWorkflowAsync(definition, cancellationToken);
            entry.AddExpirationToken(changeToken);
            return graph;
        }));
    }

}