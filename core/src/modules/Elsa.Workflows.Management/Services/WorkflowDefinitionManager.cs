using Elsa.Common.Multitenancy;
using Elsa.Common.Models;
using Elsa.Mediator;
using Elsa.Mediator.Contracts;
using Elsa.Workflows.Management.Entities;
using Elsa.Workflows.Management.Exceptions;
using Elsa.Workflows.Management.Filters;
using Elsa.Workflows.Management.Models;
using Elsa.Workflows.Management.Notifications;

namespace Elsa.Workflows.Management.Services;

/// <inheritdoc />
public class WorkflowDefinitionManager(
    IWorkflowDefinitionStore store,
    INotificationSender notificationSender,
    IWorkflowDefinitionPublisher workflowPublisher) : IWorkflowDefinitionManager
{
    /// <inheritdoc />
    public async Task<long> DeleteAuthorizedAsync(WorkflowDefinitionDeletionPlan plan, CancellationToken cancellationToken = default)
    {
        if (!plan.IsComplete)
            throw new WorkflowDefinitionEditConflictException();
        if (plan.Deleted.Count == 0)
            return 0;

        var current = (await store.FindManyAsync(new WorkflowDefinitionFilter { DefinitionIds = plan.DefinitionIds }, cancellationToken)).ToArray();
        if (!plan.Matches(current) || !store.SupportsDeletion(plan) || plan.Deleted.Concat(plan.Promoted).Any(version => version.IsReadonly || version.IsSystem))
            throw new WorkflowDefinitionEditConflictException();

        // Keep the definition rows available for retry until dependent cleanup has succeeded.
        var ids = plan.Deleted.Select(version => version.Id).ToArray();
        await notificationSender.SendAsync(new WorkflowDefinitionVersionsDeleting(ids)
        {
            RequireCompleteTriggerCleanup = true
        }, NotificationStrategy.Sequential, cancellationToken);
        if (!await store.TryDeleteAsync(plan, cancellationToken))
            throw new WorkflowDefinitionEditConflictException();

        await notificationSender.SendAsync(new WorkflowDefinitionVersionsDeleted(ids) { DefinitionIds = plan.DefinitionIds }, cancellationToken);
        return ids.Length;
    }

    /// <inheritdoc />
    public async Task<long> DeleteByDefinitionIdAsync(string definitionId, CancellationToken cancellationToken = default)
    {
        await notificationSender.SendAsync(new WorkflowDefinitionDeleting(definitionId), cancellationToken);
        var filter = new WorkflowDefinitionFilter
        {
            DefinitionId = definitionId
        };
        var count = await store.DeleteAsync(filter, cancellationToken);
        await notificationSender.SendAsync(new WorkflowDefinitionDeleted(definitionId), cancellationToken);
        return count;
    }

    /// <inheritdoc />
    public async Task<bool> DeleteByIdAsync(string id, CancellationToken cancellationToken = default)
    {
        var filter = new WorkflowDefinitionFilter
        {
            Id = id
        };
        var definition = await store.FindAsync(filter, cancellationToken);

        if (definition == null)
            return false;

        return await DeleteVersionAsync(definition, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<long> BulkDeleteByDefinitionIdsAsync(IEnumerable<string> definitionIds, CancellationToken cancellationToken = default)
    {
        var definitionIdList = definitionIds.Distinct().ToList();
        await notificationSender.SendAsync(new WorkflowDefinitionsDeleting(definitionIdList), cancellationToken);
        var filter = new WorkflowDefinitionFilter
        {
            DefinitionIds = definitionIdList,
            IsReadonly = false
        };
        var deletedDefinitions = await store.FindSummariesAsync(filter, cancellationToken);
        var deletedScopes = deletedDefinitions.Select(x => (x.DefinitionId, TenantId: x.TenantId.NormalizeTenantId())).Distinct().ToList();
        var count = await store.DeleteAsync(filter, cancellationToken);
        await EnsureLastVersionIsLatestAsync(deletedScopes, cancellationToken);
        await notificationSender.SendAsync(new WorkflowDefinitionsDeleted(definitionIdList), cancellationToken);
        return count;
    }

    /// <inheritdoc />
    public async Task<long> BulkDeleteByIdsAsync(IEnumerable<string> ids, CancellationToken cancellationToken = default)
    {
        var idList = ids.ToList();
        var definitions = await store.FindSummariesAsync(new WorkflowDefinitionFilter
        {
            Ids = idList
        }, cancellationToken);
        var deletedScopes = definitions.Select(x => (x.DefinitionId, TenantId: x.TenantId.NormalizeTenantId())).Distinct().ToList();
        await notificationSender.SendAsync(new WorkflowDefinitionVersionsDeleting(idList), cancellationToken);
        var filter = new WorkflowDefinitionFilter
        {
            Ids = idList
        };
        var count = await store.DeleteAsync(filter, cancellationToken);
        await EnsureLastVersionIsLatestAsync(deletedScopes, cancellationToken);
        await notificationSender.SendAsync(new WorkflowDefinitionVersionsDeleted(idList), cancellationToken);
        return count;
    }

    /// <inheritdoc />
    public async Task<bool> DeleteVersionAsync(string definitionId, int versionToDelete, CancellationToken cancellationToken = default)
    {
        var filter = new WorkflowDefinitionFilter
        {
            DefinitionId = definitionId,
            VersionOptions = VersionOptions.SpecificVersion(versionToDelete)
        };
        var definitionToDelete = await store.FindAsync(filter, cancellationToken);

        if (definitionToDelete == null)
            return false;

        return await DeleteVersionAsync(definitionToDelete, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<bool> DeleteVersionAsync(WorkflowDefinition definitionToDelete, CancellationToken cancellationToken)
    {
        if (definitionToDelete.IsPublished)
        {
            try
            {
                await workflowPublisher.RetractAsync(definitionToDelete, cancellationToken);
            }
            catch (WorkflowDefinitionEditConflictException)
            {
                return false;
            }
        }

        await notificationSender.SendAsync(new WorkflowDefinitionVersionDeleting(definitionToDelete), cancellationToken);

        var filter = new WorkflowDefinitionFilter
        {
            Id = definitionToDelete.Id
        };
        var isDeleted = await store.DeleteAsync(filter, cancellationToken) > 0;

        if (!isDeleted)
            return false;

        await EnsureLastVersionIsLatestAsync(definitionToDelete.DefinitionId, definitionToDelete.TenantId, cancellationToken);
        await notificationSender.SendAsync(new WorkflowDefinitionVersionDeleted(definitionToDelete), cancellationToken);

        return isDeleted;
    }

    /// <inheritdoc />
    public Task<WorkflowDefinition> RevertVersionAsync(string definitionId, int version, CancellationToken cancellationToken = default)
    {
        return workflowPublisher.RevertVersionAsync(definitionId, version, cancellationToken);
    }

    private async Task EnsureLastVersionIsLatestAsync(IEnumerable<(string DefinitionId, string TenantId)> scopes, CancellationToken cancellationToken)
    {
        foreach (var (definitionId, tenantId) in scopes)
            await EnsureLastVersionIsLatestAsync(definitionId, tenantId, cancellationToken);
    }

    /// <summary>
    /// Ensures that the last surviving version of a workflow definition owned by the deleted version's tenant is marked as "IsLatest = true".
    /// </summary>
    private async Task EnsureLastVersionIsLatestAsync(string definitionId, string? ownerTenantId, CancellationToken cancellationToken)
    {
        var normalizedOwnerTenantId = ownerTenantId.NormalizeTenantId();
        var summaries = await store.FindSummariesAsync(new WorkflowDefinitionFilter
        {
            DefinitionId = definitionId
        }, cancellationToken);
        var lastSummary = summaries
            .Where(x => x.TenantId.NormalizeTenantId() == normalizedOwnerTenantId)
            .MaxBy(x => x.Version);

        if (lastSummary is null || lastSummary.IsLatest)
            return;

        var lastVersion = await store.FindAsync(new WorkflowDefinitionFilter
        {
            Id = lastSummary.Id
        }, cancellationToken);

        if (lastVersion is null || lastVersion.IsLatest)
            return;

        var promoted = lastVersion.ShallowClone();
        promoted.IsLatest = true;
        await store.SaveAsync(promoted, cancellationToken);
    }
}
