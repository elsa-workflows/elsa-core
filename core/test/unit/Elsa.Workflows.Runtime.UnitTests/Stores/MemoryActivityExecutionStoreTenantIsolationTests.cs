using Elsa.Common.Entities;
using Elsa.Common.Multitenancy;
using Elsa.Common.Services;
using Elsa.Testing.Shared.Multitenancy;
using Elsa.Workflows;
using Elsa.Workflows.Runtime.Entities;
using Elsa.Workflows.Runtime.Filters;
using Elsa.Workflows.Runtime.OrderDefinitions;
using Elsa.Workflows.Runtime.Stores;

namespace Elsa.Workflows.Runtime.UnitTests.Stores;

/// <summary>
/// Memory activity execution records must honor ambient tenant the same way EF does via
/// <c>SetTenantIdFilter</c> / <c>ApplyTenantId</c>. Contracts have no TenantAgnostic flag.
/// </summary>
public class MemoryActivityExecutionStoreTenantIsolationTests
{
    [Fact(DisplayName = "Find and count hide other tenants and keep * visible")]
    public async Task FindAndCount_HideOtherTenants_AndKeepAgnosticVisible()
    {
        // Arrange
        var backing = new MemoryStore<ActivityExecutionRecord>();
        SeedMixedTenants(backing);
        var store = CreateStore("tenant-a", backing);

        // Act
        var own = await store.FindAsync(new ActivityExecutionRecordFilter { Id = "ae-a" });
        var star = await store.FindAsync(new ActivityExecutionRecordFilter { Id = "ae-star" });
        var other = await store.FindAsync(new ActivityExecutionRecordFilter { Id = "ae-b" });
        var many = (await store.FindManyAsync(new ActivityExecutionRecordFilter())).ToList();
        var summaries = (await store.FindManySummariesAsync(new ActivityExecutionRecordFilter())).ToList();
        var count = await store.CountAsync(new ActivityExecutionRecordFilter());

        // Assert
        Assert.NotNull(own);
        Assert.Equal("ae-a", own.Id);
        Assert.NotNull(star);
        Assert.Equal("ae-star", star.Id);
        Assert.Null(other);
        Assert.Equal(2, many.Count);
        Assert.Contains(many, x => x.Id == "ae-a");
        Assert.Contains(many, x => x.Id == "ae-star");
        Assert.DoesNotContain(many, x => x.Id == "ae-b");
        Assert.Equal(2, summaries.Count);
        Assert.Equal(2, count);
        Assert.Equal(0, await store.CountAsync(new ActivityExecutionRecordFilter { Id = "ae-b" }));
    }

    [Fact(DisplayName = "With no ITenancyStatus, DeleteManyAsync does not remove * or foreign rows")]
    public async Task DeleteManyAsync_WhenTenancyStatusMissing_DoesNotDeleteAgnosticOrForeignRows()
    {
        var backing = new MemoryStore<ActivityExecutionRecord>();
        SeedMixedTenants(backing);
        var store = new MemoryActivityExecutionStore(backing, new TestTenantAccessor("tenant-a"), tenancyStatus: null);

        var deleted = await store.DeleteManyAsync(new ActivityExecutionRecordFilter());

        Assert.Equal(1, deleted);
        Assert.Null(backing.FindById("ae-a"));
        Assert.NotNull(backing.FindById("ae-star"));
        Assert.NotNull(backing.FindById("ae-b"));
    }

