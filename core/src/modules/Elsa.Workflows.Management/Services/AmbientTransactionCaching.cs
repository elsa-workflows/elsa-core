using System.Collections.Concurrent;
using System.Transactions;
using Microsoft.Extensions.Logging;

namespace Elsa.Workflows.Management.Services;

/// <summary>
/// Keeps the workflow definition caches consistent with a caller's ambient <see cref="Transaction"/>.
/// </summary>
/// <remarks>
/// After a definition write, reads in the same transaction can see uncommitted data and must bypass the cache.
/// Invalidate again on commit because an outside reader may have cached the previous version in the meantime.
/// </remarks>
internal static class AmbientTransactionCaching
{
    private static readonly ConcurrentDictionary<string, byte> WrittenTransactions = new();

    public static bool BypassesCache => Transaction.Current is { } transaction &&
        WrittenTransactions.ContainsKey(transaction.TransactionInformation.LocalIdentifier);

    /// <summary>
    /// Invalidates now and, inside an ambient transaction, again when it commits.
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
            transaction.TransactionCompleted += (sender, args) =>
            {
                WrittenTransactions.TryRemove(id, out _);
                if (args.Transaction?.TransactionInformation.Status == TransactionStatus.Committed)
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
