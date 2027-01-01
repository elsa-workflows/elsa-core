using Elsa.Common.Multitenancy;
using Elsa.Common.Services;
using Elsa.Mediator.Contracts;
using Elsa.Testing.Shared.Multitenancy;
using Elsa.Workflows;
using Elsa.Workflows.Runtime.Entities;
using Elsa.Workflows.Runtime.Filters;
using Elsa.Workflows.Runtime.Notifications;
using Elsa.Workflows.Runtime.Stores;
using NSubstitute;

namespace Elsa.Workflows.Runtime.UnitTests.Services;

public class DefaultActivityExecutionManagerTests
{
    [Fact(DisplayName = "With no ITenancyStatus, a named tenant cannot DeleteMany a * record")]
    public async Task DeleteManyAsync_WhenTenancyStatusMissing_DoesNotDeleteAgnosticRecord()
    {
        var backing = new MemoryStore<ActivityExecutionRecord>();
        backing.Save(Record("ae-a", "tenant-a"), x => x.Id);
        backing.Save(Record("ae-star", Tenant.AgnosticTenantId), x => x.Id);
        var tenantAccessor = new TestTenantAccessor("tenant-a");
        var store = new MemoryActivityExecutionStore(backing, tenantAccessor, tenancyStatus: null);
        var notifications = Substitute.For<INotificationSender>();
        var manager = new DefaultActivityExecutionManager(store, notifications, tenantAccessor);

        var deleted = await manager.DeleteManyAsync(new ActivityExecutionRecordFilter());

        Assert.Equal(1, deleted);
        Assert.Null(backing.FindById("ae-a"));
        Assert.NotNull(backing.FindById("ae-star"));
        await notifications.Received(1).SendAsync(
            Arg.Is<ActivityExecutionRecordDeleted>(notification => notification.Record.Id == "ae-a"),
            Arg.Any<CancellationToken>());
        await notifications.DidNotReceive().SendAsync(
            Arg.Is<ActivityExecutionRecordDeleted>(notification => notification.Record.Id == "ae-star"),
            Arg.Any<CancellationToken>());
    }

    [Fact(DisplayName = "DeleteManyAsync counts and notifies only records that were actually deleted")]
    public async Task DeleteManyAsync_CountsAndNotifiesOnlyDeletedRecords()
    {
        var backing = new MemoryStore<ActivityExecutionRecord>();
        backing.Save(Record("ae-a", "tenant-a"), x => x.Id);
        backing.Save(Record("ae-star", Tenant.AgnosticTenantId), x => x.Id);
        var tenantAccessor = new TestTenantAccessor("tenant-a");
        var store = new MemoryActivityExecutionStore(backing, tenantAccessor);
        var notifications = Substitute.For<INotificationSender>();
        var manager = new DefaultActivityExecutionManager(store, notifications, tenantAccessor, TenancyOn);

        var deleted = await manager.DeleteManyAsync(new ActivityExecutionRecordFilter());

        Assert.Equal(1, deleted);
        Assert.Null(backing.FindById("ae-a"));
        var remainingStar = backing.FindById("ae-star");
        Assert.NotNull(remainingStar);
        Assert.Equal(Tenant.AgnosticTenantId, remainingStar.TenantId);
        await notifications.Received(1).SendAsync(
            Arg.Is<ActivityExecutionRecordDeleted>(notification => notification.Record.Id == "ae-a"),
            Arg.Any<CancellationToken>());
        await notifications.DidNotReceive().SendAsync(
            Arg.Is<ActivityExecutionRecordDeleted>(notification => notification.Record.Id == "ae-star"),
            Arg.Any<CancellationToken>());
    }

