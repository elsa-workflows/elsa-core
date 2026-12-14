using Elsa.Common;
using Elsa.Common.Multitenancy;
using Elsa.Workflows.Activities;
using Elsa.Workflows.Management.Contracts;
using Elsa.Workflows.Management.Entities;
using Elsa.Workflows.Management.Options;
using Elsa.Workflows.State;

namespace Elsa.Workflows.Management.Services;

/// <inheritdoc />
public class WorkflowInstanceFactory(
    IIdentityGenerator identityGenerator,
    ISystemClock systemClock,
    ITenantAccessor? tenantAccessor = null) : IWorkflowInstanceFactory
{
    /// <summary>
    /// Preserves the pre-3.12 two-parameter constructor signature for consumers compiled against it.
    /// </summary>
    public WorkflowInstanceFactory(IIdentityGenerator identityGenerator, ISystemClock systemClock)
        : this(identityGenerator, systemClock, null)
    {
    }

    /// <inheritdoc />
    public WorkflowState CreateWorkflowState(Workflow workflow, WorkflowInstanceOptions? options = null)
    {
        var now = systemClock.UtcNow;
        var tenantId = tenantAccessor?.TenantId;
        return new()
        {
            Id = string.IsNullOrEmpty(options?.WorkflowInstanceId) ? identityGenerator.GenerateId() : options.WorkflowInstanceId,
            DefinitionId = workflow.Identity.DefinitionId,
            DefinitionVersionId = workflow.Identity.Id,
            DefinitionVersion = workflow.Identity.Version,
            CorrelationId = options?.CorrelationId,
            Name = options?.Name,
            Input = options?.Input ?? new Dictionary<string, object>(),
            Properties = options?.Properties ?? new Dictionary<string, object>(),
            Status = WorkflowStatus.Running,
            SubStatus = WorkflowSubStatus.Pending,
            CreatedAt = now,
            UpdatedAt = now,
            ParentWorkflowInstanceId = options?.ParentWorkflowInstanceId,
            IsSystem = workflow.IsSystem,

            // The owning tenant is stamped at creation so the first serialization already carries it and
            // store-level backfills stay no-ops for new rows. The default tenant ("") is omitted, keeping
            // its JSON byte-identical to states persisted before this field existed (ADR 0008).
            TenantId = string.IsNullOrEmpty(tenantId) ? null : tenantId
        };
    }

    /// <inheritdoc />
    public WorkflowInstance CreateWorkflowInstance(Workflow workflow, WorkflowInstanceOptions? options = null)
    {
        var workflowState = CreateWorkflowState(workflow, options);
        return new()
        {
            Id = workflowState.Id,
            ParentWorkflowInstanceId = workflowState.ParentWorkflowInstanceId,
            WorkflowState = workflowState,

            // The row must carry the same owner tenant as its state: TenantId is a concurrency token
            // and a query-filter value, so inserting the entity default while the state carries the
            // owning tenant makes every later state save conflict with the stored row.
            TenantId = workflowState.TenantId,
            DefinitionId = workflowState.DefinitionId,
            DefinitionVersionId = workflowState.DefinitionVersionId,
            Version = workflowState.DefinitionVersion,
            CorrelationId = workflowState.CorrelationId,
            Name = workflowState.Name,
            Status = workflowState.Status,
            SubStatus = workflowState.SubStatus,
            IncidentCount = workflowState.Incidents.Count,
            IsSystem = workflowState.IsSystem,
            CreatedAt = workflowState.CreatedAt,
            UpdatedAt = workflowState.UpdatedAt,
            FinishedAt = workflowState.FinishedAt,
        };
    }
}