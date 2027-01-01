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

/// <summary>
/// Memory workflow execution logs must honor ambient tenant the same way EF does via
/// <c>SetTenantIdFilter</c> / <c>ApplyTenantId</c>. Contracts have no TenantAgnostic flag.
/// </summary>
public class MemoryWorkflowExecutionLogStoreTenantIsolationTests
{
    [Fact(DisplayName = "Find and count hide other tenants and keep * visible")]
    public async Task FindAndCount_HideOtherTenants_AndKeepAgnosticVisible()
    {
        // Arrange
        var backing = new MemoryStore<WorkflowExecutionLogRecord>();
        SeedMixedTenants(backing);
        var store = CreateStore("tenant-a", backing);

        // Act
        var own = await store.FindAsync(new WorkflowExecutionLogRecordFilter { Id = "el-a" });
        var star = await store.FindAsync(new WorkflowExecutionLogRecordFilter { Id = "el-star" });
        var other = await store.FindAsync(new WorkflowExecutionLogRecordFilter { Id = "el-b" });
        var page = await store.FindManyAsync(new WorkflowExecutionLogRecordFilter(), PageArgs.All);

        // Assert
        Assert.NotNull(own);
        Assert.Equal("el-a", own.Id);
        Assert.NotNull(star);
        Assert.Equal("el-star", star.Id);
        Assert.Null(other);
        Assert.Equal(2, page.TotalCount);
        Assert.Equal(2, page.Items.Count);
        Assert.Contains(page.Items, x => x.Id == "el-a");
        Assert.Contains(page.Items, x => x.Id == "el-star");
        Assert.DoesNotContain(page.Items, x => x.Id == "el-b");
    }

    [Fact(DisplayName = "DeleteManyAsync removes only owned rows and leaves * rows")]
    public async Task DeleteManyAsync_RemovesOnlyOwnedRows_AndLeavesAgnosticRows()
    {
        // Arrange
        var backing = new MemoryStore<WorkflowExecutionLogRecord>();
        SeedMixedTenants(backing);
        var tenantA = CreateStore("tenant-a", backing);
        var tenantB = CreateStore("tenant-b", backing);

        // Act
        var deleted = await tenantA.DeleteManyAsync(new WorkflowExecutionLogRecordFilter());
        var remainingForB = await tenantB.FindManyAsync(new WorkflowExecutionLogRecordFilter(), PageArgs.All);
        var remainingForA = await tenantA.FindManyAsync(new WorkflowExecutionLogRecordFilter(), PageArgs.All);
        var remainingStar = backing.FindById("el-star");

        // Assert
        Assert.Equal(1, deleted);
        Assert.Equal("el-star", Assert.Single(remainingForA.Items).Id);
        Assert.NotNull(remainingStar);
        Assert.Equal(Tenant.AgnosticTenantId, remainingStar.TenantId);
        Assert.Equal(2, remainingForB.TotalCount);
        Assert.Contains(remainingForB.Items, x => x.Id == "el-b");
        Assert.Contains(remainingForB.Items, x => x.Id == "el-star");
        Assert.DoesNotContain(remainingForB.Items, x => x.Id == "el-a");
        Assert.Null(backing.FindById("el-a"));
    }

    [Fact(DisplayName = "SaveAsync rejects a record whose TenantId belongs to another tenant")]
    public async Task SaveAsync_WhenTenantIdBelongsToAnotherTenant_ThrowsAndWritesNothing()
    {
        // Arrange
        var backing = new MemoryStore<WorkflowExecutionLogRecord>();
        var store = CreateStore("tenant-a", backing);
        var record = Record("el-foreign", "tenant-b");

        // Act
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => store.SaveAsync(record));

