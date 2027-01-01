using Elsa.Common.Multitenancy;
using Elsa.Extensions;
using Elsa.Mediator.Contracts;
using Elsa.Tenants.Options;
using Elsa.Workflows.Activities;
using Elsa.Workflows.Management.Contracts;
using Elsa.Workflows.Management.Entities;
using Elsa.Workflows.Management.Filters;
using Elsa.Workflows.Management.Mappers;
using Elsa.Workflows.Management.Notifications;
using Elsa.Workflows.Management.Options;
using Elsa.Workflows.State;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Elsa.Workflows.Management.Services;

/// <inheritdoc />
public class WorkflowInstanceManager : IWorkflowInstanceManager
{
    private readonly IWorkflowInstanceStore store;
    private readonly IWorkflowInstanceFactory workflowInstanceFactory;
    private readonly INotificationSender notificationSender;
    private readonly WorkflowStateMapper workflowStateMapper;
    private readonly IWorkflowStateExtractor workflowStateExtractor;
    private readonly IWorkflowStateSerializer workflowStateSerializer;
    private readonly ITenantAccessor? tenantAccessor;
    private readonly bool tenancyEnabled;

    // SQL providers bind each ID as a parameter; stay under the ~2,100 parameter limit.
    private const int BatchSize = 500;

    /// <summary>
    /// Initializes a manager that does not consult an ambient tenant. Ownership checks then pass for every instance.
    /// </summary>
    [Obsolete("Use the constructor that accepts an ITenantAccessor. Removed in the next major version.")]
    public WorkflowInstanceManager(
        IWorkflowInstanceStore store,
        IWorkflowInstanceFactory workflowInstanceFactory,
        INotificationSender notificationSender,
        WorkflowStateMapper workflowStateMapper,
        IWorkflowStateExtractor workflowStateExtractor,
        IWorkflowStateSerializer workflowStateSerializer)
        : this(store, workflowInstanceFactory, notificationSender, workflowStateMapper, workflowStateExtractor, workflowStateSerializer, null!, Microsoft.Extensions.Options.Options.Create(new TenantsOptions()))
    {
    }

    /// <summary>
    /// Initializes a manager that consults <paramref name="tenantAccessor"/> for delete ownership
    /// and <paramref name="tenantsOptions"/> for whether ownership is enforced.
    /// This constructor is not in a released package; adding <paramref name="tenantsOptions"/> is an in-place change.
    /// </summary>
    [ActivatorUtilitiesConstructor]
    public WorkflowInstanceManager(
        IWorkflowInstanceStore store,
        IWorkflowInstanceFactory workflowInstanceFactory,
        INotificationSender notificationSender,
        WorkflowStateMapper workflowStateMapper,
        IWorkflowStateExtractor workflowStateExtractor,
        IWorkflowStateSerializer workflowStateSerializer,
        ITenantAccessor tenantAccessor,
        IOptions<TenantsOptions> tenantsOptions)
    {
        this.store = store;
        this.workflowInstanceFactory = workflowInstanceFactory;
        this.notificationSender = notificationSender;
        this.workflowStateMapper = workflowStateMapper;
        this.workflowStateExtractor = workflowStateExtractor;
        this.workflowStateSerializer = workflowStateSerializer;
        this.tenantAccessor = tenantAccessor;
        tenancyEnabled = tenantsOptions.Value.IsEnabled;
    }

