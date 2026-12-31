using System.Security.Claims;
using Elsa.Common.Multitenancy;
using Elsa.Workflows.Api.Constants;
using Elsa.Workflows.Api.Requirements;
using Elsa.Workflows.Management;
using Elsa.Workflows.Management.Entities;
using Elsa.Workflows.Management.Filters;
using Elsa.Workflows.Management.Models;
using Microsoft.AspNetCore.Authorization;

namespace Elsa.Workflows.Api.Endpoints.WorkflowDefinitions;

internal static class WorkflowDefinitionMutationAuthorization
{
    public static async Task<bool> CanMutateAsync(
        this IAuthorizationService authorizationService,
        ClaimsPrincipal user,
        IEnumerable<WorkflowDefinition> definitions)
    {
        foreach (var definition in definitions)
        {
            var result = await authorizationService.AuthorizeAsync(user, new NotReadOnlyResource(definition), AuthorizationPolicies.NotReadOnlyPolicy);
            if (!result.Succeeded)
                return false;
        }

        return true;
    }

    /// <summary>
    /// Selects, for one definition ID, the versions a publish compares and retires. A tenant view also shows the "*"
    /// versions that share the ID. The tenant's own latest version is the one to publish, and only that tenant's
    /// versions are targets: the publish leaves the "*" versions unchanged, so they are not part of the edit-rights
    /// check either. When the only latest version is a "*" one, the "*" versions are returned, so the edit-rights
    /// check still refuses a tenant that tries to publish them.
    /// </summary>
    public static WorkflowDefinition[] SelectPublishTargets(this IEnumerable<WorkflowDefinition> versions)
    {
        var visible = versions.ToArray();
        var latest = visible.Where(version => version.IsLatest).ToArray();
        var toPublish = latest.FirstOrDefault(version => version.TenantId != Tenant.AgnosticTenantId) ?? latest.FirstOrDefault();
        if (toPublish == null)
            return visible;

        var ownerTenantId = toPublish.TenantId.NormalizeTenantId();
        return visible.Where(version => TenantVisibility.CanReplace(version.TenantId, ownerTenantId)).ToArray();
    }

    public static async Task<WorkflowDefinitionDeletionPlan> PlanDeletionAsync(
        this IWorkflowDefinitionStore store,
        ICollection<WorkflowDefinition> versions,
        CancellationToken cancellationToken)
    {
        if (versions.Count == 0)
            return new(versions, versions);

        var definitionIds = versions.Select(version => version.DefinitionId).Distinct().ToList();
        var relatedVersions = await store.FindManyAsync(new WorkflowDefinitionFilter { DefinitionIds = definitionIds }, cancellationToken);
        return new(versions, relatedVersions);
    }

    public static Task<bool> CanDeleteAsync(this IAuthorizationService authorizationService, ClaimsPrincipal user, WorkflowDefinitionDeletionPlan plan) =>
        authorizationService.CanMutateAsync(user, plan.Deleted.Concat(plan.Promoted));
}
