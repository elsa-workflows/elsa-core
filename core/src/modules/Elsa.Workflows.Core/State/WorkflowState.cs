using System.ComponentModel.DataAnnotations.Schema;
using Elsa.Workflows.Models;

namespace Elsa.Workflows.State;

/// <summary>
/// Represents the current state of a workflow. 
/// </summary>
public class WorkflowState
{
    /// <summary>
    /// Gets or sets the ID.
    /// </summary>
    public string Id { get; set; } = null!;

    /// <summary>
    /// The workflow definition ID.
    /// </summary>
    public string DefinitionId { get; set; } = null!;

    /// <summary>
    /// The workflow definition version ID.
    /// </summary>
    public string DefinitionVersionId { get; set; } = null!;

    /// <summary>
    /// The workflow definition version.
    /// </summary>
    public int DefinitionVersion { get; set; }

    /// <summary>
    /// The ID of the parent workflow.
    /// </summary>
    public string? ParentWorkflowInstanceId { get; set; }

    /// <summary>
    /// The ID of the tenant that owns the workflow instance.
    /// </summary>
    /// <remarks>
    /// The workflow definition can be tenant-agnostic (<c>*</c>) while the instance belongs to a concrete tenant.
    /// The tenant is carried with the state so every runtime that receives only a <see cref="WorkflowState"/>
    /// can restore the owner tenant. States persisted before this field existed deserialize as
    /// <c>null</c> and keep loading as before.
    /// </remarks>
    /// <remarks>
    /// New states are stamped at creation by <c>WorkflowInstanceFactory</c> from the ambient tenant (the
    /// default tenant <c>""</c> is omitted so its JSON stays byte-identical to pre-tenant states), and stores
    /// backfill <c>null</c> from their row's concrete tenant on load. Restoring a suspended parent does not
    /// switch the ambient tenant accessor, so child workflows spawned during a resumed execution see the
    /// caller's ambient tenant. When upgrading from a version without this field, instances in the middle of
    /// an admission checkpoint (whose fingerprints were recorded over tenant-less JSON) must complete before
    /// upgrading; afterwards, concrete-tenanted rows are backfilled on load and re-fingerprint correctly.
    /// </remarks>
    public string? TenantId { get; set; }

    /// <summary>
    /// The correlation ID of the workflow, if any.
    /// </summary>
    public string? CorrelationId { get; set; }
    
    /// <summary>
    /// Gets or sets the name of the workflow instance.
    /// </summary>
    public string? Name { get; set; }

    /// <summary>
    /// The status of the workflow.
    /// </summary>
    public WorkflowStatus Status { get; set; }

    /// <summary>
    /// The sub status of the workflow.
    /// </summary>
    public WorkflowSubStatus SubStatus { get; set; }
    
    /// <summary>
    /// Gets or sets a value indicating whether the workflow instance is actively executing. 
    /// </summary>
    public bool IsExecuting { get; set; }
    
    /// <summary>
    /// Collected bookmarks.
    /// </summary>
    [NotMapped]
    public ICollection<Bookmark> Bookmarks { get; set; } = new List<Bookmark>();

    /// <summary>
    /// A collection of incidents that may have occurred during execution.
    /// </summary>
    public ICollection<ActivityIncident> Incidents { get; set; } = new List<ActivityIncident>();

    /// <summary>
    /// Gets or sets the value indicating whether the workflow is a system workflow.
    /// </summary>
    public bool IsSystem { get; set; }

    /// <summary>
    /// A list of callbacks that activities registered in order to be notified when the activities they scheduled complete. 
    /// </summary>
    public ICollection<CompletionCallbackState> CompletionCallbacks { get; set; } = new List<CompletionCallbackState>();

    /// <summary>
    /// A flattened list of <see cref="ActivityExecutionContextState"/> objects, representing the various active "call stacks" of the workflow.
    /// </summary>
    [NotMapped]
    public ICollection<ActivityExecutionContextState> ActivityExecutionContexts { get; set; } = new List<ActivityExecutionContextState>();

    /// <summary>
    /// A list of scheduled activities.
    /// </summary>
    public ICollection<ActivityWorkItemState> ScheduledActivities { get; set; } = new List<ActivityWorkItemState>();

    /// <summary>
    /// The current execution log sequence number.
    /// </summary>
    public long ExecutionLogSequence { get; set; }

    /// <summary>
    /// A dictionary of inputs sent to the workflow.
    /// </summary>
    public IDictionary<string, object> Input { get; set; } = new Dictionary<string, object>();

    /// <summary>
    /// A dictionary of outputs produced by the workflow.
    /// </summary>
    public IDictionary<string, object> Output { get; set; } = new Dictionary<string, object>();

    /// <summary>
    /// A global property bag that contains properties set by application code and/or activities.
    /// </summary>
    public IDictionary<string, object> Properties { get; set; } = new Dictionary<string, object>();

    /// <summary>
    /// The created time of the workflow.
    /// </summary>
    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>
    /// The last updated time of the workflow.
    /// </summary>
    public DateTimeOffset UpdatedAt { get; set; }

    /// <summary>
    /// The finished time of the workflow.
    /// </summary>
    public DateTimeOffset? FinishedAt { get; set; }
}