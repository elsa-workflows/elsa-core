using Elsa.Common.Entities;
using Elsa.Common.Models;
using Elsa.Common.Multitenancy;
using Elsa.Common.Services;
using Elsa.Testing.Shared.Multitenancy;
using Elsa.Workflows.Runtime.Entities;
using Elsa.Workflows.Runtime.Filters;
using Elsa.Workflows.Runtime.OrderDefinitions;
using Elsa.Workflows.Runtime.Stores;

namespace Elsa.Workflows.Runtime.UnitTests.Stores;

public class MemoryRuntimeRecordOwnershipTests
{
    private readonly DefaultTenantAccessor _tenant = new();

    [Fact]
    public async Task DeadLetterReadsAndReplayRespectTenantOwnership()
    {
        var store = new MemoryBookmarkQueueDeadLetterStore(new(), _tenant);
        using (UseTenant("first"))
            await store.AddAsync(new() { Id = "first-letter", OriginalQueueItemId = "queue-item" });

        using (UseTenant("second"))
        {
            Assert.Null(await store.FindAsync(new() { Id = "first-letter" }));
            Assert.Null(await store.TryMarkReplayedAsync("first-letter", "replacement", DateTimeOffset.UnixEpoch));
            var second = await store.AddOrGetExistingAsync(new() { Id = "second-letter", OriginalQueueItemId = "queue-item" });
            Assert.Equal("second-letter", second.Id);
            var page = await store.PageAsync(PageArgs.All, new BookmarkQueueDeadLetterItemOrder<string>(record => record.Id, OrderDirection.Ascending));
            Assert.Equal("second-letter", Assert.Single(page.Items).Id);

            Assert.Equal(2, (await store.FindManyAsync(new BookmarkQueueDeadLetterFilter { TenantAgnostic = true })).Count());
            Assert.Equal(0, await store.DeleteAsync(new() { Id = "first-letter", TenantAgnostic = true }));
        }

        using (UseTenant("first"))
            Assert.True((await store.FindAsync(new() { Id = "first-letter" }))?.CanReplay);
    }

    [Fact]
    public async Task SaveAsync_WhenSharedTenantWriteScope_NamedTenantKeepsExistingAgnosticOwner()
    {
        var backing = new MemoryStore<BookmarkQueueDeadLetterItem>();
        var agnostic = new MemoryBookmarkQueueDeadLetterStore(backing, new TestTenantAccessor(Tenant.AgnosticTenantId));
        var named = new MemoryBookmarkQueueDeadLetterStore(backing, new TestTenantAccessor("tenant-a"));
        await agnostic.SaveAsync(new() { Id = "dl-star", OriginalQueueItemId = "q-star", TenantId = Tenant.AgnosticTenantId, Reason = "original" });

        using (SharedTenantWriteScope.Enter<BookmarkQueueDeadLetterItem>())
        {
            await named.SaveAsync(new() { Id = "dl-star", OriginalQueueItemId = "q-star", Reason = "updated" });
        }

        var stored = backing.FindById("dl-star");
        Assert.NotNull(stored);
        Assert.Equal(Tenant.AgnosticTenantId, stored.TenantId);
        Assert.Equal("updated", stored.Reason);
    }

    [Fact]
    public async Task SaveAsync_WhenSharedTenantWriteScope_AgnosticPayloadKeepsExistingNamedOwner()
    {
        var backing = new MemoryStore<BookmarkQueueDeadLetterItem>();
        var named = new MemoryBookmarkQueueDeadLetterStore(backing, new TestTenantAccessor("tenant-a"));
        await named.SaveAsync(new() { Id = "dl-a", OriginalQueueItemId = "q-a", Reason = "original" });

        using (SharedTenantWriteScope.Enter<BookmarkQueueDeadLetterItem>())
        {
            await named.SaveAsync(new() { Id = "dl-a", OriginalQueueItemId = "q-a", TenantId = Tenant.AgnosticTenantId, Reason = "updated" });
        }

        var stored = backing.FindById("dl-a");
        Assert.NotNull(stored);
        Assert.Equal("tenant-a", stored.TenantId);
        Assert.Equal("updated", stored.Reason);
    }

    private IDisposable UseTenant(string id) => _tenant.PushContext(new Tenant { Id = id, Name = id });
}
