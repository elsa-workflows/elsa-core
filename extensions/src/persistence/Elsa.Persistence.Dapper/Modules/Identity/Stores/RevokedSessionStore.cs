using System.Data.Common;
using Elsa.Common.Multitenancy;
using Elsa.Identity.Contracts;
using Elsa.Identity.Entities;
using Elsa.Persistence.Dapper.Extensions;
using Elsa.Persistence.Dapper.Modules.Identity.Records;
using Elsa.Persistence.Dapper.Services;

namespace Elsa.Persistence.Dapper.Modules.Identity.Stores;

/// <summary>
/// A Dapper implementation of <see cref="IRevokedSessionStore"/>.
/// </summary>
internal class DapperRevokedSessionStore(Store<RevokedSessionRecord> store) : IRevokedSessionStore
{
    /// <inheritdoc />
    public async Task AddOrExtendAsync(RevokedSession revokedSession, CancellationToken cancellationToken = default)
    {
        // Each write is conditional in the database, so a concurrent revocation of the same session can never replace
        // a later expiry with an earlier one. An insert that loses to a concurrent one goes back to extending it.
        while (!await TryExtendAsync(revokedSession, cancellationToken))
        {
            if (await TryAddAsync(revokedSession, cancellationToken))
                return;
        }
    }

    /// <inheritdoc />
    public Task<bool> ExistsAsync(string sessionId, CancellationToken cancellationToken = default)
    {
        return store.AnyAsync(q => q.Is(nameof(RevokedSessionRecord.Id), sessionId), tenantAgnostic: true, cancellationToken);
    }

    /// <inheritdoc />
    public async Task DeleteExpiredAsync(DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        await store.DeleteAsync(q => q.LessThan(nameof(RevokedSessionRecord.ExpiresAt), now), SharedTenantWriteScope.IsGranted(typeof(RevokedSession)), cancellationToken);
    }

    // Whether the session is now revoked until at least the specified expiry; false when it has no revocation.
    private async Task<bool> TryExtendAsync(RevokedSession revokedSession, CancellationToken cancellationToken)
    {
        var record = Map(revokedSession);
        var canWriteShared = SharedTenantWriteScope.IsGranted(typeof(RevokedSession));
        var extended = await store.UpdateAsync(
            record,
            [x => x.ExpiresAt],
            q => q.Is(nameof(RevokedSessionRecord.Id), record.Id).LessThan(nameof(RevokedSessionRecord.ExpiresAt), record.ExpiresAt),
            canWriteShared,
            cancellationToken);

        if (extended > 0)
            return true;

        var existing = await store.FindAsync(q => q.Is(nameof(RevokedSessionRecord.Id), record.Id), canWriteShared, cancellationToken);
        return existing is not null && existing.ExpiresAt >= record.ExpiresAt;
    }

    private async Task<bool> TryAddAsync(RevokedSession revokedSession, CancellationToken cancellationToken)
    {
        try
        {
            await store.AddAsync(Map(revokedSession), cancellationToken);
            return true;
        }
        catch (DbException exception) when (DapperExceptionClassifier.IsDuplicateKey(exception))
        {
            return false;
        }
    }

    private static RevokedSessionRecord Map(RevokedSession source) => new()
    {
        Id = source.Id,
        TenantId = source.TenantId,
        RevokedAt = source.RevokedAt,
        ExpiresAt = source.ExpiresAt
    };
}
