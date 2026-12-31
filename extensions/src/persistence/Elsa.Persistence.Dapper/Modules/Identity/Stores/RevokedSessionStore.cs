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
    // Concurrent writers of the same session can invalidate a compare-and-set; a few rounds is enough.
    private const int MaxAddOrExtendAttempts = 8;

    /// <inheritdoc />
    public async Task AddOrExtendAsync(RevokedSession revokedSession, CancellationToken cancellationToken = default)
    {
        // Insert first. On a duplicate key, compare the stored expiry in C# at full DateTimeOffset precision
        // and update only when the row still has the expiry we just read. That keeps this store off SQLite's
        // millisecond julianday comparison, which other Dapper stores still use via LessThan.
        for (var attempt = 0; attempt < MaxAddOrExtendAttempts; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (await TryAddAsync(revokedSession, cancellationToken))
            {
                return;
            }

            var canWriteShared = SharedTenantWriteScope.IsGranted(typeof(RevokedSession));
            var existing = await store.FindAsync(
                q => q.Is(nameof(RevokedSessionRecord.Id), revokedSession.Id),
                canWriteShared,
                cancellationToken);

            if (existing is null)
            {
                continue;
            }

            if (existing.ExpiresAt >= revokedSession.ExpiresAt)
            {
                return;
            }

            var record = Map(revokedSession);
            var updated = await store.UpdateAsync(
                record,
                [x => x.ExpiresAt],
                q => q.Is(nameof(RevokedSessionRecord.Id), record.Id)
                    .Is(nameof(RevokedSessionRecord.ExpiresAt), existing.ExpiresAt),
                canWriteShared,
                cancellationToken);

            if (updated > 0)
            {
                return;
            }
        }

        if (await IsAtOrBeyondRequestedExpiryAsync(revokedSession, cancellationToken))
        {
            return;
        }

        throw new InvalidOperationException($"Could not add or extend revoked session '{revokedSession.Id}'.");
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

    private async Task<bool> IsAtOrBeyondRequestedExpiryAsync(RevokedSession revokedSession, CancellationToken cancellationToken)
    {
        var canWriteShared = SharedTenantWriteScope.IsGranted(typeof(RevokedSession));
        var existing = await store.FindAsync(q => q.Is(nameof(RevokedSessionRecord.Id), revokedSession.Id), canWriteShared, cancellationToken);
        return existing is not null && existing.ExpiresAt >= revokedSession.ExpiresAt;
    }

    private static RevokedSessionRecord Map(RevokedSession source) => new()
    {
        Id = source.Id,
        TenantId = source.TenantId,
        RevokedAt = source.RevokedAt,
        ExpiresAt = source.ExpiresAt
    };
}
