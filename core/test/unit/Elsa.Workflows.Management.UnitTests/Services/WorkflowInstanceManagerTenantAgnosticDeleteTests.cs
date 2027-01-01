using Elsa.Common.Multitenancy;
using Elsa.Common.Services;
using Elsa.Mediator.Contracts;
using Elsa.Testing.Shared.Multitenancy;
using Elsa.Workflows.Management.Entities;
using Elsa.Workflows.Management.Filters;
using Elsa.Workflows.Management.Models;
using Elsa.Workflows.Management.Notifications;
using Elsa.Workflows.Management.Services;
using Elsa.Workflows.Management.Stores;
using NSubstitute;

namespace Elsa.Workflows.Management.UnitTests.Services;

public class WorkflowInstanceManagerTenantAgnosticDeleteTests
{
    [Fact(DisplayName = "DeleteAsync deletes by owned IDs after stripping TenantAgnostic")]
    public async Task DeleteAsync_TenantAgnostic_DeletesByOwnedIds()
    {
        var store = Substitute.For<IWorkflowInstanceStore>();
        store.FindManyAsync(Arg.Any<WorkflowInstanceFilter>(), Arg.Any<CancellationToken>())
            .Returns(new ValueTask<IEnumerable<WorkflowInstance>>([new WorkflowInstance { Id = "i-t1" }]));
        store.DeleteAsync(Arg.Any<WorkflowInstanceFilter>(), Arg.Any<CancellationToken>()).Returns(new ValueTask<long>(1));
        var manager = new WorkflowInstanceManager(store, null!, Substitute.For<INotificationSender>(), null!, null!, null!, TestTenantAccessor.Default, TenancyOn);

        await manager.DeleteAsync(new() { Id = "i-t1", TenantAgnostic = true });

        await store.Received(1).FindManyAsync(Arg.Is<WorkflowInstanceFilter>(f => !f.TenantAgnostic && f.Id == "i-t1"), Arg.Any<CancellationToken>());
        await store.Received(1).DeleteAsync(Arg.Is<WorkflowInstanceFilter>(f => !f.TenantAgnostic && f.Ids != null && f.Ids.Single() == "i-t1"), Arg.Any<CancellationToken>());
    }

    [Fact(DisplayName = "BulkDeleteAsync skips the store delete when nothing is owned")]
    public async Task BulkDeleteAsync_WhenNothingOwned_SkipsDeleteAndNotifications()
    {
        var store = Substitute.For<IWorkflowInstanceStore>();
        store.SummarizeManyAsync(Arg.Any<WorkflowInstanceFilter>(), Arg.Any<CancellationToken>()).Returns(new ValueTask<IEnumerable<WorkflowInstanceSummary>>([]));
        var notifications = Substitute.For<INotificationSender>();
        var manager = new WorkflowInstanceManager(store, null!, notifications, null!, null!, null!, TestTenantAccessor.Default, TenancyOn);

        var deleted = await manager.BulkDeleteAsync(new() { TenantAgnostic = true });

        Assert.Equal(0, deleted);
        await store.Received(1).SummarizeManyAsync(Arg.Is<WorkflowInstanceFilter>(f => !f.TenantAgnostic), Arg.Any<CancellationToken>());
        await store.DidNotReceive().DeleteAsync(Arg.Any<WorkflowInstanceFilter>(), Arg.Any<CancellationToken>());
        await notifications.DidNotReceive().SendAsync(Arg.Any<WorkflowInstancesDeleting>(), Arg.Any<CancellationToken>());
        await notifications.DidNotReceive().SendAsync(Arg.Any<WorkflowInstancesDeleted>(), Arg.Any<CancellationToken>());
    }

