using Elsa.Common.Entities;
using Elsa.Common.Models;
using Elsa.Common.Multitenancy;
using Elsa.Common.Services;
using Elsa.Extensions;
using Elsa.Workflows.Runtime.Entities;
using Elsa.Workflows.Runtime.Filters;
using Elsa.Workflows.Runtime.OrderDefinitions;

namespace Elsa.Workflows.Runtime.Stores;

/// <inheritdoc />
/// <remarks>
/// Ambient tenant is applied here rather than in callers.
/// EF owns that via <c>SetTenantIdFilter</c> / <c>ApplyTenantId</c>; Memory must compensate.
/// Workflow execution log contracts have no TenantAgnostic flag, so isolation always applies (EF query filter).
/// </remarks>
public class MemoryWorkflowExecutionLogStore : IWorkflowExecutionLogStore
{
    private readonly MemoryStore<WorkflowExecutionLogRecord> _store;
    private readonly ITenantAccessor? _tenantAccessor;

    /// <summary>
    /// Initializes a new instance of the <see cref="MemoryWorkflowExecutionLogStore"/> class.
    /// </summary>
    public MemoryWorkflowExecutionLogStore(MemoryStore<WorkflowExecutionLogRecord> store) : this(store, null)
    {
    }

    /// <summary>
    /// Initializes the store with ambient tenant isolation.
    /// </summary>
    public MemoryWorkflowExecutionLogStore(MemoryStore<WorkflowExecutionLogRecord> store, ITenantAccessor? tenantAccessor)
    {
        _store = store;
        _tenantAccessor = tenantAccessor;
    }

