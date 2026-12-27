using Elsa.Common;
using Elsa.Common.Entities;
using Elsa.Common.Models;
using Elsa.Extensions;
using Elsa.Workflows.Exceptions;
using Elsa.Workflows.Runtime.Entities;
using Elsa.Workflows.Runtime.Filters;
using Elsa.Workflows.Runtime.Messages;
using Elsa.Workflows.Runtime.Options;
using Elsa.Workflows.Runtime.OrderDefinitions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Elsa.Workflows.Runtime;

public class BookmarkQueueProcessor(
    IBookmarkQueueStore store,
    IBookmarkQueueDeadLetterManager deadLetterManager,
    IWorkflowResumer workflowResumer,
    ISystemClock systemClock,
    IOptions<BookmarkQueuePurgeOptions> options,
    ILogger<BookmarkQueueProcessor> logger) : IBookmarkQueueProcessor
{
    public async Task ProcessAsync(CancellationToken cancellationToken = default)
    {
        var batchSize = 50;
        var offset = 0;

        while (!cancellationToken.IsCancellationRequested)
        {
            var pageArgs = PageArgs.FromRange(offset, batchSize);
            var items = (await store.FindManyAsync(new BookmarkQueueFilter(), new BookmarkQueueItemOrder<DateTimeOffset>(x => x.CreatedAt, OrderDirection.Ascending), pageArgs, cancellationToken)).ToList();
            var retainedCount = await ProcessPageAsync(items, cancellationToken);

            if (items.Count < batchSize)
                break;

            offset += retainedCount;
        }
    }

    private async Task<int> ProcessPageAsync(List<BookmarkQueueItem> items, CancellationToken cancellationToken = default)
    {
        var retainedCount = 0;

        foreach (var bookmarkQueueItem in items)
        {
            if (await ProcessItemAsync(bookmarkQueueItem, cancellationToken))
                retainedCount++;
        }

        return retainedCount;
    }

    private async Task<bool> ProcessItemAsync(BookmarkQueueItem item, CancellationToken cancellationToken = default)
    {
        if (item.UnreadableOptions != null)
            return await QuarantineAsync(item, cancellationToken);

        var filter = item.CreateBookmarkFilter();
        var resumeOptions = item.Options;

        logger.LogDebug("Processing bookmark queue item {BookmarkQueueItemId} for workflow instance {WorkflowInstanceId} for activity type {ActivityType}", item.Id, item.WorkflowInstanceId, item.ActivityTypeName);

        List<RunWorkflowInstanceResponse> responses;

        try
        {
            responses = (await workflowResumer.ResumeAsync(filter, resumeOptions, cancellationToken)).ToList();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (FaultException ex) when (ex.Code == RuntimeFaultCodes.TenantExecutionLimitExceeded)
        {
            // A busy tenant is not a failed delivery: retain the item for the next pass without
            // consuming a delivery attempt, so it cannot be dead-lettered by congestion alone.
            // Refresh CreatedAt so the queue purger's TTL does not expire an item that is actively
            // held back by the limit; deferred exact-bookmark items are exempt from the purge anyway.
            logger.LogDebug(ex, "Tenant concurrency limit reached; retaining bookmark queue item {BookmarkQueueItemId} without consuming a delivery attempt", item.Id);
            item.CreatedAt = systemClock.UtcNow;
            await store.SaveAsync(item, cancellationToken);
            return true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
        {
            return await HandleFailureAsync(item, ex, cancellationToken);
        }

        if (responses.Count > 0)
        {
            logger.LogDebug("Successfully resumed {WorkflowCount} workflow instances using stimulus {StimulusHash} for activity type {ActivityType}", responses.Count, item.StimulusHash, item.ActivityTypeName);
            await store.DeleteAsync(item.Id, cancellationToken);
            return false;
        }

        logger.LogDebug("No matching bookmarks found for bookmark queue item {BookmarkQueueItemId} for workflow instance {WorkflowInstanceId} for activity type {ActivityType} with stimulus {StimulusHash}", item.Id, item.WorkflowInstanceId, item.ActivityTypeName, item.StimulusHash);
        return true;
    }

    private async Task<bool> QuarantineAsync(BookmarkQueueItem item, CancellationToken cancellationToken)
    {
        try
        {
            await deadLetterManager.DeadLetterAsync(item, BookmarkQueueDeadLetterItem.UnreadableOptionsReason, cancellationToken: cancellationToken);
            return await store.DeleteAsync(new BookmarkQueueFilter { Id = item.Id }, cancellationToken) == 0;
        }
        catch (Exception exception) when (exception is not OperationCanceledException and not OutOfMemoryException and not StackOverflowException)
        {
            logger.LogError(exception, "Could not quarantine bookmark queue item {BookmarkQueueItemId}; it will be retried.", item.Id);
            return true;
        }
    }

    private async Task<bool> HandleFailureAsync(BookmarkQueueItem item, Exception exception, CancellationToken cancellationToken)
    {
        item.DeliveryAttempts++;
        item.LastAttemptedAt = systemClock.UtcNow;
        item.LastErrorType = exception.GetType().FullName;
        item.LastErrorMessage = exception.Message;

        if (item.DeliveryAttempts < options.Value.MaxDeliveryAttempts)
        {
            logger.LogWarning(
                exception,
                "Failed to process bookmark queue item {BookmarkQueueItemId}. Attempt {DeliveryAttempt} of {MaxDeliveryAttempts}.",
                item.Id,
                item.DeliveryAttempts,
                options.Value.MaxDeliveryAttempts);

            await store.SaveAsync(item, cancellationToken);
            return true;
        }

        logger.LogError(
            exception,
            "Moving bookmark queue item {BookmarkQueueItemId} to dead letter after {DeliveryAttempt} failed delivery attempts.",
            item.Id,
            item.DeliveryAttempts);

        await deadLetterManager.DeadLetterAsync(item, "Failed", exception, cancellationToken);
        await store.DeleteAsync(item.Id, cancellationToken);
        return false;
    }
}