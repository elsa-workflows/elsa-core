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
    // SQLite's julianday comparison is millisecond precision; a few extend/insert rounds is enough for a race.
    private const int MaxAddOrExtendAttempts = 8;

    /// <inheritdoc />
    public async Task AddOrExtendAsync(RevokedSession revokedSession, CancellationToken cancellationToken = default)
    {
        // Each write is conditional in the database, so a concurrent revocation of the same session can never replace
        // a later expiry with an earlier one. An insert that loses to a concurrent one goes back to extending it.
        for (var attempt = 0; attempt < MaxAddOrExtendAttempts; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (await TryExtendAsync(revokedSession, cancellationToken))
            {
                return;
            }

            if (await TryAddAsync(revokedSession, cancellationToken))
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
        {
            return true;
        }

        var existing = await store.FindAsync(q => q.Is(nameof(RevokedSessionRecord.Id), record.Id), canWriteShared, cancellationToken);
        return existing is not null && IsAtOrBeyondStoredPrecision(existing.ExpiresAt, record.ExpiresAt);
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
        return existing is not null && IsAtOrBeyondStoredPrecision(existing.ExpiresAt, revokedSession.ExpiresAt);
    }

    // SQLite compares DateTimeOffset through julianday at millisecond precision, so two values in the same
    // millisecond are stored as equal. Treating that as "already at or beyond" stops a retry that can never extend.
    private static bool IsAtOrBeyondStoredPrecision(DateTimeOffset stored, DateTimeOffset requested) =>
        TruncateToMilliseconds(stored) >= TruncateToMilliseconds(requested);

    private static DateTimeOffset TruncateToMilliseconds(DateTimeOffset value) =>
        new(value.UtcTicks / TimeSpan.TicksPerMillisecond * TimeSpan.TicksPerMillisecond, TimeSpan.Zero);

    private static RevokedSessionRecord Map(RevokedSession source) => new()
    {
        Id = source.Id,
        TenantId = source.TenantId,
        RevokedAt = source.RevokedAt,
        ExpiresAt = source.ExpiresAt
    };
}