    [Fact(DisplayName = "DeleteManyAsync removes only owned rows and leaves * rows")]
    public async Task DeleteManyAsync_RemovesOnlyOwnedRows_AndLeavesAgnosticRows()
    {
        // Arrange
        var backing = new MemoryStore<ActivityExecutionRecord>();
        SeedMixedTenants(backing);
        var tenantA = CreateStore("tenant-a", backing);
        var tenantB = CreateStore("tenant-b", backing);

        // Act
        var deleted = await tenantA.DeleteManyAsync(new ActivityExecutionRecordFilter());
        var remainingForB = (await tenantB.FindManyAsync(new ActivityExecutionRecordFilter())).ToList();
        var remainingForA = (await tenantA.FindManyAsync(new ActivityExecutionRecordFilter())).ToList();
        var remainingStar = backing.FindById("ae-star");

        // Assert
        Assert.Equal(1, deleted);
        Assert.Equal("ae-star", Assert.Single(remainingForA).Id);
        Assert.NotNull(remainingStar);
        Assert.Equal(Tenant.AgnosticTenantId, remainingStar.TenantId);
        Assert.Equal(2, remainingForB.Count);
        Assert.Contains(remainingForB, x => x.Id == "ae-b");
        Assert.Contains(remainingForB, x => x.Id == "ae-star");
        Assert.DoesNotContain(remainingForB, x => x.Id == "ae-a");
        Assert.Null(backing.FindById("ae-a"));
    }

    [Fact(DisplayName = "SaveAsync rejects a record whose TenantId belongs to another tenant")]
    public async Task SaveAsync_WhenTenantIdBelongsToAnotherTenant_ThrowsAndWritesNothing()
    {
        // Arrange
        var backing = new MemoryStore<ActivityExecutionRecord>();
        var store = CreateStore("tenant-a", backing);
        var record = Record("ae-foreign", "tenant-b");

        // Act
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => store.SaveAsync(record));

