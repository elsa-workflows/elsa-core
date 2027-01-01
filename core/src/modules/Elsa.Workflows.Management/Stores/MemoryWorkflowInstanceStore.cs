using System.Diagnostics.CodeAnalysis;
using Elsa.Common.Models;
using Elsa.Common.Multitenancy;
using Elsa.Common.Services;
using Elsa.Extensions;
using Elsa.Tenants.Options;
using Elsa.Workflows.Management.Entities;
using Elsa.Workflows.Management.Exceptions;
using Elsa.Workflows.Management.Filters;
using Elsa.Workflows.Management.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Elsa.Workflows.Management.Stores;

/// <summary>
/// A non-persistent memory store for saving and loading <see cref="WorkflowInstance"/> entities.
/// </summary>
public class MemoryWorkflowInstanceStore : IWorkflowInstanceStore
{
    private readonly MemoryStore<WorkflowInstance> _store;
    private readonly ITenantAccessor? _tenantAccessor;
    private readonly bool _tenancyEnabled;

    /// <summary>
    /// Constructor.
    /// </summary>
    public MemoryWorkflowInstanceStore(MemoryStore<WorkflowInstance> store, ITenantAccessor? tenantAccessor = null)
        : this(store, tenantAccessor, tenancyEnabled: true)
    {
    }

    /// <summary>
    /// Initializes the store with ambient tenant isolation and the host tenancy switch.
    /// This constructor is not in a released package; adding <paramref name="tenantsOptions"/> is an in-place DI ctor.
    /// </summary>
    [ActivatorUtilitiesConstructor]
    public MemoryWorkflowInstanceStore(MemoryStore<WorkflowInstance> store, ITenantAccessor tenantAccessor, IOptions<TenantsOptions> tenantsOptions)
        : this(store, tenantAccessor, tenantsOptions.Value.IsEnabled)
    {
    }

    private MemoryWorkflowInstanceStore(MemoryStore<WorkflowInstance> store, ITenantAccessor? tenantAccessor, bool tenancyEnabled)
    {
        _store = store;
        _tenantAccessor = tenantAccessor;
        _tenancyEnabled = tenancyEnabled;
    }

    /// <inheritdoc />
    public ValueTask<WorkflowInstance?> FindAsync(WorkflowInstanceFilter filter, CancellationToken cancellationToken = default)
    {
        var entity = _store.Query(query => Filter(query, filter)).Select(Clone).FirstOrDefault();
        return ValueTask.FromResult(entity);
    }

    /// <inheritdoc />
    public ValueTask<Page<WorkflowInstance>> FindManyAsync(WorkflowInstanceFilter filter, PageArgs pageArgs, CancellationToken cancellationToken = default)
    {
        var count = _store.Query(query => Filter(query, filter)).LongCount();
        var entities = _store.Query(query => Filter(query, filter).Paginate(pageArgs)).Select(Clone).ToList();
        var page = Page.Of(entities, count);
        return ValueTask.FromResult(page);
    }

    /// <inheritdoc />
    public ValueTask<Page<WorkflowInstance>> FindManyAsync<TOrderBy>(WorkflowInstanceFilter filter, PageArgs pageArgs, WorkflowInstanceOrder<TOrderBy> order, CancellationToken cancellationToken = default)
    {
        var count = _store.Query(query => Filter(query, filter)).LongCount();
        var entities = _store.Query(query => Filter(query, filter).OrderBy(order).Paginate(pageArgs)).Select(Clone).ToList();
        var page = Page.Of(entities, count);
        return ValueTask.FromResult(page);
    }

    /// <inheritdoc />
    public ValueTask<IEnumerable<WorkflowInstance>> FindManyAsync(WorkflowInstanceFilter filter, CancellationToken cancellationToken = default)
    {
        var entities = _store.Query(query => Filter(query, filter)).Select(Clone).ToList().AsEnumerable();
        return ValueTask.FromResult(entities);
    }

    /// <inheritdoc />
    public ValueTask<IEnumerable<WorkflowInstance>> FindManyAsync<TOrderBy>(WorkflowInstanceFilter filter, WorkflowInstanceOrder<TOrderBy> order, CancellationToken cancellationToken = default)
    {
        var entities = _store.Query(query => Filter(query, filter).OrderBy(order)).Select(Clone).ToList().AsEnumerable();
        return ValueTask.FromResult(entities);
    }

    /// <inheritdoc />
    public ValueTask<long> CountAsync(WorkflowInstanceFilter filter, CancellationToken cancellationToken = default)
    {
        var count = _store.Query(query => Filter(query, filter)).LongCount();
        return new(count);
    }

    /// <inheritdoc />
    public async ValueTask<Page<WorkflowInstanceSummary>> SummarizeManyAsync(WorkflowInstanceFilter filter, PageArgs pageArgs, CancellationToken cancellationToken = default)
    {
        var page = await FindManyAsync(filter, pageArgs, cancellationToken);
        return new(page.Items.Select(WorkflowInstanceSummary.FromInstance).ToList(), page.TotalCount);
    }