    /// <inheritdoc />
    public Task AddAsync(WorkflowExecutionLogRecord record, CancellationToken cancellationToken = default)
    {
        Write([record], insertOnly: true);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task AddManyAsync(IEnumerable<WorkflowExecutionLogRecord> records, CancellationToken cancellationToken = default)
    {
        Write(records, insertOnly: true);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task SaveAsync(WorkflowExecutionLogRecord record, CancellationToken cancellationToken = default)
    {
        Write([record], insertOnly: false);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task SaveManyAsync(IEnumerable<WorkflowExecutionLogRecord> records, CancellationToken cancellationToken = default)
    {
        Write(records, insertOnly: false);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task<WorkflowExecutionLogRecord?> FindAsync(WorkflowExecutionLogRecordFilter filter, CancellationToken cancellationToken = default)
    {
        var result = _store.Query(query => Filter(query, filter).OrderByTimestampThenSequence()).FirstOrDefault()?.Copy();
        return Task.FromResult(result);
    }

    /// <inheritdoc />
    public Task<WorkflowExecutionLogRecord?> FindAsync<TOrderBy>(WorkflowExecutionLogRecordFilter filter, WorkflowExecutionLogRecordOrder<TOrderBy> order, CancellationToken cancellationToken = default)
    {
        var result = _store.Query(query => Filter(query, filter).OrderBy(order)).FirstOrDefault()?.Copy();
        return Task.FromResult(result);
    }

    /// <inheritdoc />
    public Task<Page<WorkflowExecutionLogRecord>> FindManyAsync(WorkflowExecutionLogRecordFilter filter, PageArgs pageArgs, CancellationToken cancellationToken = default)
    {
        var count = _store.Query(query => Filter(query, filter)).LongCount();
        var result = _store.Query(query => Filter(query, filter).OrderByTimestampThenSequence().Paginate(pageArgs)).Select(x => x.Copy()).ToList();
        return Task.FromResult(Page.Of(result, count));
    }

    /// <inheritdoc />
    public Task<Page<WorkflowExecutionLogRecord>> FindManyAsync<TOrderBy>(WorkflowExecutionLogRecordFilter filter, PageArgs pageArgs, WorkflowExecutionLogRecordOrder<TOrderBy> order, CancellationToken cancellationToken = default)
    {
        var count = _store.Query(query => Filter(query, filter)).LongCount();
        var result = _store.Query(query => Filter(query, filter).OrderBy(order).Paginate(pageArgs)).Select(x => x.Copy()).ToList();
        return Task.FromResult(Page.Of(result, count));
    }

    /// <inheritdoc />
    public Task<long> DeleteManyAsync(WorkflowExecutionLogRecordFilter filter, CancellationToken cancellationToken = default)
    {
        lock (_store.Sync)
        {
            var ids = _store.Query(query => Filter(query, filter)).Select(record => record.Id).ToList();
            return Task.FromResult(_store.DeleteMany(ids));
        }
    }

    private void Write(IEnumerable<WorkflowExecutionLogRecord> records, bool insertOnly)
    {
        var list = records.ToList();

        lock (_store.Sync)
        {
            foreach (var record in list)
            {
                ApplyCurrentTenant(record);
            }

            var tenantIdsById = new Dictionary<string, string?>(StringComparer.Ordinal);
            foreach (var record in list)
            {
                EnsureIdAvailable(record, tenantIdsById);
            }

            var copies = list.Select(record => record.Copy()).ToList();

            if (insertOnly)
            {
                _store.AddMany(copies, record => record.Id);
            }
            else
            {
                _store.SaveMany(copies, record => record.Id);
            }
        }
    }

    /// <remarks>
    /// Ambient tenant is applied here rather than in <see cref="WorkflowExecutionLogRecordFilter.Apply"/>.
    /// EF owns that via <c>SetTenantIdFilter</c>; Memory must compensate.
    /// </remarks>
    private IQueryable<WorkflowExecutionLogRecord> Filter(IQueryable<WorkflowExecutionLogRecord> query, WorkflowExecutionLogRecordFilter filter) =>
        filter.Apply(_tenantAccessor is null ? query : query.WhereVisibleToTenant(CurrentTenantId));

    private string CurrentTenantId => _tenantAccessor?.TenantId ?? Tenant.DefaultTenantId;

    private void EnsureIdAvailable(WorkflowExecutionLogRecord record, IDictionary<string, string?> tenantIdsById)
    {
        if (_tenantAccessor is null)
        {
            return;
        }

        if (tenantIdsById.TryGetValue(record.Id, out var stagedTenantId))
        {
            if (!CanReplace(stagedTenantId, record.TenantId))
            {
                throw HiddenId(record.Id);
            }

            // A repeated ID in one batch is an update of the row established by the
            // earlier item, even when that row was absent before the batch started.
            record.TenantId = stagedTenantId;
            return;
        }

        var existing = _store.FindById(record.Id);

        if (existing is null)
        {
            tenantIdsById.Add(record.Id, record.TenantId);
            return;
        }

        if (!CanReplace(existing.TenantId, record.TenantId))
        {
            throw HiddenId(record.Id);
        }

        // An accepted update may change the payload, but it must not rehome the row.
        record.TenantId = existing.TenantId;
        tenantIdsById.Add(record.Id, existing.TenantId);
    }

    /// <summary>
    /// <c>*</c> is visible to every tenant, but only an agnostic writer may replace it.
    /// Named tenants may upsert their own visible rows.
    /// </summary>
    private bool CanReplace(string? existingTenantId, string? incomingTenantId) =>
        TenantVisibility.CanReplaceOwnedRow(existingTenantId, incomingTenantId, CurrentTenantId);

    private void ApplyCurrentTenant(Entity entity)
    {
        if (entity.TenantId == Tenant.AgnosticTenantId || _tenantAccessor is null)
        {
            return;
        }

        entity.TenantId ??= _tenantAccessor.TenantId;
    }

    private static InvalidOperationException HiddenId(string id) =>
        new($"A workflow execution log record with ID '{id}' already exists and is owned by another tenant or is tenant-agnostic.");
}