    [Fact(DisplayName = "With no ITenancyStatus, a named tenant cannot delete a * instance")]
    public async Task DeleteAsync_WhenTenancyStatusMissing_DoesNotDeleteAgnosticInstance()
    {
        var store = Substitute.For<IWorkflowInstanceStore>();
        store.FindManyAsync(Arg.Any<WorkflowInstanceFilter>(), Arg.Any<CancellationToken>())
            .Returns(new ValueTask<IEnumerable<WorkflowInstance>>([new WorkflowInstance { Id = "i-star", TenantId = Tenant.AgnosticTenantId }]));
        var notifications = Substitute.For<INotificationSender>();
        var manager = new WorkflowInstanceManager(store, null!, notifications, null!, null!, null!, new TestTenantAccessor("tenant-a"));

        var deleted = await manager.DeleteAsync(new() { Id = "i-star" });

        Assert.False(deleted);
        await store.DidNotReceive().DeleteAsync(Arg.Any<WorkflowInstanceFilter>(), Arg.Any<CancellationToken>());
        await notifications.DidNotReceive().SendAsync(Arg.Any<WorkflowInstancesDeleting>(), Arg.Any<CancellationToken>());
        await notifications.DidNotReceive().SendAsync(Arg.Any<WorkflowInstancesDeleted>(), Arg.Any<CancellationToken>());
    }

    [Fact(DisplayName = "DeleteAsync does not notify or delete a * instance for a named tenant")]
    public async Task DeleteAsync_NamedTenantDoesNotNotifyOrDeleteAgnosticInstance()
    {
        var store = Substitute.For<IWorkflowInstanceStore>();
        store.FindManyAsync(Arg.Any<WorkflowInstanceFilter>(), Arg.Any<CancellationToken>())
            .Returns(new ValueTask<IEnumerable<WorkflowInstance>>([new WorkflowInstance { Id = "i-star", TenantId = Tenant.AgnosticTenantId }]));
        var notifications = Substitute.For<INotificationSender>();
        var manager = new WorkflowInstanceManager(store, null!, notifications, null!, null!, null!, new TestTenantAccessor("tenant-a"), TenancyOn);

        var deleted = await manager.DeleteAsync(new() { Id = "i-star" });

        Assert.False(deleted);
        await store.DidNotReceive().DeleteAsync(Arg.Any<WorkflowInstanceFilter>(), Arg.Any<CancellationToken>());
        await notifications.DidNotReceive().SendAsync(Arg.Any<WorkflowInstancesDeleting>(), Arg.Any<CancellationToken>());
        await notifications.DidNotReceive().SendAsync(Arg.Any<WorkflowInstancesDeleted>(), Arg.Any<CancellationToken>());
    }

    [Fact(DisplayName = "The obsolete constructor still deletes a visible instance")]
    public async Task DeleteAsync_ObsoleteConstructor_DeletesVisibleInstance()
    {
        var store = Substitute.For<IWorkflowInstanceStore>();
        store.FindManyAsync(Arg.Any<WorkflowInstanceFilter>(), Arg.Any<CancellationToken>())
            .Returns(new ValueTask<IEnumerable<WorkflowInstance>>([new WorkflowInstance { Id = "i-star", TenantId = Tenant.AgnosticTenantId }]));
        store.DeleteAsync(Arg.Any<WorkflowInstanceFilter>(), Arg.Any<CancellationToken>()).Returns(new ValueTask<long>(1));
        var notifications = Substitute.For<INotificationSender>();
#pragma warning disable CS0618 // The released constructor must keep deleting visible instances, including *.
        var manager = new WorkflowInstanceManager(store, null!, notifications, null!, null!, null!);
#pragma warning restore CS0618

        var deleted = await manager.DeleteAsync(new() { Id = "i-star" });

        Assert.True(deleted);
        await store.Received(1).DeleteAsync(Arg.Is<WorkflowInstanceFilter>(f => f.Ids != null && f.Ids.Single() == "i-star"), Arg.Any<CancellationToken>());
        await notifications.Received(1).SendAsync(Arg.Any<WorkflowInstancesDeleting>(), Arg.Any<CancellationToken>());
        await notifications.Received(1).SendAsync(Arg.Any<WorkflowInstancesDeleted>(), Arg.Any<CancellationToken>());
    }