    /// <inheritdoc />
    public async ValueTask<Page<WorkflowInstanceSummary>> SummarizeManyAsync<TOrderBy>(WorkflowInstanceFilter filter, PageArgs pageArgs, WorkflowInstanceOrder<TOrderBy> order, CancellationToken cancellationToken = default)
    {
        var page = await FindManyAsync(filter, pageArgs, order, cancellationToken);
        return new(page.Items.Select(WorkflowInstanceSummary.FromInstance).ToList(), page.TotalCount);
    }

    /// <inheritdoc />
    public async ValueTask<IEnumerable<WorkflowInstanceSummary>> SummarizeManyAsync(WorkflowInstanceFilter filter, CancellationToken cancellationToken = default)
    {
        var entities = await FindManyAsync(filter, cancellationToken);
        return entities.Select(WorkflowInstanceSummary.FromInstance);
    }

    /// <inheritdoc />
    public async ValueTask<IEnumerable<WorkflowInstanceSummary>> SummarizeManyAsync<TOrderBy>(WorkflowInstanceFilter filter, WorkflowInstanceOrder<TOrderBy> order, CancellationToken cancellationToken = default)
    {
        var entities = await FindManyAsync(filter, order, cancellationToken);
        return entities.Select(WorkflowInstanceSummary.FromInstance);
    }

    /// <inheritdoc />
    public ValueTask<IEnumerable<string>> FindManyIdsAsync(WorkflowInstanceFilter filter, CancellationToken cancellationToken = default)
    {
        var entities = _store.Query(query => Filter(query, filter)).Select(x => x.Id).ToList().AsEnumerable();
        return ValueTask.FromResult(entities);
    }

    /// <inheritdoc />
    public async ValueTask<Page<string>> FindManyIdsAsync(WorkflowInstanceFilter filter, PageArgs pageArgs, CancellationToken cancellationToken = default)
    {
        var page = await FindManyAsync(filter, pageArgs, cancellationToken);
        var ids = page.Items.Select(x => x.Id).ToList();
        return new(ids, page.TotalCount);
    }

    /// <inheritdoc />
    public async ValueTask<Page<string>> FindManyIdsAsync<TOrderBy>(WorkflowInstanceFilter filter, PageArgs pageArgs, WorkflowInstanceOrder<TOrderBy> order, CancellationToken cancellationToken = default)
    {
        var page = await FindManyAsync(filter, pageArgs, order, cancellationToken);
        var ids = page.Items.Select(x => x.Id).ToList();
        return new(ids, page.TotalCount);
    }

    /// <inheritdoc />
    public ValueTask SaveAsync(WorkflowInstance instance, CancellationToken cancellationToken = default)
    {
        lock (_store.Sync)
        {
            ApplyCurrentTenant(instance);
            _store.Save(Clone(instance), x => x.Id);
        }
        return ValueTask.CompletedTask;
    }

    public ValueTask AddAsync(WorkflowInstance instance, CancellationToken cancellationToken = default)
    {
        lock (_store.Sync)
        {
            ApplyCurrentTenant(instance);
            if (!_store.TryAdd(Clone(instance), GetId))
            {
                throw new WorkflowInstanceAlreadyExistsException(instance.Id);
            }
        }
        return ValueTask.CompletedTask;
    }

    public ValueTask UpdateAsync(WorkflowInstance instance, CancellationToken cancellationToken = default)
    {
        lock (_store.Sync)
            _store.Update(Clone(instance), GetId);
        return ValueTask.CompletedTask;
    }

    /// <inheritdoc />
    public ValueTask SaveManyAsync(IEnumerable<WorkflowInstance> instances, CancellationToken cancellationToken = default)
    {
        lock (_store.Sync)
        {
            var instanceList = instances.ToList();
            foreach (var instance in instanceList)
                ApplyCurrentTenant(instance);
            _store.SaveMany(instanceList.Select(Clone), GetId);
        }
        return ValueTask.CompletedTask;
    }

    /// <inheritdoc />
    public ValueTask<long> DeleteAsync(WorkflowInstanceFilter filter, CancellationToken cancellationToken = default)
    {
        lock (_store.Sync)
        {
            var records = _store.List().AsQueryable();
            var scoped = _tenantAccessor == null
                ? records.WhereVisibleToTenant(CurrentTenantId)
                : records.WhereOwnedByTenant(_tenantAccessor, _tenancyEnabled);
            var query = filter.Apply(scoped);
            var count = _store.DeleteMany(query, x => x.Id);
            return ValueTask.FromResult(count);
        }
    }

