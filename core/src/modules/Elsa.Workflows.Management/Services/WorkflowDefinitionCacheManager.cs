using Elsa.Caching;
using Elsa.Common.Models;
using Elsa.Common.Multitenancy;
using Elsa.Workflows.Management.Filters;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Elsa.Workflows.Management.Services;

/// <inheritdoc />
public class WorkflowDefinitionCacheManager(ICacheManager cache, IHasher hasher, ITenantAccessor tenantAccessor, ILogger<WorkflowDefinitionCacheManager> logger)
    : IWorkflowDefinitionCacheManager
{
    /// <summary>
    /// Initializes a new instance without a logger. Failures of the invalidation after an ambient transaction completes are not logged.
    /// </summary>
    public WorkflowDefinitionCacheManager(ICacheManager cache, IHasher hasher, ITenantAccessor tenantAccessor)
        : this(cache, hasher, tenantAccessor, NullLogger<WorkflowDefinitionCacheManager>.Instance)
    {
    }

    /// <inheritdoc />
    public ICacheManager Cache => cache;

    /// <inheritdoc />
    public string CreateWorkflowDefinitionVersionCacheKey(string definitionId, VersionOptions versionOptions) => TenantPrefix() + $"WorkflowDefinition:{definitionId}:{versionOptions}";

    /// <inheritdoc />
    public string CreateWorkflowDefinitionFilterCacheKey(WorkflowDefinitionFilter filter)
    {
        var hash = hasher.Hash(filter);
        return TenantPrefix() + $"WorkflowDefinition:{hash}";
    }

    /// <inheritdoc />
    public string CreateWorkflowVersionCacheKey(string definitionId, VersionOptions versionOptions) => TenantPrefix() + $"Workflow:{definitionId}:{versionOptions}";

    /// <inheritdoc />
    public string CreateWorkflowVersionCacheKey(string definitionVersionId) => TenantPrefix() + $"Workflow:{definitionVersionId}";

    /// <inheritdoc />
    public string CreateWorkflowFilterCacheKey(WorkflowDefinitionFilter filter)
    {
        var hash = hasher.Hash(filter);
        return TenantPrefix() + $"Workflow:{hash}";
    }

    /// <inheritdoc />
    public string CreateWorkflowDefinitionVersionCacheKey(string definitionVersionId) => TenantPrefix() + $"WorkflowDefinition:{definitionVersionId}";

    /// <inheritdoc />
    public string CreateWorkflowDefinitionChangeTokenKey(string definitionId) => TenantPrefix() + $"WorkflowChangeToken:{definitionId}";

    /// <inheritdoc />
    public async Task EvictWorkflowDefinitionAsync(string definitionId, CancellationToken cancellationToken = default)
    {
        var changeTokenKey = CreateWorkflowDefinitionChangeTokenKey(definitionId);
        await AmbientTransactionCaching.InvalidateAsync(ct => cache.TriggerTokenAsync(changeTokenKey, ct), logger, cancellationToken);
    }

    private string TenantPrefix()
    {
        var tenantId = tenantAccessor.TenantId;
        return string.IsNullOrEmpty(tenantId) ? string.Empty : $"{tenantId}:";
    }
}