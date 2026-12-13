using Elsa.Common.Services;
using Elsa.Workflows.Management.Notifications;
using Elsa.Workflows.Runtime.Entities;
using Elsa.Workflows.Runtime.Filters;
using Elsa.Workflows.Runtime.Handlers;
using Elsa.Workflows.Runtime.Stores;
using NSubstitute;

namespace Elsa.Workflows.Runtime.UnitTests.Handlers;

public class DeleteBookmarkQueueItemsTests
{
    [Fact]
    public async Task HandleAsync_DeletesEachStoreOnceForAllDeletedInstances()
    {
        var ids = new[] { "instance-1", "instance-2", "instance-3" };
        var queueStore = Substitute.For<IBookmarkQueueStore>();
        var deadLetterStore = Substitute.For<IBookmarkQueueDeadLetterStore>();
        var handler = new DeleteBookmarkQueueItems(queueStore, deadLetterStore);

        await handler.HandleAsync(new WorkflowInstancesDeleting(ids), CancellationToken.None);

        // One set-based delete per store, not one per instance, and still tenant-scoped (see #9445).
        await queueStore.Received(1).DeleteAsync(
            Arg.Is<BookmarkQueueFilter>(f =>
                f.WorkflowInstanceId == null
                && f.WorkflowInstanceIds != null
                && f.WorkflowInstanceIds.SequenceEqual(ids)
                && !f.TenantAgnostic),
            Arg.Any<CancellationToken>());
        await deadLetterStore.Received(1).DeleteAsync(
            Arg.Is<BookmarkQueueDeadLetterFilter>(f =>
                f.WorkflowInstanceId == null
                && f.WorkflowInstanceIds != null
                && f.WorkflowInstanceIds.SequenceEqual(ids)
                && !f.TenantAgnostic),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task HandleAsync_DeletesQueueAndDeadLetterItemsForTheDeletedInstanceOnly()
    {
        var queueStore = new MemoryBookmarkQueueStore(new MemoryStore<BookmarkQueueItem>());
        var deadLetterStore = new MemoryBookmarkQueueDeadLetterStore(new MemoryStore<BookmarkQueueDeadLetterItem>());
        await queueStore.AddAsync(QueueItem("queue-deleted-1", "instance-deleted"));
        await queueStore.AddAsync(QueueItem("queue-deleted-2", "instance-deleted"));
        await queueStore.AddAsync(QueueItem("queue-kept", "instance-kept"));
        await deadLetterStore.AddAsync(DeadLetter("dead-deleted-1", "instance-deleted"));
        await deadLetterStore.AddAsync(DeadLetter("dead-deleted-2", "instance-deleted"));
        await deadLetterStore.AddAsync(DeadLetter("dead-kept", "instance-kept"));
        var handler = new DeleteBookmarkQueueItems(queueStore, deadLetterStore);

        await handler.HandleAsync(new WorkflowInstancesDeleting(["instance-deleted"]), CancellationToken.None);

        var remainingQueue = (await queueStore.FindManyAsync(new BookmarkQueueFilter())).ToList();
        var remainingDeadLetters = (await deadLetterStore.FindManyAsync(new BookmarkQueueDeadLetterFilter())).ToList();
        var queueItem = Assert.Single(remainingQueue);
        var deadLetter = Assert.Single(remainingDeadLetters);
        Assert.Equal("instance-kept", queueItem.WorkflowInstanceId);
        Assert.Equal("queue-kept", queueItem.Id);
        Assert.Equal("instance-kept", deadLetter.WorkflowInstanceId);
        Assert.Equal("dead-kept", deadLetter.Id);
    }

    private static BookmarkQueueItem QueueItem(string id, string workflowInstanceId) => new()
    {
        Id = id,
        WorkflowInstanceId = workflowInstanceId,
        BookmarkId = "bookmark",
        StimulusHash = "hash",
        ActivityTypeName = "activity",
        CreatedAt = DateTimeOffset.UtcNow
    };

    private static BookmarkQueueDeadLetterItem DeadLetter(string id, string workflowInstanceId) => new()
    {
        Id = id,
        OriginalQueueItemId = id,
        WorkflowInstanceId = workflowInstanceId,
        Reason = "Expired",
        DeadLetteredAt = DateTimeOffset.UtcNow
    };
}
