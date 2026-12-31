using Elsa.Common.Entities;
using Elsa.Common.Models;
using Elsa.Common.Multitenancy;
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

    private IDisposable UseTenant(string id) => _tenant.PushContext(new Tenant { Id = id, Name = id });
}
