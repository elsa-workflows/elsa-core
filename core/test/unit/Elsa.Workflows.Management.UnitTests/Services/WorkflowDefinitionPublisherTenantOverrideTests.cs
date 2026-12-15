using Elsa.Common;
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
/// the ID (issue #9339): the publisher's reset loop used to un-publish every visible version,
/// including the shared one every other tenant still runs on.
/// </summary>
public class WorkflowDefinitionPublisherTenantOverrideTests
{
    [Fact(DisplayName = "Publishing a tenant override leaves the shared * version published")]
    public async Task PublishFromTenant_DoesNotUnpublishStarVersion()
    {
        var store = CreateStore("tenant-a");
        var star = Definition("star-v1", "order", Tenant.AgnosticTenantId, version: 1, isPublished: true, isLatest: true);
        var override_ = Definition("tenant-v2", "order", "tenant-a", version: 2, isPublished: false, isLatest: true);
        await store.SaveAsync(star);
        await store.SaveAsync(override_);

        var publisher = CreatePublisher(store);
        var result = await publisher.PublishAsync(override_);

        Assert.True(result.Succeeded);
        Assert.True(star.IsPublished, "the shared * version must stay published");
        Assert.True(star.IsLatest, "the shared * version must stay the latest * version");
        Assert.True(override_.IsPublished);
    }

    [Fact(DisplayName = "Publishing in the default tenant leaves the shared * version published")]
    public async Task PublishFromDefaultTenant_DoesNotUnpublishStarVersion()
    {
        var store = CreateStore(Tenant.DefaultTenantId);
        var star = Definition("star-v1", "order", Tenant.AgnosticTenantId, version: 1, isPublished: true, isLatest: true);
        var own = Definition("own-v2", "order", null, version: 2, isPublished: false, isLatest: true);
        await store.SaveAsync(star);
        await store.SaveAsync(own);

        var publisher = CreatePublisher(store);
        var result = await publisher.PublishAsync(own);

        Assert.True(result.Succeeded);
        Assert.True(star.IsPublished, "the shared * version must stay published");
        Assert.True(star.IsLatest, "the shared * version must stay the latest * version");
        Assert.True(own.IsPublished);
    }

    [Fact(DisplayName = "Publishing resets only the publishing tenant's own previous version")]
    public async Task PublishFromTenant_RetractsOnlyItsOwnPreviousVersion()
    {
        var store = CreateStore("tenant-a");
        var star = Definition("star-v1", "order", Tenant.AgnosticTenantId, version: 1, isPublished: true, isLatest: true);
        var previous = Definition("tenant-v1", "order", "tenant-a", version: 1, isPublished: true, isLatest: true);
        var override_ = Definition("tenant-v2", "order", "tenant-a", version: 2, isPublished: false, isLatest: true);
        await store.SaveAsync(star);
        await store.SaveAsync(previous);
        await store.SaveAsync(override_);

        var publisher = CreatePublisher(store);
        var result = await publisher.PublishAsync(override_);

        Assert.True(result.Succeeded);
        Assert.False(previous.IsPublished, "the tenant's previous version must be retracted");
        Assert.False(previous.IsLatest);
        Assert.True(star.IsPublished);
    }

    private static MemoryWorkflowDefinitionStore CreateStore(string tenantId) =>
        new(new MemoryStore<WorkflowDefinition>(), new TestTenantAccessor(tenantId));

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

    private static WorkflowDefinition Definition(string id, string name, string? tenantId, int version, bool isPublished, bool isLatest) =>
        new()
        {
            Id = id,
            DefinitionId = "order",
            Name = name,
            TenantId = tenantId,
            Version = version,
            IsPublished = isPublished,
            IsLatest = isLatest,
            MaterializerName = "Json"
        };
}
