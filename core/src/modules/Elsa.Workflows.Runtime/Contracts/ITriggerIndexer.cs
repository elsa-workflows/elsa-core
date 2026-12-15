using Elsa.Workflows.Activities;
using Elsa.Workflows.Management.Entities;
using Elsa.Workflows.Runtime.Entities;
using Elsa.Workflows.Runtime.Filters;
using Elsa.Workflows.Runtime.Notifications;

namespace Elsa.Workflows.Runtime;

/// <summary>
/// Extracts triggers from workflow definitions.
/// </summary>
public interface ITriggerIndexer
{
    /// <summary>
    /// Removes triggers matching the specified filter.
    /// </summary>
    Task DeleteTriggersAsync(TriggerFilter filter, CancellationToken cancellationToken = default);

    /// <summary>
    /// Indexes triggers of the specified workflow.
    /// </summary>
    Task<IndexedWorkflowTriggers> IndexTriggersAsync(WorkflowDefinition definition, CancellationToken cancellationToken = default);
    
    /// <summary>
    /// Indexes triggers of the specified workflow.
    /// </summary>
    Task<IndexedWorkflowTriggers> IndexTriggersAsync(Workflow workflow, CancellationToken cancellationToken = default);

    /// <summary>
    /// Repairs the triggers of an already published tenant-agnostic workflow whose indexing failed partly: every active tenant gets the
    /// scheduled copies it is missing, which are then scheduled, and the missing shared rows are restored when the caller holds the
    /// <see cref="Elsa.Common.Multitenancy.SharedTenantWriteScope"/> for <see cref="Elsa.Workflows.Runtime.Entities.StoredTrigger"/>. Existing rows and copies
    /// are kept as they are and keep their jobs, so the start time of a timer does not move. For any other workflow, this does nothing.
    /// </summary>
    /// <param name="workflow">The published workflow. Only its identity is used: the triggers are derived from the version as it is persisted, so the caller authorizes that version.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <remarks>
    /// The default implementation does nothing: an indexer that does not reconcile per-tenant copies has none to repair.
    /// </remarks>
    /// <returns>The result of the current tenant, or <c>null</c> when nothing was repaired for it.</returns>
    Task<IndexedWorkflowTriggers?> RepairScheduledTriggersAsync(Workflow workflow, CancellationToken cancellationToken = default) => Task.FromResult<IndexedWorkflowTriggers?>(null);

    /// <summary>
    /// Returns triggers for the specified workflow definition.
    /// </summary>
    /// <param name="workflow">The workflow.</param>
    /// <param name="cancellationToken">An optional cancellation token.</param>
    /// <returns>A collection of triggers.</returns>
    Task<IEnumerable<StoredTrigger>> GetTriggersAsync(Workflow workflow, CancellationToken cancellationToken = default);
}