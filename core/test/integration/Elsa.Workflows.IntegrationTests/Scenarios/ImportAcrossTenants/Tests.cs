using Elsa.Common.Multitenancy;
using Elsa.Extensions;
using Elsa.Persistence.EFCore.Extensions;
using Elsa.Persistence.EFCore.Modules.Management;
using Elsa.Tenants.Options;
using Elsa.Testing.Shared;
using Elsa.Workflows.Activities;
using Elsa.Workflows.Management;
using Elsa.Workflows.Management.Entities;
using Elsa.Workflows.Management.Filters;
using Elsa.Workflows.Management.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit.Abstractions;

namespace Elsa.Workflows.IntegrationTests.Scenarios.ImportAcrossTenants;

/// <summary>
/// Importing the same exported workflow into a second tenant through the list-import request
/// (<c>IWorkflowDefinitionImporter.ImportAsync</c> with <c>Publish = false</c>) must succeed and
/// leave the first tenant's definition unchanged.
/// </summary>
public class Tests(ITestOutputHelper testOutputHelper)
{
    private const string ExportedVersionId = "exported-version-id";
    private const string ExportedDefinitionId = "exported-definition-id";
    private const string TenantA = "tenant-a";
    private const string TenantB = "tenant-b";

    [Theory(DisplayName = "Importing the same JSON into a second tenant creates an independent definition")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ImportingTheSameJsonIntoASecondTenant_CreatesAnIndependentDefinition(bool entityFrameworkCore)
    {
        var databasePath = Path.Join(Path.GetTempPath(), $"elsa-import-across-tenants-{Guid.NewGuid():N}.db");
        var connectionString = $"Data Source={databasePath};Default Timeout=30;Pooling=False";

        try
        {
            await using var services = (ServiceProvider)new TestApplicationBuilder(testOutputHelper)
                .ConfigureServices(s => s.Configure<TenantsOptions>(options => options.IsEnabled = true))
                .ConfigureElsa(elsa =>
                {
                    if (!entityFrameworkCore)
                    {
                        return;
                    }

                    elsa.UseWorkflowManagement(management => management.UseWorkflowDefinitions(definitions =>
                        definitions.UseEntityFrameworkCore(persistence => persistence.UseSqlite(connectionString))));
                })
                .Build();

            var tenantAccessor = services.GetRequiredService<ITenantAccessor>();

            if (entityFrameworkCore)
            {
                await using var dbContext = await services.GetRequiredService<IDbContextFactory<ManagementElsaDbContext>>().CreateDbContextAsync();
                await dbContext.Database.EnsureCreatedAsync();
            }

            var first = await ImportAsync(services, tenantAccessor, TenantA);
            Assert.True(first.Succeeded);
            Assert.Empty(first.ValidationErrors);

            var tenantABefore = Snapshot(Assert.Single(await ListVisibleAsync(services, tenantAccessor, TenantA)));
            Assert.Equal(ExportedVersionId, tenantABefore.Id);
            Assert.Equal(ExportedDefinitionId, tenantABefore.DefinitionId);
            Assert.Equal(TenantA, tenantABefore.TenantId);

            var second = await ImportAsync(services, tenantAccessor, TenantB);
            Assert.True(second.Succeeded);
            Assert.Empty(second.ValidationErrors);

            var tenantAAfter = Assert.Single(await ListVisibleAsync(services, tenantAccessor, TenantA));
            Assert.Equal(tenantABefore, Snapshot(tenantAAfter));

            var tenantB = Assert.Single(await ListVisibleAsync(services, tenantAccessor, TenantB));
            Assert.Equal(ExportedDefinitionId, tenantB.DefinitionId);
            Assert.NotEqual(ExportedVersionId, tenantB.Id);
            Assert.Equal(TenantB, tenantB.TenantId);
            Assert.Equal("Imported", tenantB.Name);

            using (tenantAccessor.PushContext(new Tenant { Id = TenantA, Name = TenantA }))
            {
                using var scope = services.CreateScope();
                var store = scope.ServiceProvider.GetRequiredService<IWorkflowDefinitionStore>();
                Assert.Null(await store.FindAsync(new WorkflowDefinitionFilter { Id = tenantB.Id }));
            }
        }
        finally
        {
            if (File.Exists(databasePath))
            {
                File.Delete(databasePath);
            }
        }
    }

    private static async Task<ImportWorkflowResult> ImportAsync(IServiceProvider services, ITenantAccessor tenantAccessor, string tenantId)
    {
        using (tenantAccessor.PushContext(new Tenant { Id = tenantId, Name = tenantId }))
        {
            using var scope = services.CreateScope();
            var importer = scope.ServiceProvider.GetRequiredService<IWorkflowDefinitionImporter>();
            return await importer.ImportAsync(new SaveWorkflowDefinitionRequest
            {
                Model = new WorkflowDefinitionModel
                {
                    Id = ExportedVersionId,
                    DefinitionId = ExportedDefinitionId,
                    Name = "Imported",
                    Version = 1,
                    IsLatest = true,
                    Root = new Sequence()
                },
                Publish = false
            });
        }
    }

    private static async Task<List<WorkflowDefinition>> ListVisibleAsync(IServiceProvider services, ITenantAccessor tenantAccessor, string tenantId)
    {
        using (tenantAccessor.PushContext(new Tenant { Id = tenantId, Name = tenantId }))
        {
            using var scope = services.CreateScope();
            var store = scope.ServiceProvider.GetRequiredService<IWorkflowDefinitionStore>();
            return (await store.FindManyAsync(new WorkflowDefinitionFilter())).ToList();
        }
    }

    private static DefinitionSnapshot Snapshot(WorkflowDefinition definition) => new(
        definition.Id,
        definition.DefinitionId,
        definition.TenantId,
        definition.Name,
        definition.Version,
        definition.IsLatest,
        definition.IsPublished,
        definition.StringData);

    private sealed record DefinitionSnapshot(
        string Id,
        string DefinitionId,
        string? TenantId,
        string? Name,
        int Version,
        bool IsLatest,
        bool IsPublished,
        string? StringData);
}