    [Fact(DisplayName = "DeleteAsync deletes owned matches even when the first visible row is *")]
    public async Task DeleteAsync_WhenFilterMatchesAgnosticAndOwned_DeletesOwnedRegardlessOfOrder()
    {
        var backing = new MemoryStore<WorkflowInstance>();
        backing.Save(new WorkflowInstance { Id = "i-star", TenantId = Tenant.AgnosticTenantId }, x => x.Id);
        backing.Save(new WorkflowInstance { Id = "i-a", TenantId = "tenant-a" }, x => x.Id);
        var tenantAccessor = new TestTenantAccessor("tenant-a");
        var store = new MemoryWorkflowInstanceStore(backing, tenantAccessor);
        var notifications = Substitute.For<INotificationSender>();
        var manager = new WorkflowInstanceManager(store, null!, notifications, null!, null!, null!, tenantAccessor, TenancyOn);

        var deleted = await manager.DeleteAsync(new WorkflowInstanceFilter());

        Assert.True(deleted);
        Assert.Null(backing.FindById("i-a"));
        Assert.NotNull(backing.FindById("i-star"));
        await notifications.Received(1).SendAsync(
            Arg.Is<WorkflowInstancesDeleting>(notification => notification.Ids.Single() == "i-a"),
            Arg.Any<CancellationToken>());
        await notifications.Received(1).SendAsync(
            Arg.Is<WorkflowInstancesDeleted>(notification => notification.Ids.Single() == "i-a"),
            Arg.Any<CancellationToken>());
    }

    [Fact(DisplayName = "DeleteAsync treats * as owned while SharedTenantWriteScope is active")]
    public async Task DeleteAsync_WhenSharedTenantWriteScope_DeletesAgnosticInstance()
    {
        var backing = new MemoryStore<WorkflowInstance>();
        backing.Save(new WorkflowInstance { Id = "i-star", TenantId = Tenant.AgnosticTenantId }, x => x.Id);
        var tenantAccessor = new TestTenantAccessor("tenant-a");
        var store = new MemoryWorkflowInstanceStore(backing, tenantAccessor);
        var notifications = Substitute.For<INotificationSender>();
        var manager = new WorkflowInstanceManager(store, null!, notifications, null!, null!, null!, tenantAccessor, TenancyOn);

        bool deleted;
        using (SharedTenantWriteScope.Enter<WorkflowInstance>())
        {
            deleted = await manager.DeleteAsync(new WorkflowInstanceFilter { Id = "i-star" });
        }

        Assert.True(deleted);
        Assert.Null(backing.FindById("i-star"));
        await notifications.Received(1).SendAsync(
            Arg.Is<WorkflowInstancesDeleting>(notification => notification.Ids.Single() == "i-star"),
            Arg.Any<CancellationToken>());
        await notifications.Received(1).SendAsync(
            Arg.Is<WorkflowInstancesDeleted>(notification => notification.Ids.Single() == "i-star"),
            Arg.Any<CancellationToken>());
    }

    [Fact(DisplayName = "BulkDeleteAsync does not notify or delete a * instance for a named tenant")]
    public async Task BulkDeleteAsync_NamedTenantDoesNotNotifyOrDeleteAgnosticInstance()
    {
        var backing = new MemoryStore<WorkflowInstance>();
        backing.Save(new WorkflowInstance { Id = "i-star", TenantId = Tenant.AgnosticTenantId }, x => x.Id);
        var tenantAccessor = new TestTenantAccessor("tenant-a");
        var store = new MemoryWorkflowInstanceStore(backing, tenantAccessor);
        var notifications = Substitute.For<INotificationSender>();
        var manager = new WorkflowInstanceManager(store, null!, notifications, null!, null!, null!, tenantAccessor, TenancyOn);

        var deleted = await manager.BulkDeleteAsync(new WorkflowInstanceFilter());

        Assert.Equal(0, deleted);
        Assert.NotNull(backing.FindById("i-star"));
        await notifications.DidNotReceive().SendAsync(Arg.Any<WorkflowInstancesDeleting>(), Arg.Any<CancellationToken>());
        await notifications.DidNotReceive().SendAsync(Arg.Any<WorkflowInstancesDeleted>(), Arg.Any<CancellationToken>());
    }

