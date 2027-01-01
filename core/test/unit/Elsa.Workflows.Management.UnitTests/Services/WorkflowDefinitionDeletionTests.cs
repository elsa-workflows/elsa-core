using Elsa.Common.Multitenancy;
using Elsa.Common.Services;
using Elsa.Mediator;
using Elsa.Mediator.Contracts;
using Elsa.Testing.Shared.Multitenancy;
using Elsa.Workflows.Management.Entities;
using Elsa.Workflows.Management.Exceptions;
using Elsa.Workflows.Management.Filters;
using Elsa.Workflows.Management.Models;
using Elsa.Workflows.Management.Notifications;
using Elsa.Workflows.Management.Services;
using Elsa.Workflows.Management.Stores;
using NSubstitute;

namespace Elsa.Workflows.Management.UnitTests.Services;

public class WorkflowDefinitionDeletionTests
{
    [Fact]
    public void DeletingAnOwnedVersionDoesNotPromoteASharedVersionOfTheSameDefinition()
    {
        var owned = Definition();
        var shared = owned.ShallowClone();
        shared.Id = "shared-version";
        shared.TenantId = "*";
        shared.IsLatest = false;

        var plan = new WorkflowDefinitionDeletionPlan([owned], [owned, shared]);

        Assert.True(plan.Matches([owned, shared]));
        Assert.Equal(owned.Id, Assert.Single(plan.Deleted).Id);
        Assert.Empty(plan.Promoted);
    }

