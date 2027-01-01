using Elsa.Common;
using Elsa.Common.Models;
using Elsa.Common.Multitenancy;
using Elsa.Common.Services;
using Elsa.Mediator.Contracts;
using Elsa.Testing.Shared.Multitenancy;
using Elsa.Workflows.Activities;
using Elsa.Workflows.Management.Entities;
using Elsa.Workflows.Management.Filters;
using Elsa.Workflows.Management.Options;
using Elsa.Workflows.Models;
using Elsa.Workflows.Management.Services;
using Elsa.Workflows.Management.Stores;
using NSubstitute;

namespace Elsa.Workflows.Management.UnitTests.Services;

/// <summary>
/// A tenant publishing its own version of a definition ID must not reset the "*" versions that share
/// the ID (issue #9339): the publisher used to un-publish every visible version, including the shared
/// one every other tenant still runs on. A granted "*" publish must likewise leave tenant versions alone.
/// </summary>
public class WorkflowDefinitionPublisherTenantOverrideTests
{
    private const string DefinitionId = "order";

    [Fact(DisplayName = "Publishing a tenant override leaves the shared * version published")]
    public async Task PublishFromTenant_DoesNotUnpublishStarVersion()
    {
        var store = CreateStore("tenant-a");
        await store.SaveAsync(Definition("star-v1", Tenant.AgnosticTenantId, version: 1, isPublished: true, isLatest: true));
        var tenantVersion = Definition("tenant-v2", "tenant-a", version: 2, isPublished: false, isLatest: true);
        await store.SaveAsync(tenantVersion);

        var result = await CreatePublisher(store).PublishAsync(tenantVersion);

        Assert.True(result.Succeeded);
        await AssertPublishedAndLatest(store, "star-v1");
        await AssertPublishedAndLatest(store, "tenant-v2");
    }

    [Fact(DisplayName = "Publishing in the default tenant leaves the shared * version published")]
    public async Task PublishFromDefaultTenant_DoesNotUnpublishStarVersion()
    {
        var store = CreateStore(Tenant.DefaultTenantId);
        await store.SaveAsync(Definition("star-v1", Tenant.AgnosticTenantId, version: 1, isPublished: true, isLatest: true));
        var own = Definition("own-v2", null, version: 2, isPublished: false, isLatest: true);
        await store.SaveAsync(own);

        var result = await CreatePublisher(store).PublishAsync(own);

        Assert.True(result.Succeeded);
        await AssertPublishedAndLatest(store, "star-v1");
        await AssertPublishedAndLatest(store, "own-v2");
    }

    [Fact(DisplayName = "Publishing resets only the publishing tenant's own previous version")]
    public async Task PublishFromTenant_RetractsOnlyItsOwnPreviousVersion()
    {
        var store = CreateStore("tenant-a");
        await store.SaveAsync(Definition("star-v1", Tenant.AgnosticTenantId, version: 1, isPublished: true, isLatest: true));
        await store.SaveAsync(Definition("tenant-v1", "tenant-a", version: 1, isPublished: true, isLatest: false));
        var tenantVersion = Definition("tenant-v2", "tenant-a", version: 2, isPublished: false, isLatest: true);
        await store.SaveAsync(tenantVersion);

        var result = await CreatePublisher(store).PublishAsync(tenantVersion);

        Assert.True(result.Succeeded);
        await AssertRetracted(store, "tenant-v1");
        await AssertPublishedAndLatest(store, "tenant-v2");
        await AssertPublishedAndLatest(store, "star-v1");
    }

    [Fact(DisplayName = "A granted * publish leaves tenant overrides published")]
    public async Task SharedPublish_DoesNotUnpublishTenantVersion()
    {
        var store = CreateStore("tenant-a");
        await store.SaveAsync(Definition("tenant-v1", "tenant-a", version: 1, isPublished: true, isLatest: true));
        await store.SaveAsync(Definition("star-v1", Tenant.AgnosticTenantId, version: 1, isPublished: true, isLatest: false));
        var starVersion = Definition("star-v2", Tenant.AgnosticTenantId, version: 2, isPublished: false, isLatest: true);
        await store.SaveAsync(starVersion);

        using (SharedTenantWriteScope.Enter<WorkflowDefinition>())
        {
            var result = await CreatePublisher(store).PublishAsync(starVersion);
            Assert.True(result.Succeeded);
        }

        await AssertRetracted(store, "star-v1");
        await AssertPublishedAndLatest(store, "star-v2");
        await AssertPublishedAndLatest(store, "tenant-v1");
    }

