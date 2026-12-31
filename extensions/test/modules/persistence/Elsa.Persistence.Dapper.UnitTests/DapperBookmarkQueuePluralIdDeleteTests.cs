using Dapper;
using Elsa.Common.Multitenancy;
using Elsa.Persistence.Dapper.Modules.Runtime.Records;
using Elsa.Persistence.Dapper.Modules.Runtime.Stores;
using Elsa.Persistence.Dapper.Services;
using Elsa.Workflows;
using Elsa.Workflows.Runtime.Entities;
using Elsa.Workflows.Runtime.Filters;
using Microsoft.Data.Sqlite;
using NSubstitute;

namespace Elsa.Persistence.Dapper.UnitTests;

/// <summary>
/// Regression tests for deleting bookmark queue and dead-letter items by
/// <c>WorkflowInstanceIds</c> (see #9445): the Dapper stores must translate the plural filter
/// into a membership predicate, tenant-scoped, with an empty collection matching nothing.
/// </summary>
public sealed class DapperBookmarkQueuePluralIdDeleteTests : IDisposable
{
    private readonly string _databasePath = Path.Combine(Path.GetTempPath(), $"elsa-dapper-queue-delete-{Guid.NewGuid():N}.db");

    [Fact(DisplayName = "Queue store deletes by WorkflowInstanceIds within the ambient tenant")]
    public async Task QueueStore_DeleteAsync_ByWorkflowInstanceIds_DeletesOnlyTenantScopedMatches()
    {
        var (queueStore, _, tenantAccessor) = CreateStores();
        using (tenantAccessor.PushContext(new Tenant { Id = "t1" }))
        {
            await queueStore.AddAsync(QueueItem("queue-1", "inst-1"));
            await queueStore.AddAsync(QueueItem("queue-2", "inst-2"));
        }

        using (tenantAccessor.PushContext(new Tenant { Id = "t2" }))
        {
            await queueStore.AddAsync(QueueItem("queue-3", "inst-1"));
        }

        long deleted;
        using (tenantAccessor.PushContext(new Tenant { Id = "t1" }))
        {
            deleted = await queueStore.DeleteAsync(new BookmarkQueueFilter { WorkflowInstanceIds = ["inst-1"] });
        }

        Assert.Equal(1, deleted);
        using (tenantAccessor.PushContext(new Tenant { Id = "t1" }))
        {
            var remaining = await queueStore.FindManyAsync(new BookmarkQueueFilter { TenantAgnostic = true });
            Assert.Equal(["queue-2", "queue-3"], remaining.Select(x => x.Id).Order());
        }
    }

    [Fact(DisplayName = "Queue store with an empty WorkflowInstanceIds collection matches nothing")]
    public async Task QueueStore_DeleteAsync_EmptyWorkflowInstanceIds_DeletesNothing()
    {
        var (queueStore, _, tenantAccessor) = CreateStores();
        using (tenantAccessor.PushContext(new Tenant { Id = "t1" }))
        {
            await queueStore.AddAsync(QueueItem("queue-1", "inst-1"));

            var deleted = await queueStore.DeleteAsync(new BookmarkQueueFilter { WorkflowInstanceIds = [] });

            Assert.Equal(0, deleted);
            var remaining = await queueStore.FindManyAsync(new BookmarkQueueFilter { TenantAgnostic = true });
            Assert.Equal(["queue-1"], remaining.Select(x => x.Id));
        }
    }

