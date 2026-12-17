using Elsa.Workflows.Activities;
using Elsa.Workflows.Management.Entities;
using Elsa.Workflows.Runtime.Entities;
using Elsa.Workflows.Runtime.Filters;
using Elsa.Workflows.Runtime.Notifications;

namespace Elsa.Workflows.Runtime;

/// <summary>
/// The reconcile operations that Elsa's <see cref="TriggerIndexer"/> performs for the triggers of tenant-agnostic ("*") workflow
/// definitions (docs/adr/2026-11-20-tenant-agnostic-workflows-share-one-row-per-unscheduled-trigger.md), which are not part of the
/// public <see cref="ITriggerIndexer"/> contract: the shared rows are reconciled on tenant activation, after deletions and in the
/// per-tenant fan-out. Callers resolve this interface instead of downcasting the indexer to Elsa's concrete class, so that a host
/// that registers its own <see cref="ITriggerIndexer"/> decides visibly: one that implements this interface keeps the reconciliation
/// (a forwarding decorator forwards its public methods here and delegates the members of this interface to the wrapped indexer), and
/// one that does not skips it with a warning rather than silently.
/// </summary>
public interface ISharedTriggerReconciler
{
    /// <summary>
    /// Indexes the triggers of the specified workflow definition. For a tenant-agnostic definition, <paramref name="allTenants"/> selects
    /// whether its scheduled triggers are reconciled for every active tenant or for the current tenant only.
    /// </summary>
    /// <param name="definition">The workflow definition.</param>
    /// <param name="allTenants">Whether the scheduled triggers of a tenant-agnostic definition are reconciled for every active tenant.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    Task<IndexedWorkflowTriggers> IndexTriggersAsync(WorkflowDefinition definition, bool allTenants, CancellationToken cancellationToken = default);

    /// <summary>
    /// Reconciles the trigger rows of tenant-agnostic workflow definitions for the tenant that is activating: the shared rows of every
    /// published tenant-agnostic definition version that is not in <paramref name="indexedVersionIds"/>, then this tenant's copies of them,
    /// then removes and unschedules this tenant's scheduled rows whose definition version is no longer published.
    /// </summary>
    /// <param name="indexedVersionIds">The IDs of the definition versions that the activation has already indexed.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    Task ReconcileSharedDefinitionsOnActivationAsync(IReadOnlySet<string> indexedVersionIds, CancellationToken cancellationToken = default);

    /// <summary>
    /// After the current tenant deleted versions of its own workflow definitions, reconciles its scheduled rows of the published
    /// tenant-agnostic definitions with the same IDs, which the tenant may have stopped overriding.
    /// </summary>
    /// <param name="definitionIds">The IDs of the definitions whose versions were deleted.</param>
    /// <param name="replaceExistingCopies">
    /// Whether the tenant's existing copies are replaced rather than kept when unchanged. A deletion by definition ID unschedules every
    /// scheduled row of that ID in the tenant, the copies included, so they must be scheduled again; deleting versions leaves them alone.
    /// </param>
    /// <param name="cancellationToken">The cancellation token.</param>
    Task ReconcileTenantCopiesAfterDeletionAsync(IEnumerable<string> definitionIds, bool replaceExistingCopies, CancellationToken cancellationToken = default);

    /// <summary>
    /// Forgets what this process derived from the tenant-agnostic definition version, after a provider import changed it in place.
    /// </summary>
    /// <param name="workflowDefinitionVersionId">The ID of the definition version.</param>
    void ForgetSharedDefinitionVersion(string workflowDefinitionVersionId);

    /// <summary>
    /// Reconciles the copies of the scheduled triggers of a tenant-agnostic definition for the tenant whose scope the reconciler was
    /// resolved from: the per-tenant work of the fan-out that publishes a tenant-agnostic definition. The tenant gets no copies when
    /// its database does not hold the version as published.
    /// </summary>
    /// <param name="sharedWorkflow">The tenant-agnostic workflow.</param>
    /// <param name="scheduledTriggers">Its scheduled triggers.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The result for the tenant, or <c>null</c> when the tenant has no copies and gets none.</returns>
    Task<IndexedWorkflowTriggers?> ReconcileTenantCopiesForCurrentTenantAsync(Workflow sharedWorkflow, IReadOnlyCollection<StoredTrigger> scheduledTriggers, CancellationToken cancellationToken);

    /// <summary>
    /// Adds the copies of the scheduled triggers of a tenant-agnostic definition that the tenant whose scope the reconciler was resolved
    /// from is missing: the per-tenant work of the repair of a partly published definition. Existing copies are kept as they are, and keep
    /// their jobs, so the start time of a timer does not move.
    /// </summary>
    /// <param name="sharedWorkflow">The tenant-agnostic workflow.</param>
    /// <param name="scheduledTriggers">Its scheduled triggers.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The result for the tenant, or <c>null</c> when the tenant has no copies and gets none.</returns>
    Task<IndexedWorkflowTriggers?> RepairMissingTenantCopiesAsync(Workflow sharedWorkflow, IReadOnlyCollection<StoredTrigger> scheduledTriggers, CancellationToken cancellationToken);

    /// <summary>
    /// Removes and unschedules the copies of the tenant whose scope the reconciler was resolved from that match the filter: the per-tenant
    /// work of deleting tenant-agnostic definition versions.
    /// </summary>
    /// <param name="copyFilter">The filter of the copies to remove, narrowed to the shared versions by the caller.</param>
    /// <param name="requireCompleteCleanup">
    /// Whether a failure to remove a copy must fail the deletion. Either way, the version groups of this tenant after a failing one are
    /// not tried; the fan-out that calls this per tenant logs the failure and continues with the next tenant, and rethrows the failures
    /// once every tenant has been tried when the deletion requires the complete cleanup.
    /// </param>
    /// <param name="cancellationToken">The cancellation token.</param>
    Task DeleteTenantCopiesAsync(TriggerFilter copyFilter, bool requireCompleteCleanup, CancellationToken cancellationToken);
}
