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
        var store = CreateStore("tenant-a");
        await SeedMixedTenantsAsync(store);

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

    [Fact(DisplayName = "DeleteManyAsync does not remove another tenant's rows")]
    public async Task DeleteManyAsync_DoesNotDeleteOtherTenantRows()
    {
        // Arrange
        var backing = new MemoryStore<ActivityExecutionRecord>();
        var tenantA = new MemoryActivityExecutionStore(backing, new TestTenantAccessor("tenant-a"));
        var tenantB = new MemoryActivityExecutionStore(backing, new TestTenantAccessor("tenant-b"));
        await SeedMixedTenantsAsync(tenantA);

        // Act
        var deleted = await tenantA.DeleteManyAsync(new ActivityExecutionRecordFilter());
        var remainingForB = (await tenantB.FindManyAsync(new ActivityExecutionRecordFilter())).ToList();
        var remainingForA = (await tenantA.FindManyAsync(new ActivityExecutionRecordFilter())).ToList();

        // Assert
        Assert.Equal(2, deleted);
        Assert.Empty(remainingForA);
        Assert.Single(remainingForB);
        Assert.Equal("ae-b", remainingForB[0].Id);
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

    [Fact(DisplayName = "SaveAsync stamps the ambient tenant when TenantId is unset and does not overwrite *")]
    public async Task SaveAsync_StampsAmbientTenant_AndDoesNotOverwriteAgnostic()
    {
        // Arrange
        var store = CreateStore("tenant-a");
        var unset = Record("ae-new", tenantId: null);
        var agnostic = Record("ae-star", Tenant.AgnosticTenantId);
        var explicitTenant = Record("ae-a", "tenant-a");

        // Act
        await store.SaveAsync(unset);
        await store.SaveAsync(agnostic);
        await store.SaveAsync(explicitTenant);

        // Assert
        Assert.Equal("tenant-a", unset.TenantId);
        Assert.Equal("tenant-a", (await store.FindAsync(new ActivityExecutionRecordFilter { Id = "ae-new" }))!.TenantId);
        Assert.Equal(Tenant.AgnosticTenantId, agnostic.TenantId);
        Assert.Equal("tenant-a", explicitTenant.TenantId);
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
        var store = CreateStore("tenant-a");
        var started = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        await store.SaveAsync(Record("ae-b", "tenant-b", startedAt: started));
        await store.SaveAsync(Record("ae-late", "tenant-a", startedAt: started.AddMinutes(2)));
        await store.SaveAsync(Record("ae-star", Tenant.AgnosticTenantId, startedAt: started.AddMinutes(1)));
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

    private static MemoryActivityExecutionStore CreateStore(string tenantId) =>
        new(new MemoryStore<ActivityExecutionRecord>(), new TestTenantAccessor(tenantId));

    private static MemoryActivityExecutionStore StoreWithPreassignedRows(string ambientTenantId)
    {
        var backing = new MemoryStore<ActivityExecutionRecord>();
        backing.Save(Record("ae-null", tenantId: null), x => x.Id);
        backing.Save(Record("ae-a", "tenant-a"), x => x.Id);
        return new MemoryActivityExecutionStore(backing, new TestTenantAccessor(ambientTenantId));
    }

    private static async Task SeedMixedTenantsAsync(MemoryActivityExecutionStore store)
    {
        await store.SaveAsync(Record("ae-a", "tenant-a"));
        await store.SaveAsync(Record("ae-b", "tenant-b"));
        await store.SaveAsync(Record("ae-star", Tenant.AgnosticTenantId));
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