    [Fact(DisplayName = "BulkDeleteAsync deletes owned matches and leaves * in the backing store")]
    public async Task BulkDeleteAsync_WhenFilterMatchesAgnosticAndOwned_DeletesOwnedRegardlessOfOrder()
    {
        var backing = new MemoryStore<WorkflowInstance>();
        backing.Save(new WorkflowInstance { Id = "i-star", TenantId = Tenant.AgnosticTenantId }, x => x.Id);
        backing.Save(new WorkflowInstance { Id = "i-a", TenantId = "tenant-a" }, x => x.Id);
        var tenantAccessor = new TestTenantAccessor("tenant-a");
        var store = new MemoryWorkflowInstanceStore(backing, tenantAccessor);
        var notifications = Substitute.For<INotificationSender>();
        var manager = new WorkflowInstanceManager(store, null!, notifications, null!, null!, null!, tenantAccessor, TenancyOn);

        var deleted = await manager.BulkDeleteAsync(new WorkflowInstanceFilter());

        Assert.Equal(1, deleted);
        Assert.Null(backing.FindById("i-a"));
        Assert.NotNull(backing.FindById("i-star"));
        await notifications.Received(1).SendAsync(
            Arg.Is<WorkflowInstancesDeleting>(notification => notification.Ids.Single() == "i-a"),
            Arg.Any<CancellationToken>());
        await notifications.Received(1).SendAsync(
            Arg.Is<WorkflowInstancesDeleted>(notification => notification.Ids.Single() == "i-a"),
            Arg.Any<CancellationToken>());
    }

    [Fact(DisplayName = "The obsolete constructor still bulk-deletes a visible instance, including *")]
    public async Task BulkDeleteAsync_ObsoleteConstructor_DeletesVisibleIncludingAgnostic()
    {
        var backing = new MemoryStore<WorkflowInstance>();
        backing.Save(new WorkflowInstance { Id = "i-star", TenantId = Tenant.AgnosticTenantId }, x => x.Id);
        var store = new MemoryWorkflowInstanceStore(backing);
        var notifications = Substitute.For<INotificationSender>();
#pragma warning disable CS0618 // The released constructor must keep deleting visible instances, including *.
        var manager = new WorkflowInstanceManager(store, null!, notifications, null!, null!, null!);
#pragma warning restore CS0618

        var deleted = await manager.BulkDeleteAsync(new WorkflowInstanceFilter());

        Assert.Equal(1, deleted);
        Assert.Null(backing.FindById("i-star"));
        await notifications.Received(1).SendAsync(
            Arg.Is<WorkflowInstancesDeleting>(notification => notification.Ids.Single() == "i-star"),
            Arg.Any<CancellationToken>());
        await notifications.Received(1).SendAsync(
            Arg.Is<WorkflowInstancesDeleted>(notification => notification.Ids.Single() == "i-star"),
            Arg.Any<CancellationToken>());
    }

