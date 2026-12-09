using Elsa.Common;
using Elsa.Common.Models;
using Elsa.Common.Multitenancy;
using Elsa.Mediator.Contracts;
using Elsa.Persistence.EFCore.EntityHandlers;
using Elsa.Persistence.EFCore.Extensions;
using Elsa.Persistence.EFCore.Modules.Management;
using Elsa.Persistence.EFCore.Sqlite;
using Elsa.Tenants.Options;
using Elsa.Workflows;
using Elsa.Workflows.Activities;
using Elsa.Workflows.Management;
using Elsa.Workflows.Management.Entities;
using Elsa.Workflows.Management.Filters;
using Elsa.Workflows.Management.Options;
using Elsa.Workflows.Management.Services;
using Elsa.Workflows.Models;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace Elsa.Persistence.EFCore.UnitTests;

/// <summary>
/// The original bug was EF-only: publishing a tenant definition saved the visible "*" row and threw.
/// SQLite with the tenant filter and the shared-write guard is the store that threw.
/// </summary>
public class WorkflowDefinitionPublisherTenantEfTests
{
    [Fact]
    public async Task TenantPublishLeavesTheSharedDefinitionPublished()
    {
        var databasePath = Path.Join(Path.GetTempPath(), $"elsa-definition-publish-{Guid.NewGuid():N}.db");
        var tenantAccessor = new DefaultTenantAccessor();
        var serializer = Substitute.For<IPayloadSerializer>();
        serializer.Serialize(Arg.Any<object>()).Returns("{}");
        await using var services = new ServiceCollection()
            .AddLogging()
            .AddSingleton<ITenantAccessor>(tenantAccessor)
            .Configure<TenantsOptions>(options => options.IsEnabled = true)
            .AddScoped<IEntitySavingHandler, ApplyTenantId>()
            .AddScoped<IEntityModelCreatingHandler, SetTenantIdFilter>()
            .AddSqliteEntityModelCreatingHandlers()
            .AddDbContextFactory<ManagementElsaDbContext>((_, builder) => builder.UseElsaSqlite(typeof(ManagementDbContextFactory).Assembly, $"Data Source={databasePath}").EnableServiceProviderCaching(false))
            .Decorate<IDbContextFactory<ManagementElsaDbContext>, TenantAwareDbContextFactory<ManagementElsaDbContext>>()
            .AddScoped<EntityStore<ManagementElsaDbContext, WorkflowDefinition>>()
            .BuildServiceProvider();

        try
        {
            await using (var dbContext = await services.GetRequiredService<IDbContextFactory<ManagementElsaDbContext>>().CreateDbContextAsync())
                await dbContext.Database.EnsureCreatedAsync();

            using var scope = services.CreateScope();
            var store = new EFCoreWorkflowDefinitionStore(
                scope.ServiceProvider.GetRequiredService<EntityStore<ManagementElsaDbContext, WorkflowDefinition>>(),
                serializer,
                NullLogger<EFCoreWorkflowDefinitionStore>.Instance);
            var shared = Definition("shared-v1", Tenant.AgnosticTenantId, published: true);
            var own = Definition("own-v1", "tenant-a", published: false);
            using (SharedTenantWriteScope.Enter<WorkflowDefinition>())
                await store.SaveAsync(shared);
            using (tenantAccessor.PushContext(new Tenant { Id = "tenant-a", Name = "tenant-a" }))
                await store.SaveAsync(own);

            using (tenantAccessor.PushContext(new Tenant { Id = "tenant-a", Name = "tenant-a" }))
            {
                var result = await CreatePublisher(store, tenantAccessor).PublishAsync(own);
                Assert.True(result.Succeeded);
            }

            var savedShared = await store.FindAsync(new WorkflowDefinitionFilter { Id = "shared-v1", TenantAgnostic = true });
            var savedOwn = await store.FindAsync(new WorkflowDefinitionFilter { Id = "own-v1", TenantAgnostic = true });
            Assert.NotNull(savedShared);
            Assert.NotNull(savedOwn);
            Assert.True(savedShared.IsPublished);
            Assert.True(savedShared.IsLatest);
            Assert.True(savedOwn.IsPublished);
            Assert.True(savedOwn.IsLatest);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (File.Exists(databasePath))
                File.Delete(databasePath);
        }
    }

