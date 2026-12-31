using Elsa.Common.Entities;
using Elsa.Common.Multitenancy;
using Elsa.Common.Services;
using Elsa.Extensions;
using Elsa.Workflows.Runtime.Entities;
using Elsa.Workflows.Runtime.Filters;
using Elsa.Workflows.Runtime.OrderDefinitions;

namespace Elsa.Workflows.Runtime.Stores;

/// <summary>
/// Stores activity execution records in memory.
/// </summary>
/// <remarks>
/// Ambient tenant is applied here rather than in callers.
/// EF owns that via <c>SetTenantIdFilter</c> / <c>ApplyTenantId</c>; Memory must compensate.
/// Activity execution contracts have no TenantAgnostic flag, so isolation always applies (EF query filter).
/// </remarks>
public class MemoryActivityExecutionStore : IActivityExecutionStore
{
    private readonly MemoryStore<ActivityExecutionRecord> _store;
    private readonly ITenantAccessor? _tenantAccessor;

    /// <summary>
    /// Initializes a new instance of the <see cref="MemoryActivityExecutionStore"/> class.
    /// </summary>
    public MemoryActivityExecutionStore(MemoryStore<ActivityExecutionRecord> store) : this(store, null)
    {
    }

    /// <summary>
    /// Initializes the store with ambient tenant isolation.
    /// </summary>
    public MemoryActivityExecutionStore(MemoryStore<ActivityExecutionRecord> store, ITenantAccessor? tenantAccessor)
    {
        _store = store;
        _tenantAccessor = tenantAccessor;
    }

    /// <inheritdoc />
    public Task SaveAsync(ActivityExecutionRecord record, CancellationToken cancellationToken = default)
    {
        Write([record], insertOnly: false);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task SaveManyAsync(IEnumerable<ActivityExecutionRecord> records, CancellationToken cancellationToken = default)
    {
        Write(records, insertOnly: false);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task AddManyAsync(IEnumerable<ActivityExecutionRecord> records, CancellationToken cancellationToken = default)
    {
        Write(records, insertOnly: true);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task<ActivityExecutionRecord?> FindAsync(ActivityExecutionRecordFilter filter, CancellationToken cancellationToken = default)
    {
        var result = _store.Query(query => Filter(query, filter)).FirstOrDefault()?.Copy();
        return Task.FromResult(result);
    }

    /// <inheritdoc />
    public Task<IEnumerable<ActivityExecutionRecord>> FindManyAsync<TOrderBy>(ActivityExecutionRecordFilter filter, ActivityExecutionRecordOrder<TOrderBy> order, CancellationToken cancellationToken = default)
    {
        var result = _store.Query(query => Filter(query, filter).OrderBy(order)).Select(x => x.Copy()).ToList().AsEnumerable();
        return Task.FromResult(result);
    }

    /// <inheritdoc />
    public Task<IEnumerable<ActivityExecutionRecord>> FindManyAsync(ActivityExecutionRecordFilter filter, CancellationToken cancellationToken = default)
    {
        var result = _store.Query(query => Filter(query, filter)).Select(x => x.Copy()).ToList().AsEnumerable();
        return Task.FromResult(result);
    }

    /// <inheritdoc />
    public async Task<IEnumerable<ActivityExecutionRecordSummary>> FindManySummariesAsync<TOrderBy>(ActivityExecutionRecordFilter filter, ActivityExecutionRecordOrder<TOrderBy> order, CancellationToken cancellationToken = default)
    {
        var entities = await FindManyAsync(filter, order, cancellationToken);
        return entities.Select(ActivityExecutionRecordSummary.FromRecord);
    }

    /// <inheritdoc />
    public async Task<IEnumerable<ActivityExecutionRecordSummary>> FindManySummariesAsync(ActivityExecutionRecordFilter filter, CancellationToken cancellationToken = default)
    {
        var entities = await FindManyAsync(filter, cancellationToken);
        return entities.Select(ActivityExecutionRecordSummary.FromRecord);
    }

    /// <inheritdoc />
    public Task<long> CountAsync(ActivityExecutionRecordFilter filter, CancellationToken cancellationToken = default)
    {
        var count = _store.Query(query => Filter(query, filter)).LongCount();
        return Task.FromResult(count);
    }

    /// <inheritdoc />
    public Task<long> DeleteManyAsync(ActivityExecutionRecordFilter filter, CancellationToken cancellationToken = default)
    {
        lock (_store.Sync)
        {
            var ids = _store.Query(query => Filter(query, filter)).Select(record => record.Id).ToList();
            return Task.FromResult(_store.DeleteMany(ids));
        }
    }

    private void Write(IEnumerable<ActivityExecutionRecord> records, bool insertOnly)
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
    /// Ambient tenant is applied here rather than in <see cref="ActivityExecutionRecordFilter.Apply"/>.
    /// EF owns that via <c>SetTenantIdFilter</c>; Memory must compensate.
    /// </remarks>
    private IQueryable<ActivityExecutionRecord> Filter(IQueryable<ActivityExecutionRecord> query, ActivityExecutionRecordFilter filter) =>
        filter.Apply(_tenantAccessor is null ? query : query.WhereVisibleToTenant(CurrentTenantId));

    private string CurrentTenantId => _tenantAccessor?.TenantId ?? Tenant.DefaultTenantId;

    private void EnsureIdAvailable(ActivityExecutionRecord record, IDictionary<string, string?> tenantIdsById)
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
        new($"An activity execution record with ID '{id}' already exists and is owned by another tenant or is tenant-agnostic.");
}
