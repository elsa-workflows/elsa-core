using System.Transactions;
using Microsoft.Extensions.Logging;

namespace Elsa.Workflows.Management.Services;

/// <summary>
/// Keeps the workflow definition caches consistent with a caller's ambient <see cref="Transaction"/>.
/// </summary>
/// <remarks>
/// Inside an ambient transaction, a read can see the caller's uncommitted writes. Caching it would keep serving them
/// after a rollback, so reads inside one go to the store. A write inside one invalidates immediately, as outside, and
/// again when the transaction completes, because another caller's read before the commit can cache the previous
/// version.
/// </remarks>
internal static class AmbientTransactionCaching
{
    /// <summary>
    /// Gets whether the current call runs inside an ambient transaction, so its reads must not use the shared cache.
    /// </summary>
    public static bool BypassesCache => Transaction.Current != null;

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
            transaction.TransactionCompleted += (_, _) => InvalidateAfterCompletion(invalidate, logger);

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