    [Fact(DisplayName = "The obsolete constructor still deletes a visible record, including *")]
    public async Task DeleteManyAsync_ObsoleteConstructor_DeletesVisibleRecordsIncludingAgnostic()
    {
        var backing = new MemoryStore<ActivityExecutionRecord>();
        backing.Save(Record("ae-star", Tenant.AgnosticTenantId), x => x.Id);
        var store = new MemoryActivityExecutionStore(backing);
        var notifications = Substitute.For<INotificationSender>();
#pragma warning disable CS0618 // The released constructor must keep deleting visible records, including *.
        var manager = new DefaultActivityExecutionManager(store, notifications);
#pragma warning restore CS0618

        var deleted = await manager.DeleteManyAsync(new ActivityExecutionRecordFilter());

        Assert.Equal(1, deleted);
        Assert.Null(backing.FindById("ae-star"));
        await notifications.Received(1).SendAsync(
            Arg.Is<ActivityExecutionRecordDeleted>(notification => notification.Record.Id == "ae-star"),
            Arg.Any<CancellationToken>());
    }

    [Fact(DisplayName = "DeleteManyAsync treats * as owned while SharedTenantWriteScope is active")]
    public async Task DeleteManyAsync_WhenSharedTenantWriteScope_DeletesAgnosticRecord()
    {
        var backing = new MemoryStore<ActivityExecutionRecord>();
        backing.Save(Record("ae-star", Tenant.AgnosticTenantId), x => x.Id);
        var tenantAccessor = new TestTenantAccessor("tenant-a");
        var store = new MemoryActivityExecutionStore(backing, tenantAccessor);
        var notifications = Substitute.For<INotificationSender>();
        var manager = new DefaultActivityExecutionManager(store, notifications, tenantAccessor, TenancyOn);

        long deleted;
        using (SharedTenantWriteScope.Enter<ActivityExecutionRecord>())
        {
            deleted = await manager.DeleteManyAsync(new ActivityExecutionRecordFilter());
        }

        Assert.Equal(1, deleted);
        Assert.Null(backing.FindById("ae-star"));
        await notifications.Received(1).SendAsync(
            Arg.Is<ActivityExecutionRecordDeleted>(notification => notification.Record.Id == "ae-star"),
            Arg.Any<CancellationToken>());
    }

    [Fact(DisplayName = "DeleteManyAsync deletes owned records in batches of 500 and returns the combined count")]
    public async Task DeleteManyAsync_WhenMoreThanBatchSize_DeletesInBatchesAndReturnsCombinedCount()
    {
        const int ownedCount = 1201;
        var records = Enumerable.Range(0, ownedCount).Select(i => Record($"ae-{i}", Tenant.DefaultTenantId)).ToList();
        var store = Substitute.For<IActivityExecutionStore>();
        store.FindManyAsync(Arg.Any<ActivityExecutionRecordFilter>(), Arg.Any<CancellationToken>()).Returns(records);
        store.DeleteManyAsync(Arg.Any<ActivityExecutionRecordFilter>(), Arg.Any<CancellationToken>())
            .Returns(callInfo => (long)callInfo.Arg<ActivityExecutionRecordFilter>().Ids!.Count);
        var notifications = Substitute.For<INotificationSender>();
        var manager = new DefaultActivityExecutionManager(store, notifications, TestTenantAccessor.Default, TenancyOn);

        var deleted = await manager.DeleteManyAsync(new ActivityExecutionRecordFilter());

        Assert.Equal(ownedCount, deleted);
        await store.Received(3).DeleteManyAsync(Arg.Is<ActivityExecutionRecordFilter>(f => f.Ids != null && (f.Ids.Count == 500 || f.Ids.Count == 201)), Arg.Any<CancellationToken>());
        await notifications.Received(ownedCount).SendAsync(Arg.Any<ActivityExecutionRecordDeleted>(), Arg.Any<CancellationToken>());
    }

    private static ActivityExecutionRecord Record(string id, string? tenantId) =>
        new()
        {
            Id = id,
            TenantId = tenantId,
            WorkflowInstanceId = "instance-1",
            ActivityId = id,
            ActivityNodeId = $"node-{id}",
            ActivityType = "Elsa.WriteLine",
            ActivityTypeVersion = 1,
            ActivityName = id,
            Status = ActivityStatus.Running,
            StartedAt = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero)
        };

    private static ITenancyStatus TenancyOn { get; } = new EnabledTenancyStatus();

    private sealed class EnabledTenancyStatus : ITenancyStatus
    {
        public bool IsEnabled => true;
    }
}