    [Fact(DisplayName = "Publishing a tenant override with expected versions leaves the shared * version published")]
    public async Task PublishWithExpectedVersionsFromTenant_DoesNotUnpublishStarVersion()
    {
        var store = CreateStore("tenant-a");
        await store.SaveAsync(Definition("star-v1", Tenant.AgnosticTenantId, version: 1, isPublished: true, isLatest: true));
        await store.SaveAsync(Definition("tenant-v1", "tenant-a", version: 1, isPublished: true, isLatest: false));
        await store.SaveAsync(Definition("tenant-v2", "tenant-a", version: 2, isPublished: false, isLatest: true));
        var expectedVersions = await LoadPublishTargets(store);
        var tenantVersion = expectedVersions.Single(version => version.Id == "tenant-v2").ShallowClone();

        var result = await CreatePublisher(store).PublishAsync(tenantVersion, expectedVersions, CancellationToken.None);

        Assert.True(result.Succeeded);
        await AssertRetracted(store, "tenant-v1");
        await AssertPublishedAndLatest(store, "tenant-v2");
        await AssertPublishedAndLatest(store, "star-v1");
    }

    [Fact(DisplayName = "A granted * publish with expected versions leaves tenant overrides published")]
    public async Task SharedPublishWithExpectedVersions_DoesNotUnpublishTenantVersion()
    {
        var store = CreateStore("tenant-a");
        await store.SaveAsync(Definition("tenant-v1", "tenant-a", version: 1, isPublished: true, isLatest: true));
        await store.SaveAsync(Definition("star-v1", Tenant.AgnosticTenantId, version: 1, isPublished: true, isLatest: false));
        await store.SaveAsync(Definition("star-v2", Tenant.AgnosticTenantId, version: 2, isPublished: false, isLatest: true));
        var expectedVersions = await LoadPublishTargets(store);
        var starVersion = expectedVersions.Single(version => version.Id == "star-v2").ShallowClone();

        using (SharedTenantWriteScope.Enter<WorkflowDefinition>())
        {
            var result = await CreatePublisher(store).PublishAsync(starVersion, expectedVersions, CancellationToken.None);
            Assert.True(result.Succeeded);
        }

        await AssertRetracted(store, "star-v1");
        await AssertPublishedAndLatest(store, "star-v2");
        await AssertPublishedAndLatest(store, "tenant-v1");
    }

    [Fact(DisplayName = "Publishing by definition ID in a tenant publishes the tenant's own latest version")]
    public async Task PublishByDefinitionIdFromTenant_PublishesTenantVersion()
    {
        var store = CreateStore("tenant-a");
        await store.SaveAsync(Definition("star-v1", Tenant.AgnosticTenantId, version: 1, isPublished: true, isLatest: true));
        await store.SaveAsync(Definition("tenant-v1", "tenant-a", version: 1, isPublished: false, isLatest: true));

        var result = await CreatePublisher(store).PublishAsync(DefinitionId);

        Assert.True(result.Succeeded);
        await AssertPublishedAndLatest(store, "tenant-v1");
        await AssertPublishedAndLatest(store, "star-v1");
    }

    [Fact(DisplayName = "Reverting a version in a tenant updates only the tenant's own latest version and leaves * intact")]
    public async Task RevertVersionFromTenant_LeavesSharedLatestIntact()
    {
        var backing = new MemoryStore<WorkflowDefinition>();
        var store = new MemoryWorkflowDefinitionStore(backing, new TestTenantAccessor("tenant-a"));
        await store.SaveAsync(Definition("star-v1", Tenant.AgnosticTenantId, version: 1, isPublished: true, isLatest: true));
        await store.SaveAsync(Definition("tenant-v1", "tenant-a", version: 1, isPublished: false, isLatest: false));
        await store.SaveAsync(Definition("tenant-v2", "tenant-a", version: 2, isPublished: false, isLatest: true));

        var publisher = CreatePublisherWithGeneratedId(store, "tenant-v3");
        var reverted = await publisher.RevertVersionAsync(DefinitionId, 1);

        Assert.Equal("tenant-v3", reverted.Id);
        Assert.Equal("tenant-a", reverted.TenantId);
        Assert.True(reverted.IsLatest);
        Assert.False(backing.FindById("tenant-v2")!.IsLatest);
        Assert.True(backing.FindById("star-v1")!.IsLatest);
    }

