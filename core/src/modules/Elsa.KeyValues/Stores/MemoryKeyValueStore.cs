using Elsa.Common.Entities;
using Elsa.Common.Multitenancy;
using Elsa.Common.Services;
using Elsa.KeyValues.Contracts;
using Elsa.KeyValues.Entities;
using Elsa.KeyValues.Models;

namespace Elsa.KeyValues.Stores;

/// <summary>
/// Stores key value records in memory.
/// </summary>
/// <remarks>
/// Ambient tenant is applied here rather than in callers.
/// EF owns that via <c>SetTenantIdFilter</c> / <c>ApplyTenantId</c>; Memory must compensate.
/// Key-value contracts have no TenantAgnostic flag, so isolation always applies (EF query filter).
/// <see cref="SerializedKeyValuePair"/> is keyed by <c>Id</c> (= <c>Key</c>) alone; <c>TenantId</c>
/// is a filter, not part of the primary key. Callers that need tenant-scoped names must encode
/// the tenant into the key. A composite <c>(TenantId, Key)</c> identity is out of scope.
/// Save uses MemoryRuntimeRecordOwnership.ClaimWrite so a named tenant cannot take over
/// another tenant's key or a <c>*</c> key (EF: PK collision / ApplyTenantId). Delete uses
/// MemoryRuntimeRecordOwnership.Owned so a named tenant cannot remove a <c>*</c> key
/// (EF: <c>WhereTenantCanWrite</c>).
/// </remarks>
public class MemoryKeyValueStore : IKeyValueStore
{
    private readonly MemoryStore<SerializedKeyValuePair> _store;
    private readonly ITenantAccessor? _tenantAccessor;

    /// <summary>
    /// Initializes a new instance of the <see cref="MemoryKeyValueStore"/> class.
    /// </summary>
    public MemoryKeyValueStore(MemoryStore<SerializedKeyValuePair> store, ITenantAccessor? tenantAccessor = null)
    {
        _store = store;
        _tenantAccessor = tenantAccessor;
    }

    /// <inheritdoc />
    public Task SaveAsync(SerializedKeyValuePair keyValuePair, CancellationToken cancellationToken)
    {
        lock (_store.Sync)
        {
            var tenantIdsById = new Dictionary<string, string?>(StringComparer.Ordinal);
            MemoryRuntimeRecordOwnership.ClaimWrite(
                keyValuePair,
                _store.FindById(keyValuePair.Id),
                _tenantAccessor,
                tenantIdsById,
                HiddenKey);
            _store.Save(Clone(keyValuePair), kv => kv.Id);
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task<SerializedKeyValuePair?> FindAsync(KeyValueFilter filter, CancellationToken cancellationToken)
    {
        var result = _store.Query(query => filter.Apply(query.WhereVisibleToTenant(CurrentTenantId))).Select(Clone).FirstOrDefault();
        return Task.FromResult(result);
    }

    /// <inheritdoc />
    public Task<IEnumerable<SerializedKeyValuePair>> FindManyAsync(KeyValueFilter filter, CancellationToken cancellationToken)
    {
        var result = _store.Query(query => filter.Apply(query.WhereVisibleToTenant(CurrentTenantId))).Select(Clone).ToList().AsEnumerable();
        return Task.FromResult(result);
    }

    /// <inheritdoc />
    public Task DeleteAsync(string key, CancellationToken cancellationToken)
    {
        lock (_store.Sync)
        {
            DeleteOwned(key);
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task<bool> TryDeleteAsync(string key, CancellationToken cancellationToken = default)
    {
        lock (_store.Sync)
        {
            var deleted = DeleteOwned(key);
            return Task.FromResult(deleted > 0);
        }
    }

    private long DeleteOwned(string key)
    {
        var records = _tenantAccessor == null
            ? _store.Queryable.WhereVisibleToTenant(CurrentTenantId)
            : MemoryRuntimeRecordOwnership.Owned(_store.Queryable, _tenantAccessor);
        var ids = records.Where(x => x.Key == key).Select(x => x.Id).ToList();
        return _store.DeleteMany(ids);
    }

    private string CurrentTenantId => _tenantAccessor?.TenantId ?? Tenant.DefaultTenantId;

    private static InvalidOperationException HiddenKey(string id) =>
        new($"A key-value pair with key '{id}' already exists and is owned by another tenant or is tenant-agnostic.");

    private static SerializedKeyValuePair Clone(SerializedKeyValuePair keyValuePair) =>
        new()
        {
            Id = keyValuePair.Id,
            TenantId = keyValuePair.TenantId,
            SerializedValue = keyValuePair.SerializedValue
        };
}