        // Assert
        Assert.Equal("The record belongs to a different tenant.", ex.Message);
        Assert.Null(backing.FindById("ae-foreign"));
    }

    [Fact(DisplayName = "SaveManyAsync treats a repeated new Id as an update and keeps the first TenantId")]
    public async Task SaveManyAsync_WhenRepeatedNewId_UpdatesPayloadAndKeepsFirstTenantId()
    {
        // Arrange
        var backing = new MemoryStore<ActivityExecutionRecord>();
        backing.Save(Record("ae-new", tenantId: null, activityName: "seed"), x => x.Id);
        var store = CreateStore(Tenant.DefaultTenantId, backing);
        var first = Record("ae-new", tenantId: null, activityName: "first");
        var second = Record("ae-new", tenantId: null, activityName: "second");

        // Act
        await store.SaveManyAsync([first, second]);
        var stored = backing.FindById("ae-new");

        // Assert
        Assert.NotNull(stored);
        Assert.Equal("second", stored.ActivityName);
        Assert.Null(stored.TenantId);
        Assert.Null(first.TenantId);
    }

    [Fact(DisplayName = "SaveManyAsync treats a repeated Id that did not exist before the batch as an update")]
    public async Task SaveManyAsync_WhenRepeatedIdDidNotExistBeforeBatch_UpdatesPayloadAndKeepsFirstTenantId()
    {
        var backing = new MemoryStore<ActivityExecutionRecord>();
        var store = CreateStore("tenant-a", backing);
        var first = Record("ae-new", tenantId: null, activityName: "first");
        var second = Record("ae-new", tenantId: null, activityName: "second");

        await store.SaveManyAsync([first, second]);
        var stored = backing.FindById("ae-new");

        Assert.NotNull(stored);
        Assert.Equal("second", stored.ActivityName);
        Assert.Equal("tenant-a", stored.TenantId);
        Assert.Equal("tenant-a", first.TenantId);
    }

    [Fact(DisplayName = "SaveManyAsync rejects a repeated new Id whose second TenantId belongs to another tenant")]
    public async Task SaveManyAsync_WhenRepeatedNewIdHasForeignTenantId_ThrowsAndWritesNothing()
    {
        // Arrange
        var backing = new MemoryStore<ActivityExecutionRecord>();
        var store = CreateStore("tenant-a", backing);
        var first = Record("ae-new", tenantId: null, activityName: "first");
        var second = Record("ae-new", "tenant-b", activityName: "stolen");

        // Act
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => store.SaveManyAsync([first, second]));

        // Assert
        Assert.Equal("The record belongs to a different tenant.", ex.Message);
        Assert.Null(backing.FindById("ae-new"));
    }

    [Fact(DisplayName = "SaveAsync refuses to overwrite another tenant's row by Id")]
    public async Task SaveAsync_WhenOtherTenantOwnsId_ThrowsAndLeavesExisting()
    {
        // Arrange
        var backing = new MemoryStore<ActivityExecutionRecord>();
        var tenantA = new MemoryActivityExecutionStore(backing, new TestTenantAccessor("tenant-a"));
        var tenantB = new MemoryActivityExecutionStore(backing, new TestTenantAccessor("tenant-b"));
        await tenantA.SaveAsync(Record("shared", "tenant-a", activityName: "owner"));

        // Act
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            tenantB.SaveAsync(Record("shared", "tenant-b", activityName: "stolen")));
        var remaining = await tenantA.FindAsync(new ActivityExecutionRecordFilter { Id = "shared" });

        // Assert
        Assert.Contains("shared", ex.Message);
        Assert.NotNull(remaining);
        Assert.Equal("tenant-a", remaining.TenantId);
        Assert.Equal("owner", remaining.ActivityName);
    }

    [Fact(DisplayName = "SaveManyAsync refuses a cross-tenant Id and writes nothing from that batch")]
    public async Task SaveManyAsync_WhenOtherTenantOwnsId_ThrowsAndWritesNothing()
    {
        // Arrange
        var backing = new MemoryStore<ActivityExecutionRecord>();
        var tenantA = new MemoryActivityExecutionStore(backing, new TestTenantAccessor("tenant-a"));
        var tenantB = new MemoryActivityExecutionStore(backing, new TestTenantAccessor("tenant-b"));
        await tenantA.SaveAsync(Record("shared", "tenant-a", activityName: "owner"));

        // Act
        await Assert.ThrowsAsync<InvalidOperationException>(() => tenantB.SaveManyAsync(
        [
            Record("from-b", "tenant-b", activityName: "should-not-land"),
            Record("shared", "tenant-b", activityName: "stolen")
        ]));

        // Assert
        Assert.Null(await tenantB.FindAsync(new ActivityExecutionRecordFilter { Id = "from-b" }));
        var remaining = await tenantA.FindAsync(new ActivityExecutionRecordFilter { Id = "shared" });
        Assert.NotNull(remaining);
        Assert.Equal("owner", remaining.ActivityName);
        Assert.Equal("tenant-a", remaining.TenantId);
    }

    [Fact(DisplayName = "SaveAsync still upserts a visible same-tenant row and keeps TenantId")]
    public async Task SaveAsync_WhenSameTenantOwnsId_UpsertsAndKeepsTenantId()
    {
        // Arrange
        var store = CreateStore("tenant-a");
        await store.SaveAsync(Record("ae-a", "tenant-a", activityName: "before"));

        // Act
        await store.SaveAsync(Record("ae-a", "tenant-a", activityName: "after"));
        var found = await store.FindAsync(new ActivityExecutionRecordFilter { Id = "ae-a" });

        // Assert
        Assert.NotNull(found);
        Assert.Equal("after", found.ActivityName);
        Assert.Equal("tenant-a", found.TenantId);
    }

    [Fact(DisplayName = "SaveAsync stamps the ambient tenant when TenantId is unset and keeps an explicit TenantId")]
    public async Task SaveAsync_StampsAmbientTenant_AndKeepsExplicitTenantId()
    {
        // Arrange
        var store = CreateStore("tenant-a");
        var unset = Record("ae-new", tenantId: null);
        var explicitTenant = Record("ae-a", "tenant-a");

        // Act
        await store.SaveAsync(unset);
        await store.SaveAsync(explicitTenant);

        // Assert
        Assert.Equal("tenant-a", unset.TenantId);
        Assert.Equal("tenant-a", (await store.FindAsync(new ActivityExecutionRecordFilter { Id = "ae-new" }))!.TenantId);
        Assert.Equal("tenant-a", explicitTenant.TenantId);
    }

    [Fact(DisplayName = "SaveAsync rejects an explicit * TenantId from a named tenant")]
    public async Task SaveAsync_WhenNamedTenantWritesAgnosticTenantId_ThrowsAndWritesNothing()
    {
        // Arrange
        var backing = new MemoryStore<ActivityExecutionRecord>();
        var store = CreateStore("tenant-a", backing);
        var record = Record("ae-star", Tenant.AgnosticTenantId);

        // Act
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => store.SaveAsync(record));

        // Assert
        Assert.Equal("The record belongs to a different tenant.", ex.Message);
        Assert.Null(backing.FindById("ae-star"));
    }

    [Fact(DisplayName = "Named tenant cannot replace a * row")]
    public async Task SaveAsync_WhenAgnosticRowExists_NamedTenantThrowsAndLeavesExisting()
    {
        // Arrange
        var backing = new MemoryStore<ActivityExecutionRecord>();
        var agnostic = new MemoryActivityExecutionStore(backing, new TestTenantAccessor(Tenant.AgnosticTenantId));
        var tenantB = new MemoryActivityExecutionStore(backing, new TestTenantAccessor("tenant-b"));
        await agnostic.SaveAsync(Record("shared", Tenant.AgnosticTenantId, activityName: "star"));

        // Act
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            tenantB.SaveAsync(Record("shared", "tenant-b", activityName: "stolen")));
        var remaining = await agnostic.FindAsync(new ActivityExecutionRecordFilter { Id = "shared" });

        // Assert
        Assert.Contains("shared", ex.Message);
        Assert.NotNull(remaining);
        Assert.Equal(Tenant.AgnosticTenantId, remaining.TenantId);
        Assert.Equal("star", remaining.ActivityName);
    }

    [Fact(DisplayName = "Null TenantId rows stay visible under the default tenant and hidden from a named tenant")]
    public async Task NullTenantId_VisibleToDefaultTenant_HiddenFromNamedTenant()
    {
        // Arrange
        var forDefault = StoreWithPreassignedRows(Tenant.DefaultTenantId);
        var forNamed = StoreWithPreassignedRows("tenant-a");

        // Act
        var defaultCount = await forDefault.CountAsync(new ActivityExecutionRecordFilter());
        var defaultFound = await forDefault.FindAsync(new ActivityExecutionRecordFilter { Id = "ae-null" });
        var namedCount = await forNamed.CountAsync(new ActivityExecutionRecordFilter());
        var namedFound = await forNamed.FindAsync(new ActivityExecutionRecordFilter { Id = "ae-a" });
        var namedNull = await forNamed.FindAsync(new ActivityExecutionRecordFilter { Id = "ae-null" });

        // Assert
        Assert.Equal(1, defaultCount);
        Assert.NotNull(defaultFound);
        Assert.Equal("ae-null", defaultFound.Id);
        Assert.Equal(1, namedCount);
        Assert.NotNull(namedFound);
        Assert.Equal("ae-a", namedFound.Id);
        Assert.Null(namedNull);
    }

    [Fact(DisplayName = "FindManyAsync applies order after tenant admission")]
    public async Task FindManyAsync_AppliesOrderAfterTenantFilter()
    {
        // Arrange
        var backing = new MemoryStore<ActivityExecutionRecord>();
        var started = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        backing.Save(Record("ae-b", "tenant-b", startedAt: started), x => x.Id);
        var store = CreateStore("tenant-a", backing);
        await store.SaveAsync(Record("ae-late", "tenant-a", startedAt: started.AddMinutes(2)));
        backing.Save(Record("ae-star", Tenant.AgnosticTenantId, startedAt: started.AddMinutes(1)), x => x.Id);
        await store.SaveAsync(Record("ae-early", "tenant-a", startedAt: started));
        var order = new ActivityExecutionRecordOrder<DateTimeOffset>(x => x.StartedAt, OrderDirection.Ascending);

        // Act
        var found = (await store.FindManyAsync(new ActivityExecutionRecordFilter(), order)).ToList();
        var summaries = (await store.FindManySummariesAsync(new ActivityExecutionRecordFilter(), order)).ToList();

        // Assert
        Assert.Equal(["ae-early", "ae-star", "ae-late"], found.Select(x => x.Id).ToArray());
        Assert.Equal(["ae-early", "ae-star", "ae-late"], summaries.Select(x => x.Id).ToArray());
        Assert.DoesNotContain(found, x => x.Id == "ae-b");
    }

    [Fact(DisplayName = "With no accessor, single-tenant behaviour is unchanged")]
    public async Task NoAccessor_LeavesSingleTenantBehaviourUnchanged()
    {
        // Arrange
        var store = new MemoryActivityExecutionStore(new MemoryStore<ActivityExecutionRecord>());
        await store.SaveAsync(Record("ae-1", tenantId: null, activityName: "first"));
        await store.SaveAsync(Record("ae-2", tenantId: null));

        // Act
        await store.SaveAsync(Record("ae-1", tenantId: null, activityName: "updated"));
        var found = (await store.FindManyAsync(new ActivityExecutionRecordFilter())).ToList();
        var count = await store.CountAsync(new ActivityExecutionRecordFilter());
        var deleted = await store.DeleteManyAsync(new ActivityExecutionRecordFilter { Id = "ae-2" });
        var remaining = await store.FindAsync(new ActivityExecutionRecordFilter { Id = "ae-1" });

        // Assert
        Assert.Equal(2, found.Count);
        Assert.Equal(2, count);
        Assert.Equal(1, deleted);
        Assert.NotNull(remaining);
        Assert.Equal("updated", remaining.ActivityName);
        Assert.Null(remaining.TenantId);
        Assert.All(found, record => Assert.Null(record.TenantId));
    }

    [Fact(DisplayName = "With no accessor, a named TenantId stays findable, countable and deletable")]
    public async Task NoAccessor_NamedTenantId_RemainsVisible()
    {
        // Arrange
        var store = new MemoryActivityExecutionStore(new MemoryStore<ActivityExecutionRecord>());
        await store.SaveAsync(Record("ae-named", "tenant-a"));

        // Act
        var found = await store.FindAsync(new ActivityExecutionRecordFilter { Id = "ae-named" });
        var count = await store.CountAsync(new ActivityExecutionRecordFilter());
        var deleted = await store.DeleteManyAsync(new ActivityExecutionRecordFilter { Id = "ae-named" });

        // Assert
        Assert.NotNull(found);
        Assert.Equal("tenant-a", found.TenantId);
        Assert.Equal(1, count);
        Assert.Equal(1, deleted);
        Assert.Null(await store.FindAsync(new ActivityExecutionRecordFilter { Id = "ae-named" }));
    }

    private static MemoryActivityExecutionStore CreateStore(string tenantId, MemoryStore<ActivityExecutionRecord>? backing = null) =>
        new(backing ?? new MemoryStore<ActivityExecutionRecord>(), new TestTenantAccessor(tenantId));

    private static MemoryActivityExecutionStore StoreWithPreassignedRows(string ambientTenantId)
    {
        var backing = new MemoryStore<ActivityExecutionRecord>();
        backing.Save(Record("ae-null", tenantId: null), x => x.Id);
        backing.Save(Record("ae-a", "tenant-a"), x => x.Id);
        return CreateStore(ambientTenantId, backing);
    }

    private static void SeedMixedTenants(MemoryStore<ActivityExecutionRecord> backing)
    {
        backing.Save(Record("ae-a", "tenant-a"), x => x.Id);
        backing.Save(Record("ae-b", "tenant-b"), x => x.Id);
        backing.Save(Record("ae-star", Tenant.AgnosticTenantId), x => x.Id);
    }

    private static ActivityExecutionRecord Record(
        string id,
        string? tenantId = null,
        string? activityName = null,
        DateTimeOffset? startedAt = null) =>
        new()
        {
            Id = id,
            TenantId = tenantId,
            WorkflowInstanceId = "instance-1",
            ActivityId = id,
            ActivityNodeId = $"node-{id}",
            ActivityType = "Elsa.WriteLine",
            ActivityTypeVersion = 1,
            ActivityName = activityName ?? id,
            Status = ActivityStatus.Running,
            StartedAt = startedAt ?? new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero)
        };
}
