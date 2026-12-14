using Elsa.Mediator.Contracts;
using Elsa.Workflows.Management.Notifications;
using Elsa.Workflows.Runtime.Filters;
using JetBrains.Annotations;

namespace Elsa.Workflows.Runtime.Handlers;

/// <summary>
/// Deletes bookmark queue items and dead-letter items for workflow instances being deleted.
/// </summary>
[UsedImplicitly]
internal class DeleteBookmarkQueueItems : INotificationHandler<WorkflowInstancesDeleting>
{
    private readonly IBookmarkQueueStore _bookmarkQueueStore;
    private readonly IBookmarkQueueDeadLetterStore _deadLetterStore;

    /// <summary>
    /// Initializes a new instance of the <see cref="DeleteBookmarkQueueItems"/> class.
    /// </summary>
    public DeleteBookmarkQueueItems(IBookmarkQueueStore bookmarkQueueStore, IBookmarkQueueDeadLetterStore deadLetterStore)
    {
        _bookmarkQueueStore = bookmarkQueueStore;
        _deadLetterStore = deadLetterStore;
    }

    /// <inheritdoc />
    public async Task HandleAsync(WorkflowInstancesDeleting notification, CancellationToken cancellationToken)
    {
        // One set-based delete per store: a bulk or retention delete of many instances then costs
        // two round trips instead of two per instance (see #9445). The filters stay tenant-scoped.
        await _bookmarkQueueStore.DeleteAsync(new BookmarkQueueFilter { WorkflowInstanceIds = notification.Ids }, cancellationToken);
        await _deadLetterStore.DeleteAsync(new BookmarkQueueDeadLetterFilter { WorkflowInstanceIds = notification.Ids }, cancellationToken);
    }
}