        // Assert
        Assert.Equal("The record belongs to a different tenant.", ex.Message);
        Assert.Null(backing.FindById("el-foreign"));
    }

    [Fact(DisplayName = "SaveManyAsync treats a repeated new Id as an update and keeps the first TenantId")]
    public async Task SaveManyAsync_WhenRepeatedNewId_UpdatesPayloadAndKeepsFirstTenantId()
    {
        // Arrange
        var backing = new MemoryStore<WorkflowExecutionLogRecord>();
        backing.Save(Record("el-new", tenantId: null, eventName: "Queued"), x => x.Id);
        var store = CreateStore(Tenant.DefaultTenantId, backing);
        var first = Record("el-new", tenantId: null, eventName: "Started");
        var second = Record("el-new", tenantId: null, eventName: "Completed");

        // Act
        await store.SaveManyAsync([first, second]);
        var stored = backing.FindById("el-new");

        // Assert
        Assert.NotNull(stored);
        Assert.Equal("Completed", stored.EventName);
        Assert.Null(stored.TenantId);
        Assert.Null(first.TenantId);
    }

    [Fact(DisplayName = "SaveManyAsync treats a repeated Id that did not exist before the batch as an update")]
    public async Task SaveManyAsync_WhenRepeatedIdDidNotExistBeforeBatch_UpdatesPayloadAndKeepsFirstTenantId()
    {
        var backing = new MemoryStore<WorkflowExecutionLogRecord>();
        var store = CreateStore("tenant-a", backing);
        var first = Record("el-new", tenantId: null, eventName: "Started");
        var second = Record("el-new", tenantId: null, eventName: "Completed");

        await store.SaveManyAsync([first, second]);
        var stored = backing.FindById("el-new");

        Assert.NotNull(stored);
        Assert.Equal("Completed", stored.EventName);
        Assert.Equal("tenant-a", stored.TenantId);
        Assert.Equal("tenant-a", first.TenantId);
    }

    [Fact(DisplayName = "SaveManyAsync rejects a repeated new Id whose second TenantId belongs to another tenant")]
    public async Task SaveManyAsync_WhenRepeatedNewIdHasForeignTenantId_ThrowsAndWritesNothing()
    {
        // Arrange
        var backing = new MemoryStore<WorkflowExecutionLogRecord>();
        var store = CreateStore("tenant-a", backing);
        var first = Record("el-new", tenantId: null, eventName: "Started");
        var second = Record("el-new", "tenant-b", eventName: "Stolen");

        // Act
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => store.SaveManyAsync([first, second]));

        // Assert
        Assert.Equal("The record belongs to a different tenant.", ex.Message);
        Assert.Null(backing.FindById("el-new"));
    }

    [Fact(DisplayName = "SaveAsync refuses to overwrite another tenant's row by Id")]
    public async Task SaveAsync_WhenOtherTenantOwnsId_ThrowsAndLeavesExisting()
    {
        // Arrange
        var backing = new MemoryStore<WorkflowExecutionLogRecord>();
        var tenantA = new MemoryWorkflowExecutionLogStore(backing, new TestTenantAccessor("tenant-a"));
        var tenantB = new MemoryWorkflowExecutionLogStore(backing, new TestTenantAccessor("tenant-b"));
        await tenantA.SaveAsync(Record("shared", "tenant-a", eventName: "Started"));

        // Act
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            tenantB.SaveAsync(Record("shared", "tenant-b", eventName: "Stolen")));
        var remaining = await tenantA.FindAsync(new WorkflowExecutionLogRecordFilter { Id = "shared" });

        // Assert
        Assert.Contains("shared", ex.Message);
        Assert.NotNull(remaining);
        Assert.Equal("tenant-a", remaining.TenantId);
        Assert.Equal("Started", remaining.EventName);
    }

    [Fact(DisplayName = "SaveManyAsync refuses a cross-tenant Id and writes nothing from that batch")]
    public async Task SaveManyAsync_WhenOtherTenantOwnsId_ThrowsAndWritesNothing()
    {
        // Arrange
        var backing = new MemoryStore<WorkflowExecutionLogRecord>();
        var tenantA = new MemoryWorkflowExecutionLogStore(backing, new TestTenantAccessor("tenant-a"));
        var tenantB = new MemoryWorkflowExecutionLogStore(backing, new TestTenantAccessor("tenant-b"));
        await tenantA.SaveAsync(Record("shared", "tenant-a", eventName: "Started"));

        // Act
        await Assert.ThrowsAsync<InvalidOperationException>(() => tenantB.SaveManyAsync(
        [
            Record("from-b", "tenant-b", eventName: "ShouldNotLand"),
            Record("shared", "tenant-b", eventName: "Stolen")
        ]));

        // Assert
        Assert.Null(await tenantB.FindAsync(new WorkflowExecutionLogRecordFilter { Id = "from-b" }));
        var remaining = await tenantA.FindAsync(new WorkflowExecutionLogRecordFilter { Id = "shared" });
        Assert.NotNull(remaining);
        Assert.Equal("Started", remaining.EventName);
        Assert.Equal("tenant-a", remaining.TenantId);
    }

    [Fact(DisplayName = "SaveAsync still upserts a visible same-tenant row and keeps TenantId")]
    public async Task SaveAsync_WhenSameTenantOwnsId_UpsertsAndKeepsTenantId()
    {
        // Arrange
        var store = CreateStore("tenant-a");
        await store.SaveAsync(Record("el-a", "tenant-a", eventName: "Started"));

        // Act
        await store.SaveAsync(Record("el-a", "tenant-a", eventName: "Completed"));
        var found = await store.FindAsync(new WorkflowExecutionLogRecordFilter { Id = "el-a" });

        // Assert
        Assert.NotNull(found);
        Assert.Equal("Completed", found.EventName);
        Assert.Equal("tenant-a", found.TenantId);
    }

    [Fact(DisplayName = "SaveAsync stamps the ambient tenant when TenantId is unset and keeps an explicit TenantId")]
    public async Task SaveAsync_StampsAmbientTenant_AndKeepsExplicitTenantId()
    {
        // Arrange
        var store = CreateStore("tenant-a");
        var unset = Record("el-new", tenantId: null);
        var explicitTenant = Record("el-a", "tenant-a");

        // Act
        await store.SaveAsync(unset);
        await store.SaveAsync(explicitTenant);

        // Assert
        Assert.Equal("tenant-a", unset.TenantId);
        Assert.Equal("tenant-a", (await store.FindAsync(new WorkflowExecutionLogRecordFilter { Id = "el-new" }))!.TenantId);
        Assert.Equal("tenant-a", explicitTenant.TenantId);
    }

    [Fact(DisplayName = "SaveAsync rejects an explicit * TenantId from a named tenant")]
    public async Task SaveAsync_WhenNamedTenantWritesAgnosticTenantId_ThrowsAndWritesNothing()
    {
        // Arrange
        var backing = new MemoryStore<WorkflowExecutionLogRecord>();
        var store = CreateStore("tenant-a", backing);
        var record = Record("el-star", Tenant.AgnosticTenantId);

        // Act
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => store.SaveAsync(record));

        // Assert
        Assert.Equal("The record belongs to a different tenant.", ex.Message);
        Assert.Null(backing.FindById("el-star"));
    }

    [Fact(DisplayName = "Named tenant cannot replace a * row")]
    public async Task SaveAsync_WhenAgnosticRowExists_NamedTenantThrowsAndLeavesExisting()
    {
        // Arrange
        var backing = new MemoryStore<WorkflowExecutionLogRecord>();
        var agnostic = new MemoryWorkflowExecutionLogStore(backing, new TestTenantAccessor(Tenant.AgnosticTenantId));
        var tenantB = new MemoryWorkflowExecutionLogStore(backing, new TestTenantAccessor("tenant-b"));
        await agnostic.SaveAsync(Record("shared", Tenant.AgnosticTenantId, eventName: "Star"));

        // Act
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            tenantB.SaveAsync(Record("shared", "tenant-b", eventName: "Stolen")));
        var remaining = await agnostic.FindAsync(new WorkflowExecutionLogRecordFilter { Id = "shared" });

        // Assert
        Assert.Contains("shared", ex.Message);
        Assert.NotNull(remaining);
        Assert.Equal(Tenant.AgnosticTenantId, remaining.TenantId);
        Assert.Equal("Star", remaining.EventName);
    }

    [Fact(DisplayName = "Null TenantId rows stay visible under the default tenant and hidden from a named tenant")]
    public async Task NullTenantId_VisibleToDefaultTenant_HiddenFromNamedTenant()
    {
        // Arrange
        var forDefault = StoreWithPreassignedRows(Tenant.DefaultTenantId);
        var forNamed = StoreWithPreassignedRows("tenant-a");

        // Act
        var defaultPage = await forDefault.FindManyAsync(new WorkflowExecutionLogRecordFilter(), PageArgs.All);
        var namedPage = await forNamed.FindManyAsync(new WorkflowExecutionLogRecordFilter(), PageArgs.All);
        var namedNull = await forNamed.FindAsync(new WorkflowExecutionLogRecordFilter { Id = "el-null" });

        // Assert
        Assert.Equal("el-null", Assert.Single(defaultPage.Items).Id);
        Assert.Equal("el-a", Assert.Single(namedPage.Items).Id);
        Assert.Null(namedNull);
    }

    [Fact(DisplayName = "FindManyAsync applies paging and order after tenant admission")]
    public async Task FindManyAsync_AppliesPagingAfterTenantFilter()
    {
        // Arrange
        var backing = new MemoryStore<WorkflowExecutionLogRecord>();
        var timestamp = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        backing.Save(Record("el-b", "tenant-b", timestamp: timestamp, sequence: 0), x => x.Id);
        var store = CreateStore("tenant-a", backing);
        await store.SaveAsync(Record("el-a2", "tenant-a", timestamp: timestamp, sequence: 2));
        backing.Save(Record("el-star", Tenant.AgnosticTenantId, timestamp: timestamp, sequence: 1), x => x.Id);
        await store.SaveAsync(Record("el-a1", "tenant-a", timestamp: timestamp, sequence: 0));
        var order = new WorkflowExecutionLogRecordOrder<long>(x => x.Sequence, OrderDirection.Ascending);

        // Act
        var firstPage = await store.FindManyAsync(new WorkflowExecutionLogRecordFilter(), PageArgs.FromRange(0, 2), order);
        var all = await store.FindManyAsync(new WorkflowExecutionLogRecordFilter(), PageArgs.All, order);

        // Assert
        Assert.Equal(3, firstPage.TotalCount);
        Assert.Equal(["el-a1", "el-star"], firstPage.Items.Select(x => x.Id).ToArray());
        Assert.Equal(["el-a1", "el-star", "el-a2"], all.Items.Select(x => x.Id).ToArray());
        Assert.DoesNotContain(all.Items, x => x.Id == "el-b");
    }

    [Fact(DisplayName = "With no accessor, single-tenant behaviour is unchanged")]
    public async Task NoAccessor_LeavesSingleTenantBehaviourUnchanged()
    {
        // Arrange
        var store = new MemoryWorkflowExecutionLogStore(new MemoryStore<WorkflowExecutionLogRecord>());
        await store.SaveAsync(Record("el-1", tenantId: null, eventName: "Started"));
        await store.AddAsync(Record("el-2", tenantId: null, eventName: "Queued"));

        // Act
        await store.SaveAsync(Record("el-1", tenantId: null, eventName: "Completed"));
        var page = await store.FindManyAsync(new WorkflowExecutionLogRecordFilter(), PageArgs.All);
        var deleted = await store.DeleteManyAsync(new WorkflowExecutionLogRecordFilter { Id = "el-2" });
        var remaining = await store.FindAsync(new WorkflowExecutionLogRecordFilter { Id = "el-1" });

        // Assert
        Assert.Equal(2, page.TotalCount);
        Assert.Equal(1, deleted);
        Assert.NotNull(remaining);
        Assert.Equal("Completed", remaining.EventName);
        Assert.Null(remaining.TenantId);
        Assert.All(page.Items, record => Assert.Null(record.TenantId));
    }

    [Fact(DisplayName = "With no accessor, a named TenantId stays findable, countable and deletable")]
    public async Task NoAccessor_NamedTenantId_RemainsVisible()
    {
        // Arrange
        var store = new MemoryWorkflowExecutionLogStore(new MemoryStore<WorkflowExecutionLogRecord>());
        await store.SaveAsync(Record("el-named", "tenant-a"));

        // Act
        var found = await store.FindAsync(new WorkflowExecutionLogRecordFilter { Id = "el-named" });
        var page = await store.FindManyAsync(new WorkflowExecutionLogRecordFilter(), PageArgs.All);
        var deleted = await store.DeleteManyAsync(new WorkflowExecutionLogRecordFilter { Id = "el-named" });

        // Assert
        Assert.NotNull(found);
        Assert.Equal("tenant-a", found.TenantId);
        Assert.Equal(1, page.TotalCount);
        Assert.Equal(1, deleted);
        Assert.Null(await store.FindAsync(new WorkflowExecutionLogRecordFilter { Id = "el-named" }));
    }

    private static MemoryWorkflowExecutionLogStore CreateStore(string tenantId, MemoryStore<WorkflowExecutionLogRecord>? backing = null) =>
        new(backing ?? new MemoryStore<WorkflowExecutionLogRecord>(), new TestTenantAccessor(tenantId));

    private static MemoryWorkflowExecutionLogStore StoreWithPreassignedRows(string ambientTenantId)
    {
        var backing = new MemoryStore<WorkflowExecutionLogRecord>();
        backing.Save(Record("el-null", tenantId: null), x => x.Id);
        backing.Save(Record("el-a", "tenant-a"), x => x.Id);
        return CreateStore(ambientTenantId, backing);
    }

    private static void SeedMixedTenants(MemoryStore<WorkflowExecutionLogRecord> backing)
    {
        backing.Save(Record("el-a", "tenant-a"), x => x.Id);
        backing.Save(Record("el-b", "tenant-b"), x => x.Id);
        backing.Save(Record("el-star", Tenant.AgnosticTenantId), x => x.Id);
    }

    private static WorkflowExecutionLogRecord Record(
        string id,
        string? tenantId = null,
        string? eventName = null,
        DateTimeOffset? timestamp = null,
        long sequence = 0) =>
        new()
        {
            Id = id,
            TenantId = tenantId,
            WorkflowDefinitionId = "workflow-1",
            WorkflowDefinitionVersionId = "v1",
            WorkflowInstanceId = "instance-1",
            WorkflowVersion = 1,
            ActivityInstanceId = $"ai-{id}",
            ActivityId = id,
            ActivityType = "Elsa.WriteLine",
            ActivityTypeVersion = 1,
            ActivityNodeId = $"node-{id}",
            Timestamp = timestamp ?? new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero),
            Sequence = sequence,
            EventName = eventName ?? "Started"
        };
}
