using Elsa.Common.Multitenancy;
using Elsa.Common.Services;
using Elsa.Testing.Shared.Multitenancy;
using Elsa.Workflows.Runtime.Entities;
using Elsa.Workflows.Runtime.Filters;
using Elsa.Workflows.Runtime.Stores;

namespace Elsa.Workflows.Runtime.UnitTests.Stores;

/// <summary>
/// Regression tests for deleting bookmark queue and dead-letter items by
/// <c>WorkflowInstanceIds</c> (see #9445): the memory stores must honour the plural filter
/// through their <c>Filter</c> and <c>Owned</c> wrappers, tenant-scoped, with an empty
/// collection matching nothing.
/// </summary>
public class MemoryBookmarkQueuePluralIdDeleteTests
{
    [Fact(DisplayName = "Queue store deletes by WorkflowInstanceIds within the ambient tenant")]
    public async Task QueueStore_DeleteAsync_ByWorkflowInstanceIds_DeletesOnlyTenantScopedMatches()
    {
        var tenantAccessor = new TestTenantAccessor("t1");
        var store = new MemoryBookmarkQueueStore(new MemoryStore<BookmarkQueueItem>(), tenantAccessor);

        await store.AddAsync(QueueItem("queue-1", "inst-1", "t1"));
        await store.AddAsync(QueueItem("queue-2", "inst-2", "t1"));
        await store.AddAsync(QueueItem("queue-3", "inst-1", "t2"));

        long deleted;
        using (tenantAccessor.PushContext(new Tenant { Id = "t2" }))
        {
            deleted = await store.DeleteAsync(new BookmarkQueueFilter { WorkflowInstanceIds = ["inst-1"] });
        }

        Assert.Equal(1, deleted);
        var remaining = (await store.FindManyAsync(new BookmarkQueueFilter { TenantAgnostic = true })).ToList();
        Assert.Equal(["queue-1", "queue-2"], remaining.Select(x => x.Id).Order());
    }

    [Fact(DisplayName = "Queue store with an empty WorkflowInstanceIds collection matches nothing")]
    public async Task QueueStore_DeleteAsync_EmptyWorkflowInstanceIds_DeletesNothing()
    {
        var store = new MemoryBookmarkQueueStore(new MemoryStore<BookmarkQueueItem>(), new TestTenantAccessor("t1"));
        await store.AddAsync(QueueItem("queue-1", "inst-1", "t1"));

        var deleted = await store.DeleteAsync(new BookmarkQueueFilter { WorkflowInstanceIds = [] });

        Assert.Equal(0, deleted);
        var remaining = (await store.FindManyAsync(new BookmarkQueueFilter { TenantAgnostic = true })).ToList();
        Assert.Equal(["queue-1"], remaining.Select(x => x.Id));
    }

    [Fact(DisplayName = "Dead-letter store deletes by WorkflowInstanceIds within the ambient tenant")]
    public async Task DeadLetterStore_DeleteAsync_ByWorkflowInstanceIds_DeletesOnlyTenantScopedMatches()
    {
        var tenantAccessor = new TestTenantAccessor("t1");
        var store = new MemoryBookmarkQueueDeadLetterStore(new MemoryStore<BookmarkQueueDeadLetterItem>(), tenantAccessor);

        await store.AddAsync(DeadLetter("dead-1", "inst-1"));
        await store.AddAsync(DeadLetter("dead-2", "inst-2"));

        using (tenantAccessor.PushContext(new Tenant { Id = "t2" }))
        {
            await store.AddAsync(DeadLetter("dead-3", "inst-1"));
        }

        long deleted;
        using (tenantAccessor.PushContext(new Tenant { Id = "t2" }))
        {
            deleted = await store.DeleteAsync(new BookmarkQueueDeadLetterFilter { WorkflowInstanceIds = ["inst-1"] });
        }

        Assert.Equal(1, deleted);
        var remaining = (await store.FindManyAsync(new BookmarkQueueDeadLetterFilter { TenantAgnostic = true })).ToList();
        Assert.Equal(["dead-1", "dead-2"], remaining.Select(x => x.Id).Order());
    }

    [Fact(DisplayName = "Dead-letter store with an empty WorkflowInstanceIds collection matches nothing")]
    public async Task DeadLetterStore_DeleteAsync_EmptyWorkflowInstanceIds_DeletesNothing()
    {
        var store = new MemoryBookmarkQueueDeadLetterStore(new MemoryStore<BookmarkQueueDeadLetterItem>(), new TestTenantAccessor("t1"));
        await store.AddAsync(DeadLetter("dead-1", "inst-1"));

        var deleted = await store.DeleteAsync(new BookmarkQueueDeadLetterFilter { WorkflowInstanceIds = [] });

        Assert.Equal(0, deleted);
        var remaining = (await store.FindManyAsync(new BookmarkQueueDeadLetterFilter { TenantAgnostic = true })).ToList();
        Assert.Equal(["dead-1"], remaining.Select(x => x.Id));
    }

    private static BookmarkQueueItem QueueItem(string id, string workflowInstanceId, string tenantId) => new()
    {
        Id = id,
        TenantId = tenantId,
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
        OriginalCreatedAt = DateTimeOffset.UtcNow,
        DeadLetteredAt = DateTimeOffset.UtcNow
    };
}
