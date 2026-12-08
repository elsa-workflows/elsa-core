using System.Text.Json;
using Elsa.Common;
using Elsa.Common.Models;
using Elsa.Common.Multitenancy;
using Elsa.Common.Services;
using Elsa.Mediator.Contracts;
using Elsa.Workflows;
using Elsa.Workflows.Activities;
using Elsa.Workflows.Management;
using Elsa.Workflows.Management.Entities;
using Elsa.Workflows.Management.Exceptions;
using Elsa.Workflows.Management.Filters;
using Elsa.Workflows.Management.Models;
using Elsa.Workflows.Management.Notifications;
using Elsa.Workflows.Management.Options;
using Elsa.Workflows.Management.Services;
using Elsa.Workflows.Management.Stores;
using Elsa.Workflows.Models;
using NSubstitute;

namespace Elsa.Workflows.Management.UnitTests.Services;

/// <summary>
/// Publishing one tenant's definition must not clear the published flags of another tenant's versions
/// of the same definition id. The ambient view includes shared "*" versions.
/// </summary>
public class WorkflowDefinitionPublisherTenantTests
{
    private const string DefinitionId = "definition";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PublishingATenantDefinitionLeavesTheSharedDefinitionPublished(bool compareAndSwap)
    {
        var accessor = new DefaultTenantAccessor();
        var store = new MemoryWorkflowDefinitionStore(new MemoryStore<WorkflowDefinition>(), accessor);
        var shared = Version("shared-v1", Tenant.AgnosticTenantId, version: 1, published: true, latest: true);
        var ownPublished = Version("own-v1", "tenant-a", version: 1, published: true, latest: false);
        var ownDraft = Version("own-v2", "tenant-a", version: 2, published: false, latest: true);
        await store.SaveManyAsync([shared, ownPublished, ownDraft]);
        var retracted = new List<string>();
        var publisher = CreatePublisher(store, accessor, retracted);

        using (accessor.PushContext(TenantOf("tenant-a")))
        {
            var result = await PublishAsync(publisher, store, ownDraft, compareAndSwap);
            Assert.True(result.Succeeded);
        }

        var savedShared = await ReloadAsync(store, "shared-v1");
        var savedOwnPublished = await ReloadAsync(store, "own-v1");
        var savedOwnDraft = await ReloadAsync(store, "own-v2");
        Assert.True(savedShared.IsPublished);
        Assert.True(savedShared.IsLatest);
        Assert.False(savedOwnPublished.IsPublished);
        Assert.False(savedOwnPublished.IsLatest);
        Assert.True(savedOwnDraft.IsPublished);
        Assert.True(savedOwnDraft.IsLatest);
        Assert.Equal(["own-v1"], retracted);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PublishingASharedDefinitionLeavesTenantVersionsPublished(bool compareAndSwap)
    {
        var accessor = new DefaultTenantAccessor();
        var store = new MemoryWorkflowDefinitionStore(new MemoryStore<WorkflowDefinition>(), accessor);
        var sharedPublished = Version("shared-v1", Tenant.AgnosticTenantId, version: 1, published: true, latest: false);
        var sharedDraft = Version("shared-v2", Tenant.AgnosticTenantId, version: 2, published: false, latest: true);
        var own = Version("own-v1", "tenant-a", version: 1, published: true, latest: true);
        await store.SaveManyAsync([sharedPublished, sharedDraft, own]);
        var retracted = new List<string>();
        var publisher = CreatePublisher(store, accessor, retracted);

        using (accessor.PushContext(TenantOf("tenant-a")))
        using (SharedTenantWriteScope.Enter<WorkflowDefinition>())
        {
            var result = await PublishAsync(publisher, store, sharedDraft, compareAndSwap);
            Assert.True(result.Succeeded);
        }

        var savedSharedPublished = await ReloadAsync(store, "shared-v1");
        var savedSharedDraft = await ReloadAsync(store, "shared-v2");
        var savedOwn = await ReloadAsync(store, "own-v1");
        Assert.False(savedSharedPublished.IsPublished);
        Assert.False(savedSharedPublished.IsLatest);
        Assert.True(savedSharedDraft.IsPublished);
        Assert.True(savedSharedDraft.IsLatest);
        Assert.True(savedOwn.IsPublished);
        Assert.True(savedOwn.IsLatest);
        Assert.Equal(["shared-v1"], retracted);
    }

    [Fact]
    public async Task PublishByIdSelectsTheTenantsLatestAndLeavesTheSharedDefinitionPublished()
    {
        var accessor = new DefaultTenantAccessor();
        var store = new MemoryWorkflowDefinitionStore(new MemoryStore<WorkflowDefinition>(), accessor);
        var shared = Version("shared-v1", Tenant.AgnosticTenantId, version: 1, published: true, latest: true);
        var own = Version("own-v1", "tenant-a", version: 1, published: false, latest: true);
        await store.SaveManyAsync([shared, own]);
        var publisher = CreatePublisher(store, accessor, []);

        using (accessor.PushContext(TenantOf("tenant-a")))
        {
            var result = await publisher.PublishAsync(DefinitionId);
            Assert.True(result.Succeeded);
        }

        var savedShared = await ReloadAsync(store, "shared-v1");
        var savedOwn = await ReloadAsync(store, "own-v1");
        Assert.True(savedShared.IsPublished);
        Assert.True(savedShared.IsLatest);
        Assert.True(savedOwn.IsPublished);
        Assert.True(savedOwn.IsLatest);
    }

    [Fact]
    public async Task PublishByIdDoesNotSelectASharedDefinitionForATenant()
    {
        var accessor = new DefaultTenantAccessor();
        var store = new MemoryWorkflowDefinitionStore(new MemoryStore<WorkflowDefinition>(), accessor);
        var shared = Version("shared-v1", Tenant.AgnosticTenantId, version: 1, published: true, latest: true);
        await store.SaveAsync(shared);
        var publisher = CreatePublisher(store, accessor, []);

        using (accessor.PushContext(TenantOf("tenant-a")))
        {
            var result = await publisher.PublishAsync(DefinitionId);
            Assert.False(result.Succeeded);
        }

        var savedShared = await ReloadAsync(store, "shared-v1");
        Assert.True(savedShared.IsPublished);
        Assert.True(savedShared.IsLatest);
    }

    [Fact]
    public async Task SaveDraftUsesTheTenantLatestAndLeavesTheSharedLatest()
    {
        var accessor = new DefaultTenantAccessor();
        var store = new MemoryWorkflowDefinitionStore(new MemoryStore<WorkflowDefinition>(), accessor);
        var shared = Version("shared-v1", Tenant.AgnosticTenantId, version: 1, published: true, latest: true);
        shared.CreatedAt = DateTimeOffset.UnixEpoch;
        var own = Version("own-v2", "tenant-a", version: 2, published: true, latest: true);
        own.CreatedAt = DateTimeOffset.UnixEpoch.AddDays(1);
        await store.SaveManyAsync([shared, own]);
        var publisher = CreatePublisher(store, accessor, []);

        using (accessor.PushContext(TenantOf("tenant-a")))
        {
            var draft = await publisher.GetDraftAsync(DefinitionId, VersionOptions.Latest);
            Assert.NotNull(draft);
            draft.Name = "Next draft";
            var saved = await publisher.SaveDraftAsync(draft);
            Assert.Equal("tenant-a", saved.TenantId);
            Assert.True(saved.IsLatest);
            Assert.False(saved.IsPublished);
        }

        var savedShared = await ReloadAsync(store, "shared-v1");
        var savedOwn = await ReloadAsync(store, "own-v2");
        Assert.True(savedShared.IsPublished);
        Assert.True(savedShared.IsLatest);
        Assert.True(savedOwn.IsPublished);
        Assert.False(savedOwn.IsLatest);
    }

    [Fact]
    public async Task SaveDraftDoesNotTargetASharedLatestWhenTheTenantHasNoOverride()
    {
        var accessor = new DefaultTenantAccessor();
        var store = new MemoryWorkflowDefinitionStore(new MemoryStore<WorkflowDefinition>(), accessor);
        var shared = Version("shared-v1", Tenant.AgnosticTenantId, version: 1, published: true, latest: true);
        await store.SaveAsync(shared);
        var publisher = CreatePublisher(store, accessor, []);

        using (accessor.PushContext(TenantOf("tenant-a")))
        {
            var draft = await publisher.GetDraftAsync(DefinitionId, VersionOptions.Latest);
            Assert.NotNull(draft);
            await Assert.ThrowsAsync<WorkflowDefinitionEditConflictException>(() => publisher.SaveDraftAsync(draft));
        }

        var savedShared = await ReloadAsync(store, "shared-v1");
        Assert.True(savedShared.IsPublished);
        Assert.True(savedShared.IsLatest);
    }

    [Fact]
    public async Task GetDraftLatestPrefersTheTenantRowWhenTheSharedVersionIsHigher()
    {
        var accessor = new DefaultTenantAccessor();
        var store = new MemoryWorkflowDefinitionStore(new MemoryStore<WorkflowDefinition>(), accessor);
        var shared = Version("shared-v5", Tenant.AgnosticTenantId, version: 5, published: true, latest: true);
        var own = Version("own-v2", "tenant-a", version: 2, published: true, latest: true);
        await store.SaveManyAsync([shared, own]);
        var publisher = CreatePublisher(store, accessor, []);

        using (accessor.PushContext(TenantOf("tenant-a")))
        {
            var draft = await publisher.GetDraftAsync(DefinitionId, VersionOptions.Latest);
            Assert.NotNull(draft);
            Assert.Equal("tenant-a", draft.TenantId);
            Assert.Equal("own-v2", draft.Name);
            Assert.Equal(6, draft.Version);
            draft.Name = "Next draft";
            var saved = await publisher.SaveDraftAsync(draft);
            Assert.Equal("tenant-a", saved.TenantId);
            Assert.Equal(6, saved.Version);
            Assert.True(saved.IsLatest);
            Assert.False(saved.IsPublished);
        }

        var savedShared = await ReloadAsync(store, "shared-v5");
        var savedOwn = await ReloadAsync(store, "own-v2");
        Assert.True(savedShared.IsPublished);
        Assert.True(savedShared.IsLatest);
        Assert.True(savedOwn.IsPublished);
        Assert.False(savedOwn.IsLatest);
        var versions = await store.FindManyAsync(new WorkflowDefinitionFilter
        {
            DefinitionId = DefinitionId,
            TenantAgnostic = true
        });
        Assert.Equal(3, versions.Count());
        Assert.Single(versions, version => version.TenantId == Tenant.AgnosticTenantId && version.IsLatest);
        Assert.Single(versions, version => version.TenantId == "tenant-a" && version.IsLatest && version.Version == 6);
    }

    [Fact]
    public async Task SaveDraftRejectsASharedDraftWhenTheTenantRowIsTheReplacement()
    {
        var accessor = new DefaultTenantAccessor();
        var store = new MemoryWorkflowDefinitionStore(new MemoryStore<WorkflowDefinition>(), accessor);
        var shared = Version("shared-v5", Tenant.AgnosticTenantId, version: 5, published: true, latest: true);
        var own = Version("own-v2", "tenant-a", version: 2, published: true, latest: true);
        await store.SaveManyAsync([shared, own]);
        var publisher = CreatePublisher(store, accessor, []);
        var sharedDraft = Version("shared-v6", Tenant.AgnosticTenantId, version: 6, published: false, latest: true);

        using (accessor.PushContext(TenantOf("tenant-a")))
            await Assert.ThrowsAsync<WorkflowDefinitionEditConflictException>(() => publisher.SaveDraftAsync(sharedDraft));

        var savedShared = await ReloadAsync(store, "shared-v5");
        var savedOwn = await ReloadAsync(store, "own-v2");
        Assert.True(savedShared.IsPublished);
        Assert.True(savedShared.IsLatest);
        Assert.True(savedOwn.IsPublished);
        Assert.True(savedOwn.IsLatest);
        Assert.Equal(2, await CountAsync(store));
    }

    [Fact]
    public async Task GrantedSharedDraftKeepsTheTenantLatest()
    {
        var accessor = new DefaultTenantAccessor();
        var store = new MemoryWorkflowDefinitionStore(new MemoryStore<WorkflowDefinition>(), accessor);
        var shared = Version("shared-v5", Tenant.AgnosticTenantId, version: 5, published: true, latest: true);
        var own = Version("own-v2", "tenant-a", version: 2, published: true, latest: true);
        await store.SaveManyAsync([shared, own]);
        var publisher = CreatePublisher(store, accessor, []);

        using (accessor.PushContext(TenantOf("tenant-a")))
        using (SharedTenantWriteScope.Enter<WorkflowDefinition>())
        {
            var draft = await publisher.GetDraftAsync(DefinitionId, VersionOptions.Latest);
            Assert.NotNull(draft);
            Assert.Equal(Tenant.AgnosticTenantId, draft.TenantId);
            Assert.Equal("shared-v5", draft.Name);
            var saved = await publisher.SaveDraftAsync(draft);
            Assert.Equal(Tenant.AgnosticTenantId, saved.TenantId);
            Assert.Equal(6, saved.Version);
            Assert.True(saved.IsLatest);
            Assert.False(saved.IsPublished);
        }

        var savedShared = await ReloadAsync(store, "shared-v5");
        var savedOwn = await ReloadAsync(store, "own-v2");
        Assert.True(savedShared.IsPublished);
        Assert.False(savedShared.IsLatest);
        Assert.True(savedOwn.IsPublished);
        Assert.True(savedOwn.IsLatest);
    }

    [Fact]
    public async Task RetractByIdRetractsTheTenantPublicationAndLeavesTheSharedOne()
    {
        var accessor = new DefaultTenantAccessor();
        var store = new MemoryWorkflowDefinitionStore(new MemoryStore<WorkflowDefinition>(), accessor);
        var shared = Version("shared-v1", Tenant.AgnosticTenantId, version: 1, published: true, latest: true);
        shared.CreatedAt = DateTimeOffset.UnixEpoch;
        var own = Version("own-v2", "tenant-a", version: 2, published: true, latest: true);
        own.CreatedAt = DateTimeOffset.UnixEpoch.AddDays(1);
        await store.SaveManyAsync([shared, own]);
        var publisher = CreatePublisher(store, accessor, []);

        WorkflowDefinition? retracted;
        using (accessor.PushContext(TenantOf("tenant-a")))
            retracted = await publisher.RetractAsync(DefinitionId);

        Assert.NotNull(retracted);
        Assert.Equal("own-v2", retracted.Id);
        Assert.False(retracted.IsPublished);
        var savedShared = await ReloadAsync(store, "shared-v1");
        var savedOwn = await ReloadAsync(store, "own-v2");
        Assert.True(savedShared.IsPublished);
        Assert.False(savedOwn.IsPublished);
    }

    [Fact]
    public async Task RetractByIdRetractsATenantPublicationWhenNothingIsShared()
    {
        var accessor = new DefaultTenantAccessor();
        var store = new MemoryWorkflowDefinitionStore(new MemoryStore<WorkflowDefinition>(), accessor);
        var own = Version("own-v1", "tenant-a", version: 1, published: true, latest: true);
        await store.SaveAsync(own);
        var publisher = CreatePublisher(store, accessor, []);

        WorkflowDefinition? retracted;
        using (accessor.PushContext(TenantOf("tenant-a")))
            retracted = await publisher.RetractAsync(DefinitionId);

        Assert.NotNull(retracted);
        Assert.Equal("own-v1", retracted.Id);
        Assert.False((await ReloadAsync(store, "own-v1")).IsPublished);
    }

    [Fact]
    public async Task PublishingAsTheSharedTenantWithoutAGrantDoesNotSave()
    {
        var accessor = new DefaultTenantAccessor();
        var store = new MemoryWorkflowDefinitionStore(new MemoryStore<WorkflowDefinition>(), accessor);
        var published = Version("shared-v1", Tenant.AgnosticTenantId, version: 1, published: true, latest: false);
        var draft = Version("shared-v2", Tenant.AgnosticTenantId, version: 2, published: false, latest: true);
        await store.SaveManyAsync([published, draft]);
        var publisher = CreatePublisher(store, accessor, []);

        using (accessor.PushContext(TenantOf(Tenant.AgnosticTenantId)))
            await Assert.ThrowsAsync<WorkflowDefinitionEditConflictException>(() => publisher.PublishAsync(draft));

        var savedPublished = await ReloadAsync(store, "shared-v1");
        var savedDraft = await ReloadAsync(store, "shared-v2");
        Assert.True(savedPublished.IsPublished);
        Assert.False(savedPublished.IsLatest);
        Assert.False(savedDraft.IsPublished);
        Assert.True(savedDraft.IsLatest);
    }

    private static async Task<PublishWorkflowDefinitionResult> PublishAsync(WorkflowDefinitionPublisher publisher,
        MemoryWorkflowDefinitionStore store, WorkflowDefinition definition, bool compareAndSwap)
    {
        if (!compareAndSwap)
            return await publisher.PublishAsync(definition);

        var targets = (await store.FindManyAsync(new WorkflowDefinitionFilter
        {
            DefinitionId = definition.DefinitionId,
            VersionOptions = VersionOptions.LatestOrPublished
        })).ToArray();
        return await publisher.PublishAsync(definition, targets, CancellationToken.None);
    }

    private static async Task<int> CountAsync(MemoryWorkflowDefinitionStore store)
    {
        var versions = await store.FindManyAsync(new WorkflowDefinitionFilter
        {
            DefinitionId = DefinitionId,
            TenantAgnostic = true
        });
        return versions.Count();
    }

    private static async Task<WorkflowDefinition> ReloadAsync(MemoryWorkflowDefinitionStore store, string id)
    {
        var found = await store.FindAsync(new WorkflowDefinitionFilter { Id = id, TenantAgnostic = true });
        Assert.NotNull(found);
        return found;
    }

    private static WorkflowDefinitionPublisher CreatePublisher(MemoryWorkflowDefinitionStore store, ITenantAccessor tenantAccessor, List<string> retracted)
    {
        var root = new Sequence { Id = "root" };
        var workflow = new Workflow(root);
        var node = new ActivityNode(root, "Root");
        var graph = new WorkflowGraph(workflow, node, [node]);
        var definitions = Substitute.For<IWorkflowDefinitionService>();
        definitions.MaterializeWorkflowAsync(Arg.Any<WorkflowDefinition>(), Arg.Any<CancellationToken>()).Returns(graph);
        var validator = Substitute.For<IWorkflowValidator>();
        validator.ValidateAsync(Arg.Any<Workflow>(), Arg.Any<CancellationToken>()).Returns([]);
        var serializer = Substitute.For<IActivitySerializer>();
        serializer.Serialize(Arg.Any<object>()).Returns(call => JsonSerializer.Serialize(call.Arg<object>()));
        var mediator = Substitute.For<IMediator>();
        mediator.SendAsync(Arg.Any<INotification>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                if (call.Arg<INotification>() is WorkflowDefinitionVersionRetracted notification)
                    retracted.Add(notification.WorkflowDefinition.Id);
                return Task.CompletedTask;
            });
        return new(definitions, store, validator, Substitute.For<IIdentityGenerator>(), serializer, mediator,
            Substitute.For<ISystemClock>(), Microsoft.Extensions.Options.Options.Create(new ManagementOptions()), tenantAccessor);
    }

    private static WorkflowDefinition Version(string id, string tenantId, int version, bool published, bool latest) => new()
    {
        Id = id,
        DefinitionId = DefinitionId,
        TenantId = tenantId,
        Version = version,
        IsPublished = published,
        IsLatest = latest,
        Name = id,
        MaterializerName = "Json",
        StringData = "{}"
    };

    private static Tenant TenantOf(string tenantId) => new()
    {
        Id = tenantId,
        Name = tenantId
    };
}