    [Fact(DisplayName = "Queue store deletes an instance set larger than one command's parameter budget")]
    public async Task QueueStore_DeleteAsync_VeryLargeWorkflowInstanceIds_DeletesEveryBatch()
    {
        var (queueStore, _, tenantAccessor) = CreateStores();
        const int count = 1003; // exceeds MaxIdsPerDelete, so the delete spans more than one command
        using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = _databasePath, Pooling = false }.ToString()))
        {
            connection.Open();
            for (var i = 0; i < count; i++)
                connection.Execute(
                    "insert into BookmarkQueueItems (Id, TenantId, WorkflowInstanceId, CreatedAt) values (@id, 't1', @instance, '2026-01-02T00:00:00+00:00')",
                    new { id = $"queue-{i}", instance = $"inst-{i}" });
            connection.Execute(
                "insert into BookmarkQueueItems (Id, TenantId, WorkflowInstanceId, CreatedAt) values ('queue-keep', 't1', 'inst-keep', '2026-01-02T00:00:00+00:00')");
        }

        using (tenantAccessor.PushContext(new Tenant { Id = "t1" }))
        {
            var workflowInstanceIds = Enumerable.Range(0, count).Select(i => $"inst-{i}").ToList();

            var deleted = await queueStore.DeleteAsync(new BookmarkQueueFilter { WorkflowInstanceIds = workflowInstanceIds });

            Assert.Equal(count, deleted);
            var remaining = await queueStore.FindManyAsync(new BookmarkQueueFilter { TenantAgnostic = true });
            Assert.Equal(["queue-keep"], remaining.Select(x => x.Id));
        }
    }

    [Fact(DisplayName = "Dead-letter store deletes an instance set larger than one command's parameter budget")]
    public async Task DeadLetterStore_DeleteAsync_VeryLargeWorkflowInstanceIds_DeletesEveryBatch()
    {
        var (_, deadLetterStore, tenantAccessor) = CreateStores();
        const int count = 1003; // exceeds MaxIdsPerDelete, so the delete spans more than one command
        using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = _databasePath, Pooling = false }.ToString()))
        {
            connection.Open();
            for (var i = 0; i < count; i++)
                connection.Execute(
                    "insert into BookmarkQueueDeadLetterItems (Id, TenantId, WorkflowInstanceId, OriginalQueueItemId, DeadLetteredAt, Reason, CanReplay, CreatedAt) values (@id, 't1', @instance, @id, '2026-01-02T00:00:00+00:00', 'Expired', 0, '2026-01-02T00:00:00+00:00')",
                    new { id = $"dead-{i}", instance = $"inst-{i}" });
            connection.Execute(
                "insert into BookmarkQueueDeadLetterItems (Id, TenantId, WorkflowInstanceId, OriginalQueueItemId, DeadLetteredAt, Reason, CanReplay, CreatedAt) values ('dead-keep', 't1', 'inst-keep', 'dead-keep', '2026-01-02T00:00:00+00:00', 'Expired', 0, '2026-01-02T00:00:00+00:00')");
        }

        using (tenantAccessor.PushContext(new Tenant { Id = "t1" }))
        {
            var workflowInstanceIds = Enumerable.Range(0, count).Select(i => $"inst-{i}").ToList();

            var deleted = await deadLetterStore.DeleteAsync(new BookmarkQueueDeadLetterFilter { WorkflowInstanceIds = workflowInstanceIds });

            Assert.Equal(count, deleted);
            var remaining = await deadLetterStore.FindManyAsync(new BookmarkQueueDeadLetterFilter { TenantAgnostic = true });
            Assert.Equal(["dead-keep"], remaining.Select(x => x.Id));
        }
    }

    [Fact(DisplayName = "Dead-letter store deletes by WorkflowInstanceIds within the ambient tenant")]
    public async Task DeadLetterStore_DeleteAsync_ByWorkflowInstanceIds_DeletesOnlyTenantScopedMatches()
    {
        var (_, deadLetterStore, tenantAccessor) = CreateStores();
        using (tenantAccessor.PushContext(new Tenant { Id = "t1" }))
        {
            await deadLetterStore.AddAsync(DeadLetter("dead-1", "inst-1"));
            await deadLetterStore.AddAsync(DeadLetter("dead-2", "inst-2"));
        }

        using (tenantAccessor.PushContext(new Tenant { Id = "t2" }))
        {
            await deadLetterStore.AddAsync(DeadLetter("dead-3", "inst-1"));
        }

        long deleted;
        using (tenantAccessor.PushContext(new Tenant { Id = "t1" }))
        {
            deleted = await deadLetterStore.DeleteAsync(new BookmarkQueueDeadLetterFilter { WorkflowInstanceIds = ["inst-1"] });
        }

        Assert.Equal(1, deleted);
        using (tenantAccessor.PushContext(new Tenant { Id = "t1" }))
        {
            var remaining = await deadLetterStore.FindManyAsync(new BookmarkQueueDeadLetterFilter { TenantAgnostic = true });
            Assert.Equal(["dead-2", "dead-3"], remaining.Select(x => x.Id).Order());
        }
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();

        if (File.Exists(_databasePath))
            File.Delete(_databasePath);
    }

    private (DapperBookmarkQueueStore QueueStore, DapperBookmarkQueueDeadLetterStore DeadLetterStore, RoleTestTenantAccessor TenantAccessor) CreateStores()
    {
        var connectionString = new SqliteConnectionStringBuilder { DataSource = _databasePath, Pooling = false }.ToString();

        using (var connection = new SqliteConnection(connectionString))
        {
            connection.Open();
            connection.Execute("""
                              create table BookmarkQueueItems (
                                  Id text not null primary key,
                                  TenantId text null,
                                  CorrelationId text null,
                                  WorkflowInstanceId text null,
                                  BookmarkId text null,
                                  StimulusHash text null,
                                  ActivityInstanceId text null,
                                  ActivityTypeName text null,
                                  SerializedOptions text null,
                                  CreatedAt text not null,
                                  DeliveryAttempts int null,
                                  LastAttemptedAt text null,
                                  LastErrorType text null,
                                  LastErrorMessage text null
                              );
                              create table BookmarkQueueDeadLetterItems (
                                  Id text not null primary key,
                                  TenantId text null,
                                  CorrelationId text null,
                                  WorkflowInstanceId text null,
                                  BookmarkId text null,
                                  StimulusHash text null,
                                  ActivityInstanceId text null,
                                  ActivityTypeName text null,
                                  SerializedOptions text null,
                                  CreatedAt text not null,
                                  DeliveryAttempts int null,
                                  LastAttemptedAt text null,
                                  LastErrorType text null,
                                  LastErrorMessage text null,
                                  OriginalQueueItemId text not null,
                                  DeadLetteredAt text not null,
                                  Reason text null,
                                  CanReplay int not null,
                                  ReplayedAt text null,
                                  ReplayedQueueItemId text null
                              );
                              """);
        }

        var tenantAccessor = new RoleTestTenantAccessor();
        var queueStore = new DapperBookmarkQueueStore(
            new Store<BookmarkQueueItemRecord>(new SqliteDbConnectionProvider(connectionString), tenantAccessor, "BookmarkQueueItems"),
            Substitute.For<IPayloadSerializer>());
        var deadLetterStore = new DapperBookmarkQueueDeadLetterStore(
            new Store<BookmarkQueueDeadLetterRecord>(new SqliteDbConnectionProvider(connectionString), tenantAccessor, "BookmarkQueueDeadLetterItems"),
            Substitute.For<IPayloadSerializer>());
        return (queueStore, deadLetterStore, tenantAccessor);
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
        OriginalCreatedAt = DateTimeOffset.UtcNow,
        DeadLetteredAt = DateTimeOffset.UtcNow
    };
}