    [Fact]
    public async Task ChangedVersionSetStopsDeletionBeforeDependentCleanup()
    {
        var definition = Definition();
        var plan = new WorkflowDefinitionDeletionPlan([definition], [definition]);
        var current = definition.ShallowClone();
        current.IsReadonly = true;
        var store = Substitute.For<IWorkflowDefinitionStore>();
        store.FindManyAsync(Arg.Any<WorkflowDefinitionFilter>(), Arg.Any<CancellationToken>()).Returns(Task.FromResult<IEnumerable<WorkflowDefinition>>([current]));
        var notifications = Substitute.For<INotificationSender>();
        var manager = new WorkflowDefinitionManager(store, notifications, Substitute.For<IWorkflowDefinitionPublisher>());

        await Assert.ThrowsAsync<WorkflowDefinitionEditConflictException>(() => manager.DeleteAuthorizedAsync(plan));

        await notifications.DidNotReceive().SendAsync(Arg.Any<INotification>(), Arg.Any<CancellationToken>());
        await notifications.DidNotReceive().SendAsync(Arg.Any<INotification>(), Arg.Any<IEventPublishingStrategy>(), Arg.Any<CancellationToken>());
        await store.DidNotReceive().TryDeleteAsync(plan, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task CleanupFailureLeavesDefinitionsAvailableForAnOrdinaryRetry()
    {
        var definition = Definition();
        var plan = new WorkflowDefinitionDeletionPlan([definition], [definition]);
        var store = Substitute.For<IWorkflowDefinitionStore>();
        store.FindManyAsync(Arg.Any<WorkflowDefinitionFilter>(), Arg.Any<CancellationToken>()).Returns(Task.FromResult<IEnumerable<WorkflowDefinition>>([definition]));
        store.SupportsDeletion(plan).Returns(true);
        store.TryDeleteAsync(plan, Arg.Any<CancellationToken>()).Returns(Task.FromResult(true));
        var notifications = Substitute.For<INotificationSender>();
        notifications.SendAsync(Arg.Any<WorkflowDefinitionVersionsDeleting>(), NotificationStrategy.Sequential, Arg.Any<CancellationToken>())
            .Returns(Task.FromException(new InvalidOperationException("Cleanup failed.")), Task.CompletedTask);
        var manager = new WorkflowDefinitionManager(store, notifications, Substitute.For<IWorkflowDefinitionPublisher>());

        await Assert.ThrowsAsync<InvalidOperationException>(() => manager.DeleteAuthorizedAsync(plan));
        await store.DidNotReceive().TryDeleteAsync(plan, Arg.Any<CancellationToken>());

        Assert.Equal(1L, await manager.DeleteAuthorizedAsync(plan));
        await store.Received(1).TryDeleteAsync(plan, Arg.Any<CancellationToken>());
        await notifications.Received(1).SendAsync(Arg.Is<WorkflowDefinitionVersionsDeleted>(message => message.Ids.SequenceEqual(new[] { "version" })), Arg.Any<CancellationToken>());
    }

    [Fact(DisplayName = "Deleting a tenant override leaves the shared * version intact when EnsureLastVersionIsLatestAsync runs")]
    public async Task DeletingTenantOverrideLeavesSharedLatestIntact()
    {
        var backing = new MemoryStore<WorkflowDefinition>();
        var host = new MemoryWorkflowDefinitionStore(backing, new TestTenantAccessor(Tenant.AgnosticTenantId));
        var tenantA = new MemoryWorkflowDefinitionStore(backing, new TestTenantAccessor("tenant-a"));
        await host.SaveAsync(new WorkflowDefinition { Id = "shared-v1", DefinitionId = "workflow", TenantId = Tenant.AgnosticTenantId, Version = 1, IsLatest = true, IsPublished = true });
        var overrideV2 = new WorkflowDefinition { Id = "tenant-a-v2", DefinitionId = "workflow", TenantId = "tenant-a", Version = 2, IsLatest = true };
        await tenantA.SaveAsync(overrideV2);

        var manager = new WorkflowDefinitionManager(tenantA, Substitute.For<INotificationSender>(), Substitute.For<IWorkflowDefinitionPublisher>());
        var deleted = await manager.DeleteVersionAsync(overrideV2, CancellationToken.None);

        Assert.True(deleted);
        Assert.Null(backing.FindById("tenant-a-v2"));
        var shared = backing.FindById("shared-v1");
        Assert.NotNull(shared);
        Assert.Equal(Tenant.AgnosticTenantId, shared.TenantId);
        Assert.True(shared.IsLatest);
    }

    [Fact(DisplayName = "Deleting a tenant override leaves a shared non-latest survivor untouched when EnsureLastVersionIsLatestAsync runs")]
    public async Task DeletingTenantOverrideLeavesSharedNonLatestSurvivorUntouched()
    {
        var backing = new MemoryStore<WorkflowDefinition>();
        var host = new MemoryWorkflowDefinitionStore(backing, new TestTenantAccessor(Tenant.AgnosticTenantId));
        var tenantA = new MemoryWorkflowDefinitionStore(backing, new TestTenantAccessor("tenant-a"));
        await host.SaveAsync(new WorkflowDefinition { Id = "shared-v1", DefinitionId = "workflow", TenantId = Tenant.AgnosticTenantId, Version = 1, IsLatest = false, IsPublished = true });
        var overrideV2 = new WorkflowDefinition { Id = "tenant-a-v2", DefinitionId = "workflow", TenantId = "tenant-a", Version = 2, IsLatest = true };
        await tenantA.SaveAsync(overrideV2);

        var notifications = Substitute.For<INotificationSender>();
        var manager = new WorkflowDefinitionManager(tenantA, notifications, Substitute.For<IWorkflowDefinitionPublisher>());
        var deleted = await manager.DeleteVersionAsync(overrideV2, CancellationToken.None);

        Assert.True(deleted);
        Assert.Null(backing.FindById("tenant-a-v2"));
        var shared = backing.FindById("shared-v1");
        Assert.NotNull(shared);
        Assert.Equal(Tenant.AgnosticTenantId, shared.TenantId);
        Assert.False(shared.IsLatest);
        await notifications.Received(1).SendAsync(Arg.Is<WorkflowDefinitionVersionDeleted>(n => n.WorkflowDefinition.Id == "tenant-a-v2"), Arg.Any<CancellationToken>());
    }

    private static WorkflowDefinition Definition() => new() { Id = "version", DefinitionId = "workflow", Version = 1, IsLatest = true };
}
