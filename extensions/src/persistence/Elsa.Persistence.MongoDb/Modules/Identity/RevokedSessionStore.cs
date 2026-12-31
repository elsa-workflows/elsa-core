using Elsa.Common.Multitenancy;
using Elsa.Identity.Contracts;
using Elsa.Identity.Entities;
using Elsa.Persistence.MongoDb.Common;
using JetBrains.Annotations;
using MongoDB.Driver;

namespace Elsa.Persistence.MongoDb.Modules.Identity;

/// <summary>
/// A MongoDB implementation of <see cref="IRevokedSessionStore"/>.
/// </summary>
[UsedImplicitly]
public class MongoRevokedSessionStore(MongoDbStore<RevokedSession> store) : IRevokedSessionStore
{
    /// <inheritdoc />
    public async Task AddOrExtendAsync(RevokedSession revokedSession, CancellationToken cancellationToken = default)
    {
        // Each write is conditional in the database, so a concurrent revocation of the same session can never replace
        // a later expiry with an earlier one. An insert that loses to a concurrent one goes back to extending it.
        while (!await TryExtendAsync(revokedSession, cancellationToken))
        {
            if (await TryAddAsync(revokedSession, cancellationToken))
            {
                return;
            }
        }
    }

    /// <inheritdoc />
    public Task<bool> ExistsAsync(string sessionId, CancellationToken cancellationToken = default)
    {
        return store.AnyAsync(x => x.Id == sessionId, tenantAgnostic: true, cancellationToken);
    }

    /// <inheritdoc />
    public async Task DeleteExpiredAsync(DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        // A single predicate delete, so a session extended after this scan cannot be removed by Id.
        var filter = store.ApplyTenantScope(
            Builders<RevokedSession>.Filter.Where(x => x.ExpiresAt < now),
            SharedTenantWriteScope.IsGranted(typeof(RevokedSession)));
        await store.GetCollection().DeleteManyAsync(filter, cancellationToken);
    }

    // Whether the session is now revoked until at least the specified expiry; false when it has no revocation.
    private async Task<bool> TryExtendAsync(RevokedSession revokedSession, CancellationToken cancellationToken)
    {
        var expiresAt = revokedSession.ExpiresAt;
        var canWriteShared = SharedTenantWriteScope.IsGranted(typeof(RevokedSession));
        var extended = await store.UpdateOneAsync(
            Builders<RevokedSession>.Filter.Where(x => x.Id == revokedSession.Id && x.ExpiresAt < expiresAt),
            Builders<RevokedSession>.Update.Set(x => x.ExpiresAt, expiresAt),
            canWriteShared,
            cancellationToken);

        return extended.ModifiedCount > 0 || await store.AnyAsync(x => x.Id == revokedSession.Id && x.ExpiresAt >= expiresAt, canWriteShared, cancellationToken);
    }

    private async Task<bool> TryAddAsync(RevokedSession revokedSession, CancellationToken cancellationToken)
    {
        try
        {
            await store.AddAsync(revokedSession, cancellationToken);
            return true;
        }
        catch (MongoWriteException exception) when (exception.WriteError.Category == ServerErrorCategory.DuplicateKey)
        {
            return false;
        }
    }
}
