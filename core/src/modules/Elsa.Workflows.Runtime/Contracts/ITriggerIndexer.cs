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
    /// Repairs the scheduled triggers of an already published workflow whose indexing failed partly: every active tenant of a
    /// tenant-agnostic definition gets the scheduled copies it is missing, and every persisted scheduled copy is scheduled again, so that a
    /// copy whose scheduling failed after it was stored gets its job back. Existing copies are kept as they are, so the start time of a
    /// timer does not move. For a workflow that is not tenant-agnostic, this is the same as indexing.
    /// </summary>
    /// <returns>The result of the current tenant, or <c>null</c> when the tenant has no copies of the definition.</returns>
    Task<IndexedWorkflowTriggers?> RepairScheduledTriggersAsync(Workflow workflow, CancellationToken cancellationToken = default);

    /// <summary>
    /// Returns triggers for the specified workflow definition.
    /// </summary>
    /// <param name="workflow">The workflow.</param>
    /// <param name="cancellationToken">An optional cancellation token.</param>
    /// <returns>A collection of triggers.</returns>
    Task<IEnumerable<StoredTrigger>> GetTriggersAsync(Workflow workflow, CancellationToken cancellationToken = default);
}