    private static WorkflowDefinitionPublisher CreatePublisherWithGeneratedId(MemoryWorkflowDefinitionStore store, string generatedId)
    {
        var workflowDefinitionService = Substitute.For<IWorkflowDefinitionService>();
        workflowDefinitionService
            .MaterializeWorkflowAsync(Arg.Any<WorkflowDefinition>(), Arg.Any<CancellationToken>())
            .Returns(new WorkflowGraph(new(), new ActivityNode(new Workflow(), ""), []));
        var validator = Substitute.For<IWorkflowValidator>();
        validator.ValidateAsync(Arg.Any<Workflow>(), Arg.Any<CancellationToken>()).Returns([]);
        var identityGenerator = Substitute.For<IIdentityGenerator>();
        identityGenerator.GenerateId().Returns(generatedId);
        return new(workflowDefinitionService, store,
            validator, identityGenerator,
            Substitute.For<IActivitySerializer>(), Substitute.For<IMediator>(),
            Substitute.For<ISystemClock>(), Microsoft.Extensions.Options.Options.Create(new ManagementOptions()));
    }

    private static MemoryWorkflowDefinitionStore CreateStore(string tenantId) =>
        new(new MemoryStore<WorkflowDefinition>(), new TestTenantAccessor(tenantId));

    // The same version set the Publish endpoint passes: every latest or published version the tenant can see.
    private static async Task<WorkflowDefinition[]> LoadPublishTargets(MemoryWorkflowDefinitionStore store) =>
        (await store.FindManyAsync(new WorkflowDefinitionFilter
        {
            DefinitionId = DefinitionId,
            VersionOptions = VersionOptions.LatestOrPublished
        })).Select(version => version.ShallowClone()).ToArray();

    private static async Task AssertPublishedAndLatest(MemoryWorkflowDefinitionStore store, string id)
    {
        var stored = await FindStored(store, id);
        Assert.True(stored.IsPublished, $"{id} must be published");
        Assert.True(stored.IsLatest, $"{id} must be latest");
    }

    private static async Task AssertRetracted(MemoryWorkflowDefinitionStore store, string id)
    {
        var stored = await FindStored(store, id);
        Assert.False(stored.IsPublished, $"{id} must be retracted");
        Assert.False(stored.IsLatest, $"{id} must no longer be latest");
    }

    private static async Task<WorkflowDefinition> FindStored(MemoryWorkflowDefinitionStore store, string id) =>
        (await store.FindAsync(new WorkflowDefinitionFilter { Id = id }))!;

    private static WorkflowDefinitionPublisher CreatePublisher(MemoryWorkflowDefinitionStore store)
    {
        var workflowDefinitionService = Substitute.For<IWorkflowDefinitionService>();
        workflowDefinitionService
            .MaterializeWorkflowAsync(Arg.Any<WorkflowDefinition>(), Arg.Any<CancellationToken>())
            .Returns(new WorkflowGraph(new(), new ActivityNode(new Workflow(), ""), []));
        var validator = Substitute.For<IWorkflowValidator>();
        validator
            .ValidateAsync(Arg.Any<Workflow>(), Arg.Any<CancellationToken>())
            .Returns([]);
        return new(workflowDefinitionService, store,
            validator, Substitute.For<IIdentityGenerator>(),
            Substitute.For<IActivitySerializer>(), Substitute.For<IMediator>(),
            Substitute.For<ISystemClock>(), Microsoft.Extensions.Options.Options.Create(new ManagementOptions()));
    }

    private static WorkflowDefinition Definition(string id, string? tenantId, int version, bool isPublished, bool isLatest) =>
        new()
        {
            Id = id,
            DefinitionId = DefinitionId,
            TenantId = tenantId,
            Version = version,
            IsPublished = isPublished,
            IsLatest = isLatest,
            MaterializerName = "Json"
        };
}