    [Fact]
    public async Task CompareAndSwapTenantPublishLeavesTheSharedDefinitionPublished()
    {
        var databasePath = Path.Join(Path.GetTempPath(), $"elsa-definition-cas-{Guid.NewGuid():N}.db");
        var tenantAccessor = new DefaultTenantAccessor();
        var serializer = Substitute.For<IPayloadSerializer>();
        serializer.Serialize(Arg.Any<object>()).Returns("{}");
        await using var services = new ServiceCollection()
            .AddLogging()
            .AddSingleton<ITenantAccessor>(tenantAccessor)
            .Configure<TenantsOptions>(options => options.IsEnabled = true)
            .AddScoped<IEntitySavingHandler, ApplyTenantId>()
            .AddScoped<IEntityModelCreatingHandler, SetTenantIdFilter>()
            .AddSqliteEntityModelCreatingHandlers()
            .AddDbContextFactory<ManagementElsaDbContext>((_, builder) => builder.UseElsaSqlite(typeof(ManagementDbContextFactory).Assembly, $"Data Source={databasePath}").EnableServiceProviderCaching(false))
            .Decorate<IDbContextFactory<ManagementElsaDbContext>, TenantAwareDbContextFactory<ManagementElsaDbContext>>()
            .AddScoped<EntityStore<ManagementElsaDbContext, WorkflowDefinition>>()
            .BuildServiceProvider();

        try
        {
            await using (var dbContext = await services.GetRequiredService<IDbContextFactory<ManagementElsaDbContext>>().CreateDbContextAsync())
                await dbContext.Database.EnsureCreatedAsync();

            using var scope = services.CreateScope();
            var store = new EFCoreWorkflowDefinitionStore(
                scope.ServiceProvider.GetRequiredService<EntityStore<ManagementElsaDbContext, WorkflowDefinition>>(),
                serializer,
                NullLogger<EFCoreWorkflowDefinitionStore>.Instance);
            var shared = Definition("shared-v1", Tenant.AgnosticTenantId, published: true);
            var ownPublished = Definition("own-v1", "tenant-a", published: true);
            ownPublished.IsLatest = false;
            var ownDraft = Definition("own-v2", "tenant-a", published: false);
            ownDraft.Version = 2;
            using (SharedTenantWriteScope.Enter<WorkflowDefinition>())
                await store.SaveAsync(shared);
            using (tenantAccessor.PushContext(new Tenant { Id = "tenant-a", Name = "tenant-a" }))
                await store.SaveManyAsync([ownPublished, ownDraft]);

            using (tenantAccessor.PushContext(new Tenant { Id = "tenant-a", Name = "tenant-a" }))
            {
                var targets = (await store.FindManyAsync(new WorkflowDefinitionFilter
                {
                    DefinitionId = "definition",
                    VersionOptions = VersionOptions.LatestOrPublished
                })).ToArray();
                var publishing = targets.Single(version => version.Id == ownDraft.Id);
                var result = await CreatePublisher(store, tenantAccessor).PublishAsync(publishing, targets, CancellationToken.None);
                Assert.True(result.Succeeded);
            }

            var savedShared = await store.FindAsync(new WorkflowDefinitionFilter { Id = "shared-v1", TenantAgnostic = true });
            var savedOwnPublished = await store.FindAsync(new WorkflowDefinitionFilter { Id = "own-v1", TenantAgnostic = true });
            var savedOwnDraft = await store.FindAsync(new WorkflowDefinitionFilter { Id = "own-v2", TenantAgnostic = true });
            Assert.NotNull(savedShared);
            Assert.NotNull(savedOwnPublished);
            Assert.NotNull(savedOwnDraft);
            Assert.True(savedShared.IsPublished);
            Assert.True(savedShared.IsLatest);
            Assert.False(savedOwnPublished.IsPublished);
            Assert.True(savedOwnDraft.IsPublished);
            Assert.True(savedOwnDraft.IsLatest);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (File.Exists(databasePath))
                File.Delete(databasePath);
        }
    }