    [Fact(DisplayName = "DeleteAsync sends Deleting before the store delete, then Deleted when the store removes rows")]
    public async Task DeleteAsync_SendsDeletingBeforeStoreDelete()
    {
        var store = Substitute.For<IWorkflowInstanceStore>();
        store.FindManyAsync(Arg.Any<WorkflowInstanceFilter>(), Arg.Any<CancellationToken>())
            .Returns(new ValueTask<IEnumerable<WorkflowInstance>>([new WorkflowInstance { Id = "i-t1" }]));
        store.DeleteAsync(Arg.Any<WorkflowInstanceFilter>(), Arg.Any<CancellationToken>()).Returns(new ValueTask<long>(1));
        var notifications = Substitute.For<INotificationSender>();
        var manager = new WorkflowInstanceManager(store, null!, notifications, null!, null!, null!, TestTenantAccessor.Default, TenancyOn);

        var deleted = await manager.DeleteAsync(new() { Id = "i-t1" });

        Assert.True(deleted);
        Received.InOrder(() =>
        {
            notifications.SendAsync(Arg.Any<WorkflowInstancesDeleting>(), Arg.Any<CancellationToken>());
            store.DeleteAsync(Arg.Any<WorkflowInstanceFilter>(), Arg.Any<CancellationToken>());
            notifications.SendAsync(Arg.Any<WorkflowInstancesDeleted>(), Arg.Any<CancellationToken>());
        });
    }

    [Fact(DisplayName = "BulkDeleteAsync sends Deleting before the store delete, then Deleted when the store removes rows")]
    public async Task BulkDeleteAsync_SendsDeletingBeforeStoreDelete()
    {
        var store = Substitute.For<IWorkflowInstanceStore>();
        store.SummarizeManyAsync(Arg.Any<WorkflowInstanceFilter>(), Arg.Any<CancellationToken>())
            .Returns(new ValueTask<IEnumerable<WorkflowInstanceSummary>>([new WorkflowInstanceSummary { Id = "i-t1" }]));
        store.DeleteAsync(Arg.Any<WorkflowInstanceFilter>(), Arg.Any<CancellationToken>()).Returns(new ValueTask<long>(1));
        var notifications = Substitute.For<INotificationSender>();
        var manager = new WorkflowInstanceManager(store, null!, notifications, null!, null!, null!, TestTenantAccessor.Default, TenancyOn);

        var deleted = await manager.BulkDeleteAsync(new WorkflowInstanceFilter());

        Assert.Equal(1, deleted);
        Received.InOrder(() =>
        {
            notifications.SendAsync(Arg.Any<WorkflowInstancesDeleting>(), Arg.Any<CancellationToken>());
            store.DeleteAsync(Arg.Any<WorkflowInstanceFilter>(), Arg.Any<CancellationToken>());
            notifications.SendAsync(Arg.Any<WorkflowInstancesDeleted>(), Arg.Any<CancellationToken>());
        });
    }

    [Fact(DisplayName = "DeleteAsync still sends Deleting before the store delete when the store removes nothing")]
    public async Task DeleteAsync_WhenStoreCountIsZero_SendsDeletingBeforeDeleteAndSkipsDeleted()
    {
        var store = Substitute.For<IWorkflowInstanceStore>();
        store.FindManyAsync(Arg.Any<WorkflowInstanceFilter>(), Arg.Any<CancellationToken>())
            .Returns(new ValueTask<IEnumerable<WorkflowInstance>>([new WorkflowInstance { Id = "i-t1" }]));
        store.DeleteAsync(Arg.Any<WorkflowInstanceFilter>(), Arg.Any<CancellationToken>()).Returns(new ValueTask<long>(0));
        var notifications = Substitute.For<INotificationSender>();
        var manager = new WorkflowInstanceManager(store, null!, notifications, null!, null!, null!, TestTenantAccessor.Default, TenancyOn);

        var deleted = await manager.DeleteAsync(new() { Id = "i-t1" });

        Assert.False(deleted);
        Received.InOrder(() =>
        {
            notifications.SendAsync(Arg.Any<WorkflowInstancesDeleting>(), Arg.Any<CancellationToken>());
            store.DeleteAsync(Arg.Any<WorkflowInstanceFilter>(), Arg.Any<CancellationToken>());
        });
        await notifications.DidNotReceive().SendAsync(Arg.Any<WorkflowInstancesDeleted>(), Arg.Any<CancellationToken>());
    }

