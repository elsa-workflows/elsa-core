using Elsa.Common.Multitenancy;
using Elsa.Common.Services;
using Elsa.Extensions;
using Elsa.Tenants.Options;
using Elsa.Workflows.Runtime.Entities;
using Elsa.Workflows.Runtime.Filters;
using Elsa.Workflows.Runtime.OrderDefinitions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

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
    private readonly bool _tenancyEnabled;

    /// <summary>
    /// Initializes a new instance of the <see cref="MemoryActivityExecutionStore"/> class.
    /// </summary>
    public MemoryActivityExecutionStore(MemoryStore<ActivityExecutionRecord> store) : this(store, null, tenancyEnabled: true)
    {
    }

    /// <summary>
    /// Initializes the store with ambient tenant isolation.
    /// </summary>
    public MemoryActivityExecutionStore(MemoryStore<ActivityExecutionRecord> store, ITenantAccessor? tenantAccessor)
        : this(store, tenantAccessor, tenancyEnabled: true)
    {
    }

    /// <summary>
    /// Initializes the store with ambient tenant isolation and the host tenancy switch.
    /// This constructor is not in a released package; adding <paramref name="tenantsOptions"/> is an in-place DI ctor.
    /// </summary>
    [ActivatorUtilitiesConstructor]
    public MemoryActivityExecutionStore(
        MemoryStore<ActivityExecutionRecord> store,
        ITenantAccessor tenantAccessor,
        IOptions<TenantsOptions> tenantsOptions)
        : this(store, tenantAccessor, tenantsOptions.Value.IsEnabled)
    {
    }

    private MemoryActivityExecutionStore(MemoryStore<ActivityExecutionRecord> store, ITenantAccessor? tenantAccessor, bool tenancyEnabled)
    {
        _store = store;
        _tenantAccessor = tenantAccessor;
        _tenancyEnabled = tenancyEnabled;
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
            var ids = _store.Query(query => filter.Apply(query.WhereOwnedByTenant(_tenantAccessor, _tenancyEnabled)))
                .Select(record => record.Id).ToList();
            return Task.FromResult(_store.DeleteMany(ids));
        }
    }

    private void Write(IEnumerable<ActivityExecutionRecord> records, bool insertOnly)
    {
        var list = records.ToList();

        lock (_store.Sync)
        {
            var tenantIdsById = new Dictionary<string, string?>(StringComparer.Ordinal);
            foreach (var record in list)
            {
                TenantVisibility.ClaimWrite(
                    record,
                    _store.FindById(record.Id),
                    _tenantAccessor,
                    tenantIdsById,
                    HiddenId);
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
        filter.Apply(query.WhereVisibleToTenant(_tenantAccessor));

    private static InvalidOperationException HiddenId(string id) =>
        new($"An activity execution record with ID '{id}' already exists and is owned by another tenant or is tenant-agnostic.");
}
