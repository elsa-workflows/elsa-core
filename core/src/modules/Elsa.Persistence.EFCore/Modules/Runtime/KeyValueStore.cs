using Elsa.Common.Multitenancy;
using Elsa.KeyValues.Contracts;
using Elsa.KeyValues.Entities;
using Elsa.KeyValues.Models;
using JetBrains.Annotations;
using Microsoft.EntityFrameworkCore;

namespace Elsa.Persistence.EFCore.Modules.Runtime;

/// <summary>
/// Entity Framework implementation of the <see cref="IKeyValueStore"/>.
/// </summary>
/// <remarks>
/// A <c>*</c> row is visible to every tenant, so visibility alone cannot decide a replace.
/// <see cref="SaveAsync"/> allows it only when <see cref="TenantVisibility.CanReplaceOwnedRow"/> does,
/// and an accepted update keeps the stored <c>TenantId</c>.
/// </remarks>
[UsedImplicitly]
public class EFCoreKeyValueStore(Store<RuntimeElsaDbContext, SerializedKeyValuePair> store) : IKeyValueStore
{
    /// <inheritdoc />
    public Task SaveAsync(SerializedKeyValuePair keyValuePair, CancellationToken cancellationToken)
    {
        return store.SaveAsync(keyValuePair, x => x.Id, RejectUnownedReplaceAsync, cancellationToken);
    }

    /// <summary>
    /// Rejects a replace the ambient writer does not own, before the store marks the entity modified.
    /// </summary>
    private static async ValueTask RejectUnownedReplaceAsync(RuntimeElsaDbContext dbContext, SerializedKeyValuePair incoming, CancellationToken cancellationToken)
    {
        if (!dbContext.IsTenantFilteringEnabled)
            return;

        // The tenant filter hides other named tenants (those stay on the insert path) and shows
        // "*", the caller's own rows, and a null TenantId to the default tenant.
        var existing = await dbContext.KeyValuePairs
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == incoming.Id, cancellationToken);

        if (existing is null)
            return;

        var ambientTenantId = dbContext.TenantId ?? Tenant.DefaultTenantId;
        var incomingTenantId = incoming.TenantId ?? dbContext.TenantId;
        if (!TenantVisibility.CanReplaceOwnedRow(existing.TenantId, incomingTenantId, ambientTenantId))
            throw new InvalidOperationException($"A key-value pair with key '{incoming.Id}' already exists and is owned by another tenant or is tenant-agnostic.");

        // Payload may change. Ownership may not, including a null TenantId the default tenant adopts as "".
        incoming.TenantId = existing.TenantId;
    }

    /// <inheritdoc />
    public Task<SerializedKeyValuePair?> FindAsync(KeyValueFilter filter, CancellationToken cancellationToken)
    {
        return store.FindAsync(filter.Apply, cancellationToken);
    }

    /// <inheritdoc />
    public Task<IEnumerable<SerializedKeyValuePair>> FindManyAsync(KeyValueFilter filter, CancellationToken cancellationToken)
    {
        return store.QueryAsync(filter.Apply, cancellationToken);
    }

    /// <inheritdoc />
    public Task DeleteAsync(string key, CancellationToken cancellationToken)
    {
        return store.DeleteWhereAsync(x => x.Id == key, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<bool> TryDeleteAsync(string key, CancellationToken cancellationToken = default)
    {
        return await store.DeleteWhereAsync(x => x.Id == key, cancellationToken) > 0;
    }
}