    [Fact(DisplayName = "BulkDeleteAsync deletes owned IDs in batches of 500 and returns the combined count")]
    public async Task BulkDeleteAsync_WhenMoreThanBatchSize_DeletesInBatchesAndReturnsCombinedCount()
    {
        const int ownedCount = 1201;
        var summaries = Enumerable.Range(0, ownedCount)
            .Select(i => new WorkflowInstanceSummary { Id = $"i-{i}" })
            .ToList();
        var store = Substitute.For<IWorkflowInstanceStore>();
        store.SummarizeManyAsync(Arg.Any<WorkflowInstanceFilter>(), Arg.Any<CancellationToken>())
            .Returns(new ValueTask<IEnumerable<WorkflowInstanceSummary>>(summaries));
        store.DeleteAsync(Arg.Any<WorkflowInstanceFilter>(), Arg.Any<CancellationToken>())
            .Returns(callInfo => new ValueTask<long>(callInfo.Arg<WorkflowInstanceFilter>().Ids!.Count));
        var notifications = Substitute.For<INotificationSender>();
        var manager = new WorkflowInstanceManager(store, null!, notifications, null!, null!, null!, TestTenantAccessor.Default, TenancyOn);

        var deleted = await manager.BulkDeleteAsync(new() { TenantAgnostic = true });

        Assert.Equal(ownedCount, deleted);
        await store.Received(1).SummarizeManyAsync(Arg.Is<WorkflowInstanceFilter>(f => !f.TenantAgnostic), Arg.Any<CancellationToken>());
        await store.Received(3).DeleteAsync(Arg.Is<WorkflowInstanceFilter>(f => f.Ids != null && (f.Ids.Count == 500 || f.Ids.Count == 201)), Arg.Any<CancellationToken>());
        await notifications.Received(3).SendAsync(Arg.Any<WorkflowInstancesDeleting>(), Arg.Any<CancellationToken>());
        await notifications.Received(3).SendAsync(Arg.Any<WorkflowInstancesDeleted>(), Arg.Any<CancellationToken>());
    }

    [Fact(DisplayName = "BulkDeleteAsync still sends Deleting before the store delete when the store removes nothing")]
    public async Task BulkDeleteAsync_WhenStoreCountIsZero_SendsDeletingBeforeDeleteAndSkipsDeleted()
    {
        var store = Substitute.For<IWorkflowInstanceStore>();
        store.SummarizeManyAsync(Arg.Any<WorkflowInstanceFilter>(), Arg.Any<CancellationToken>())
            .Returns(new ValueTask<IEnumerable<WorkflowInstanceSummary>>([new WorkflowInstanceSummary { Id = "i-t1" }]));
        store.DeleteAsync(Arg.Any<WorkflowInstanceFilter>(), Arg.Any<CancellationToken>()).Returns(new ValueTask<long>(0));
        var notifications = Substitute.For<INotificationSender>();
        var manager = new WorkflowInstanceManager(store, null!, notifications, null!, null!, null!, TestTenantAccessor.Default, TenancyOn);

        var deleted = await manager.BulkDeleteAsync(new WorkflowInstanceFilter());

        Assert.Equal(0, deleted);
        Received.InOrder(() =>
        {
            notifications.SendAsync(Arg.Any<WorkflowInstancesDeleting>(), Arg.Any<CancellationToken>());
            store.DeleteAsync(Arg.Any<WorkflowInstanceFilter>(), Arg.Any<CancellationToken>());
        });
        await notifications.DidNotReceive().SendAsync(Arg.Any<WorkflowInstancesDeleted>(), Arg.Any<CancellationToken>());
    }

    private static ITenancyStatus TenancyOn { get; } = new EnabledTenancyStatus();

    private sealed class EnabledTenancyStatus : ITenancyStatus
    {
        public bool IsEnabled => true;
    }
}