    [Fact]
    public async Task SaveDraftAndRetractUseTheTenantRowWhenTheSharedRowIsOlder()
    {
        var databasePath = Path.Join(Path.GetTempPath(), $"elsa-definition-draft-{Guid.NewGuid():N}.db");
        var tenantAccessor = new DefaultTenantAccessor();
        var serializer = Substitute.For<IPayloadSerializer>();
        serializer.Serialize(Arg.Any<object>()).Returns("{}");
        await using var services = new ServiceCollection()
            .AddLogging()
            .AddSingleton<ITenantAccessor>(tenantAccessor)
            .Configure<TenantsOptions>(options => options.IsEnabled = true)
            .AddScoped<IEntitySavingHandler, ApplyTenantId>()
            .AddScoped<IEntityModelCreatingHandler, SetTenantIdFilter>()
            .AddSqliteEntityModelCreatingHandlers()
            .AddDbContextFactory<ManagementElsaDbContext>((_, builder) => builder.UseElsaSqlite(typeof(ManagementDbContextFactory).Assembly, $"Data Source={databasePath}").EnableServiceProviderCaching(false))
            .Decorate<IDbContextFactory<ManagementElsaDbContext>, TenantAwareDbContextFactory<ManagementElsaDbContext>>()
            .AddScoped<EntityStore<ManagementElsaDbContext, WorkflowDefinition>>()
            .BuildServiceProvider();

        try
        {
            await using (var dbContext = await services.GetRequiredService<IDbContextFactory<ManagementElsaDbContext>>().CreateDbContextAsync())
                await dbContext.Database.EnsureCreatedAsync();

            using var scope = services.CreateScope();
            var store = new EFCoreWorkflowDefinitionStore(
                scope.ServiceProvider.GetRequiredService<EntityStore<ManagementElsaDbContext, WorkflowDefinition>>(),
                serializer,
                NullLogger<EFCoreWorkflowDefinitionStore>.Instance);
            var shared = Definition("shared-v5", Tenant.AgnosticTenantId, published: true);
            shared.Version = 5;
            shared.CreatedAt = DateTimeOffset.UnixEpoch;
            var own = Definition("own-v2", "tenant-a", published: true);
            own.Version = 2;
            own.CreatedAt = DateTimeOffset.UnixEpoch.AddDays(1);
            using (SharedTenantWriteScope.Enter<WorkflowDefinition>())
                await store.SaveAsync(shared);
            using (tenantAccessor.PushContext(new Tenant { Id = "tenant-a", Name = "tenant-a" }))
                await store.SaveAsync(own);

            using (tenantAccessor.PushContext(new Tenant { Id = "tenant-a", Name = "tenant-a" }))
            {
                var publisher = CreatePublisher(store, tenantAccessor);
                var draft = await publisher.GetDraftAsync("definition", VersionOptions.Latest);
                Assert.NotNull(draft);
                Assert.Equal("tenant-a", draft.TenantId);
                Assert.Equal("own-v2", draft.Name);
                Assert.Equal(6, draft.Version);
                draft.Name = "Next draft";
                var saved = await publisher.SaveDraftAsync(draft);
                Assert.Equal("tenant-a", saved.TenantId);
                Assert.Equal(6, saved.Version);

                var retracted = await publisher.RetractAsync("definition");
                Assert.NotNull(retracted);
                Assert.Equal("own-v2", retracted.Id);
            }

            var savedShared = await store.FindAsync(new WorkflowDefinitionFilter { Id = "shared-v5", TenantAgnostic = true });
            var savedOwn = await store.FindAsync(new WorkflowDefinitionFilter { Id = "own-v2", TenantAgnostic = true });
            Assert.NotNull(savedShared);
            Assert.NotNull(savedOwn);
            Assert.True(savedShared.IsPublished);
            Assert.True(savedShared.IsLatest);
            Assert.False(savedOwn.IsPublished);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (File.Exists(databasePath))
                File.Delete(databasePath);
        }
    }

    private static WorkflowDefinitionPublisher CreatePublisher(EFCoreWorkflowDefinitionStore store, ITenantAccessor tenantAccessor)
    {
        var root = new Sequence { Id = "root" };
        var workflow = new Workflow(root);
        var node = new ActivityNode(root, "Root");
        var graph = new WorkflowGraph(workflow, node, [node]);
        var definitions = Substitute.For<IWorkflowDefinitionService>();
        definitions.MaterializeWorkflowAsync(Arg.Any<WorkflowDefinition>(), Arg.Any<CancellationToken>()).Returns(graph);
        var validator = Substitute.For<IWorkflowValidator>();
        validator.ValidateAsync(Arg.Any<Workflow>(), Arg.Any<CancellationToken>()).Returns([]);
        var activitySerializer = Substitute.For<IActivitySerializer>();
        activitySerializer.Serialize(Arg.Any<object>()).Returns(call => call.Arg<object>() is WorkflowDefinition definition ? definition.Id : "{}");
        return new(definitions, store, validator, Substitute.For<IIdentityGenerator>(), activitySerializer,
            Substitute.For<IMediator>(), Substitute.For<ISystemClock>(),
            Microsoft.Extensions.Options.Options.Create(new ManagementOptions()), tenantAccessor);
    }

    private static WorkflowDefinition Definition(string id, string tenantId, bool published) => new()
    {
        Id = id,
        DefinitionId = "definition",
        TenantId = tenantId,
        Version = 1,
        IsPublished = published,
        IsLatest = true,
        Name = id,
        MaterializerName = "Json",
        StringData = "{}"
    };
}
