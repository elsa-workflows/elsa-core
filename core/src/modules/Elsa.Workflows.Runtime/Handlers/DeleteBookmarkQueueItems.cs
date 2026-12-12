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
        foreach (var id in notification.Ids)
        {
            await _bookmarkQueueStore.DeleteAsync(new BookmarkQueueFilter { WorkflowInstanceId = id }, cancellationToken);
            await _deadLetterStore.DeleteAsync(new BookmarkQueueDeadLetterFilter { WorkflowInstanceId = id }, cancellationToken);
        }
    }
}
