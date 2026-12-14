using System.Collections.Concurrent;
using System.Transactions;
using Elsa.Caching;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Primitives;

namespace Elsa.Workflows.Management.Services;

/// <summary>
/// Keeps the workflow definition caches consistent with a caller's ambient <see cref="Transaction"/>.
/// </summary>
/// <remarks>
/// After a definition write, reads in the same transaction can see uncommitted data and must bypass the cache.
/// Invalidate again on completion to remove stale reads on commit and racing draft reads on rollback.
/// </remarks>
internal static class AmbientTransactionCaching
{
    private static readonly ConcurrentDictionary<string, byte> WrittenTransactions = new();

    public static bool BypassesCache => Transaction.Current is { } transaction &&
        WrittenTransactions.ContainsKey(transaction.TransactionInformation.LocalIdentifier);

    /// <summary>
    /// Allow shared hits, but keep misses local to the transaction. Even a read-only transaction
    /// can see an older snapshot after a concurrent writer has committed and invalidated its entries.
    /// </summary>
    public static Func<ICacheEntry, Task<T>> ScopeFactory<T>(ICacheManager cache, Func<ICacheEntry, Task<T>> factory)
    {
        if (Transaction.Current is not { } transaction)
            return factory;

        return async sharedEntry =>
        {
            sharedEntry.AddExpirationToken(new CancellationChangeToken(new CancellationToken(canceled: true)));
            var key = (transaction.TransactionInformation.LocalIdentifier, sharedEntry.Key);
            return (await cache.FindOrCreateAsync(key, entry =>
            {
                var lifetime = new CancellationTokenSource();
                entry.AddExpirationToken(new CancellationChangeToken(lifetime.Token));
                transaction.TransactionCompleted += (_, _) => lifetime.Cancel();
                return factory(entry);
            }))!;
        };
    }

    /// <summary>
    /// Invalidates now and, inside an ambient transaction, again when it completes.
    /// </summary>
    /// <remarks>
    /// The completion callback is registered first, so the write is still invalidated after the commit when the
    /// immediate invalidation is cancelled or fails.
    /// </remarks>
    public static async ValueTask InvalidateAsync(Func<CancellationToken, ValueTask> invalidate, ILogger logger, CancellationToken cancellationToken)
    {
        if (Transaction.Current is { } transaction)
        {
            var id = transaction.TransactionInformation.LocalIdentifier;
            WrittenTransactions.TryAdd(id, 0);
            transaction.TransactionCompleted += (_, _) =>
            {
                WrittenTransactions.TryRemove(id, out _);
                InvalidateAfterCompletion(invalidate, logger);
            };
        }

        await invalidate(cancellationToken);
    }

    // Runs while the caller disposes its scope. The transaction outcome is already decided, so a failure here is
    // logged rather than thrown into the caller's Dispose.
    private static void InvalidateAfterCompletion(Func<CancellationToken, ValueTask> invalidate, ILogger logger)
    {
        try
        {
            var pending = invalidate(CancellationToken.None);

            if (!pending.IsCompletedSuccessfully)
                _ = ObserveAsync(pending, logger);
        }
        catch (Exception exception)
        {
            LogFailure(logger, exception);
        }
    }

    private static async Task ObserveAsync(ValueTask pending, ILogger logger)
    {
        try
        {
            await pending;
        }
        catch (Exception exception)
        {
            LogFailure(logger, exception);
        }
    }

    private static void LogFailure(ILogger logger, Exception exception) =>
        logger.LogWarning(exception, "Failed to invalidate the workflow definition cache after an ambient transaction completed. Cached entries may be stale until they expire.");
}