    /// <inheritdoc />
    public Task UpdateUpdatedTimestampAsync(string workflowInstanceId, DateTimeOffset value, CancellationToken cancellationToken = default)
    {
        lock (_store.Sync)
        {
            var workflowInstance = _store.Find(x => x.Id == workflowInstanceId && TenantVisibility.IsVisible(x.TenantId, CurrentTenantId));

            if (workflowInstance == null)
                throw new InvalidOperationException($"Workflow instance with ID '{workflowInstanceId}' does not exist.");

            workflowInstance.UpdatedAt = value;
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    /// <remarks>
    /// <paramref name="allowFinishedCancelled"/> is unused: drain no longer promotes Finished/Cancelled (#8419).
    /// The parameter remains so the 3.8.4 signature stays binary-compatible.
    /// </remarks>
    public ValueTask<bool> TryMarkInterruptedAsync(string workflowInstanceId, CancellationToken cancellationToken = default, bool allowFinishedCancelled = false)
    {
        // Same lock as Save/Update so a runner's terminal persist cannot land between the
        // tenant/status check and the Interrupted mutations. Every condition is evaluated
        // once inside this lock — then mutate, with nothing after.
        lock (_store.Sync)
        {
            var instance = _store.Find(x => x.Id == workflowInstanceId && TenantVisibility.IsVisible(x.TenantId, CurrentTenantId));
            if (instance is null || instance.Status == WorkflowStatus.Finished)
                return ValueTask.FromResult(false);

            instance.Status = WorkflowStatus.Running;
            instance.SubStatus = WorkflowSubStatus.Interrupted;
            instance.IsExecuting = false;
            return ValueTask.FromResult(true);
        }
    }

    /// <inheritdoc />
    public ValueTask<bool> TryTransitionSubStatusAsync(
        string workflowInstanceId,
        WorkflowSubStatus expected,
        DateTimeOffset? expectedUpdatedAt,
        WorkflowSubStatus next,
        DateTimeOffset stampedAt,
        CancellationToken cancellationToken = default)
    {
        if (!expected.IsPermittedSubStatusTransition(next))
            return ValueTask.FromResult(false);

        // Same lock as Save/Update so a runner's commit cannot land between the predicate and the column writes.
        lock (_store.Sync)
        {
            var instance = _store.Find(x => x.Id == workflowInstanceId && TenantVisibility.IsVisible(x.TenantId, CurrentTenantId));
            if (instance is null
                || instance.Status != WorkflowStatus.Running
                || instance.SubStatus != expected
                || (expectedUpdatedAt is { } expectedStamp && instance.UpdatedAt != expectedStamp)
                || (next == WorkflowSubStatus.Cancelling && (instance.IsExecuting || instance.SubStatus == WorkflowSubStatus.Executing)))
                return ValueTask.FromResult(false);

            instance.SubStatus = next;
            instance.UpdatedAt = stampedAt;
            return ValueTask.FromResult(true);
        }
    }

    private static string GetId(WorkflowInstance workflowInstance) => workflowInstance.Id;

    private static WorkflowInstance Clone(WorkflowInstance instance)
    {
        BackfillStateTenant(instance);
        return new()
        {
            Id = instance.Id,
            TenantId = instance.TenantId,
            DefinitionId = instance.DefinitionId,
            DefinitionVersionId = instance.DefinitionVersionId,
            Version = instance.Version,
            ParentWorkflowInstanceId = instance.ParentWorkflowInstanceId,
            Status = instance.Status,
            SubStatus = instance.SubStatus,
            IsExecuting = instance.IsExecuting,
            CorrelationId = instance.CorrelationId,
            Name = instance.Name,
            IncidentCount = instance.IncidentCount,
            IsSystem = instance.IsSystem,
            CreatedAt = instance.CreatedAt,
            UpdatedAt = instance.UpdatedAt,
            FinishedAt = instance.FinishedAt,
            WorkflowState = instance.WorkflowState
        };
    }

    private static void BackfillStateTenant(WorkflowInstance instance)
    {
        // States persisted before WorkflowState.TenantId existed deserialize without one; the entity is the owner of record.
        // Only a concrete entity tenant is injected; the default tenant ("") adds nothing and would
        // change the serialized state, breaking admission fingerprints recorded at creation.
        if (instance.WorkflowState != null && !string.IsNullOrEmpty(instance.TenantId))
            instance.WorkflowState.TenantId ??= instance.TenantId;
    }

    private string CurrentTenantId => _tenantAccessor?.TenantId ?? Tenant.DefaultTenantId;

    [RequiresUnreferencedCode("Calls Elsa.Workflows.Management.Filters.WorkflowInstanceFilter.Apply(IQueryable<WorkflowInstance>)")]
    private IQueryable<WorkflowInstance> Filter(IQueryable<WorkflowInstance> query, WorkflowInstanceFilter filter) =>
        filter.Apply(query.WhereVisibleToTenant(CurrentTenantId, filter.TenantAgnostic));

    private void ApplyCurrentTenant(WorkflowInstance instance)
    {
        if (instance.TenantId != Tenant.AgnosticTenantId)
            instance.TenantId ??= CurrentTenantId;
    }
}