    /// <inheritdoc />
    public async Task<WorkflowInstance?> FindByIdAsync(string instanceId, CancellationToken cancellationToken = default)
    {
        return await store.FindAsync(instanceId, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<WorkflowInstance?> FindAsync(WorkflowInstanceFilter filter, CancellationToken cancellationToken = default)
    {
        return await store.FindAsync(filter, cancellationToken);
    }

    public async Task<bool> ExistsAsync(string instanceId, CancellationToken cancellationToken = default)
    {
        var filter = new WorkflowInstanceFilter
        {
            Id = instanceId
        };
        var count = await store.CountAsync(filter, cancellationToken);
        return count > 0;
    }

    /// <inheritdoc />
    public async Task SaveAsync(WorkflowInstance workflowInstance, CancellationToken cancellationToken = default)
    {
        await store.SaveAsync(workflowInstance, cancellationToken);
        await notificationSender.SendAsync(new WorkflowInstanceSaved(workflowInstance), cancellationToken);
    }

    /// <inheritdoc />
    public async Task<WorkflowInstance> SaveAsync(WorkflowState workflowState, CancellationToken cancellationToken)
    {
        var workflowInstance = workflowStateMapper.Map(workflowState)!;
        await SaveAsync(workflowInstance, cancellationToken);
        return workflowInstance;
    }

    /// <inheritdoc />
    public async Task<WorkflowInstance> SaveAsync(WorkflowExecutionContext workflowExecutionContext, CancellationToken cancellationToken = default)
    {
        var workflowState = ExtractWorkflowState(workflowExecutionContext);
        return await SaveAsync(workflowState, cancellationToken);
    }

    public async Task CreateAsync(WorkflowInstance workflowInstance, CancellationToken cancellationToken = default)
    {
        await store.AddAsync(workflowInstance, cancellationToken);
        await notificationSender.SendAsync(new WorkflowInstanceSaved(workflowInstance), cancellationToken);
    }

    public async Task<WorkflowInstance> CreateAsync(WorkflowState workflowState, CancellationToken cancellationToken)
    {
        var workflowInstance = workflowStateMapper.Map(workflowState)!;
        await CreateAsync(workflowInstance, cancellationToken);
        return workflowInstance;
    }

    public async Task<WorkflowInstance> CreateAsync(WorkflowExecutionContext workflowExecutionContext, CancellationToken cancellationToken = default)
    {
        var workflowState = ExtractWorkflowState(workflowExecutionContext);
        return await CreateAsync(workflowState, cancellationToken);
    }

    /// <inheritdoc />
    public async Task UpdateAsync(WorkflowInstance workflowInstance, CancellationToken cancellationToken = default)
    {
        await store.UpdateAsync(workflowInstance, cancellationToken);
        await notificationSender.SendAsync(new WorkflowInstanceSaved(workflowInstance), cancellationToken);
    }

    public async Task<WorkflowInstance> UpdateAsync(WorkflowState workflowState, CancellationToken cancellationToken)
    {
        var workflowInstance = workflowStateMapper.Map(workflowState)!;
        await UpdateAsync(workflowInstance, cancellationToken);
        return workflowInstance;
    }

    /// <inheritdoc />
    public async Task<bool> DeleteAsync(WorkflowInstanceFilter filter, CancellationToken cancellationToken = default)
    {
        var scopedFilter = filter.AsTenantScoped();
        var owned = (await store.FindManyAsync(scopedFilter, cancellationToken))
            .Where(instance => Owns(instance.TenantId))
            .ToList();

        if (owned.Count == 0)
        {
            return false;
        }

        var ids = owned.Select(instance => instance.Id).ToList();
        var total = await DeleteOwnedIdsAsync(ids, cancellationToken);
        return total > 0;
    }

    /// <inheritdoc />
    public async Task<long> BulkDeleteAsync(WorkflowInstanceFilter filter, CancellationToken cancellationToken = default)
    {
        var scopedFilter = filter.AsTenantScoped();
        var ids = (await store.SummarizeManyAsync(scopedFilter, cancellationToken))
            .Where(summary => Owns(summary.TenantId))
            .Select(summary => summary.Id)
            .ToList();

        if (ids.Count == 0)
        {
            return 0;
        }

        return await DeleteOwnedIdsAsync(ids, cancellationToken);
    }

    /// <inheritdoc />
    public WorkflowState ExtractWorkflowState(WorkflowExecutionContext workflowExecutionContext)
    {
        return workflowStateExtractor.Extract(workflowExecutionContext);
    }

    /// <inheritdoc />
    public string SerializeWorkflowState(WorkflowState workflowState)
    {
        return workflowStateSerializer.Serialize(workflowState);
    }

    /// <inheritdoc />
    public async Task<WorkflowInstance> CreateAndCommitWorkflowInstanceAsync(Workflow workflow, WorkflowInstanceOptions? options = null, CancellationToken cancellationToken = default)
    {
        var workflowInstance = CreateWorkflowInstance(workflow, options);
        await CreateAsync(workflowInstance, cancellationToken);
        return workflowInstance;
    }

    /// <inheritdoc />
    public WorkflowInstance CreateWorkflowInstance(Workflow workflow, WorkflowInstanceOptions? options = null)
    {
        return workflowInstanceFactory.CreateWorkflowInstance(workflow, options);
    }

    private async Task<long> DeleteOwnedIdsAsync(IReadOnlyList<string> ids, CancellationToken cancellationToken)
    {
        var total = 0L;
        foreach (var batch in ids.Chunk(BatchSize))
        {
            await notificationSender.SendAsync(new WorkflowInstancesDeleting([..batch]), cancellationToken);
            var count = await store.DeleteAsync(new WorkflowInstanceFilter { Ids = [..batch] }, cancellationToken);
            if (count > 0)
            {
                await notificationSender.SendAsync(new WorkflowInstancesDeleted([..batch]), cancellationToken);
            }

            total += count;
        }

        return total;
    }

    private bool Owns(string? tenantId) =>
        TenantVisibility.CanWrite(tenantId, tenantAccessor, typeof(WorkflowInstance), tenancyEnabled);
}
