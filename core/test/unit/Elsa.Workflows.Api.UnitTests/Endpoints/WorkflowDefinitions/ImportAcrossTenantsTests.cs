using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Elsa.Common.Multitenancy;
using Elsa.Common.Services;
using Elsa.Extensions;
using Elsa.Testing.Shared.Authorization;
using Elsa.Testing.Shared.Multitenancy;
using Elsa.UnitTests.Shared;
using Elsa.Workflows.Api.Features;
using Elsa.Workflows.Management;
using Elsa.Workflows.Management.Entities;
using Elsa.Workflows.Management.Filters;
using Elsa.Workflows.Management.Models;
using Elsa.Workflows.Management.Stores;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Workflows.Api.UnitTests.Endpoints.WorkflowDefinitions;

/// <summary>
/// Importing the same exported JSON from the workflow list into a second tenant must create that tenant's own
/// definition and leave the first tenant's definition unchanged.
/// </summary>
[Collection(nameof(FastEndpointsCollection))]
public class ImportAcrossTenantsTests : IAsyncLifetime
{
    private const string WritePermission = "workflows/definitions:write";
    private const string ExportedVersionId = "exported-version-id";
    private const string ExportedDefinitionId = "exported-definition-id";
    private const string TenantA = "tenant-a";
    private const string TenantB = "tenant-b";

    private readonly TestTenantAccessor _tenantAccessor = new();
    private readonly MemoryWorkflowDefinitionStore _store;
    private AuthorizationTestHost _host = null!;

    public ImportAcrossTenantsTests()
    {
        _store = new MemoryWorkflowDefinitionStore(new MemoryStore<WorkflowDefinition>(), _tenantAccessor);
    }

    public async Task InitializeAsync()
    {
        _host = await AuthorizationTestHost.StartAsync<WorkflowsApiFeature>(
            type => type.Namespace is "Elsa.Workflows.Api.Endpoints.WorkflowDefinitions.Import"
                or "Elsa.Workflows.Api.Endpoints.WorkflowDefinitions.ImportFiles",
            services =>
            {
                services.AddElsa(elsa => elsa.UseWorkflowsApi());
                services.AddSingleton<ITenantAccessor>(_tenantAccessor);
                services.AddSingleton<IWorkflowDefinitionStore>(_store);
            });
    }

    public async Task DisposeAsync()
    {
        FastEndpointsResolver.Reset();
        await _host.DisposeAsync();
    }

    [Fact(DisplayName = "POST /workflow-definitions/import into a second tenant keeps the first tenant's definition")]
    public async Task ImportJson_IntoSecondTenant_CreatesIndependentDefinition()
    {
        using var first = await ImportJsonAsync(TenantA);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);

        var tenantABefore = await SnapshotAsync(TenantA);
        Assert.Equal(ExportedVersionId, tenantABefore.Id);
        Assert.Equal(ExportedDefinitionId, tenantABefore.DefinitionId);

        using var second = await ImportJsonAsync(TenantB);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);

        await AssertIndependentDefinitionsAsync(tenantABefore);
    }

    [Fact(DisplayName = "POST /workflow-definitions/import-files into a second tenant keeps the first tenant's definition")]
    public async Task ImportFiles_IntoSecondTenant_CreatesIndependentDefinition()
    {
        using var first = await ImportFilesAsync(TenantA);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        var firstBody = await first.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(1, firstBody.GetProperty("count").GetInt32());

        var tenantABefore = await SnapshotAsync(TenantA);
        Assert.Equal(ExportedVersionId, tenantABefore.Id);
        Assert.Equal(ExportedDefinitionId, tenantABefore.DefinitionId);

        using var second = await ImportFilesAsync(TenantB);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        var secondBody = await second.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(1, secondBody.GetProperty("count").GetInt32());

        await AssertIndependentDefinitionsAsync(tenantABefore);
    }

    private async Task AssertIndependentDefinitionsAsync(DefinitionSnapshot tenantABefore)
    {
        var tenantAAfter = Assert.Single(await ListVisibleAsync(TenantA));
        Assert.Equal(tenantABefore, Snapshot(tenantAAfter));

        var tenantB = Assert.Single(await ListVisibleAsync(TenantB));
        Assert.Equal(ExportedDefinitionId, tenantB.DefinitionId);
        Assert.NotEqual(ExportedVersionId, tenantB.Id);
        Assert.Equal(TenantB, tenantB.TenantId);
        Assert.Equal("Imported", tenantB.Name);

        using (_tenantAccessor.PushContext(new Tenant { Id = TenantA, Name = TenantA }))
        {
            Assert.Null(await _store.FindAsync(new WorkflowDefinitionFilter { Id = tenantB.Id }));
        }
    }

    private async Task<HttpResponseMessage> ImportJsonAsync(string tenantId)
    {
        using (_tenantAccessor.PushContext(new Tenant { Id = tenantId, Name = tenantId }))
        {
            return await _host.SendAsync(HttpMethod.Post, "/workflow-definitions/import", WritePermission,
                content: JsonContent.Create(CreateModel()));
        }
    }

    private async Task<HttpResponseMessage> ImportFilesAsync(string tenantId)
    {
        var json = JsonSerializer.Serialize(CreateModel(), new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        });
        var file = new ByteArrayContent(Encoding.UTF8.GetBytes(json));
        file.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        using var content = new MultipartFormDataContent();
        content.Add(file, "files", "workflow.json");

        using (_tenantAccessor.PushContext(new Tenant { Id = tenantId, Name = tenantId }))
        {
            return await _host.SendAsync(HttpMethod.Post, "/workflow-definitions/import-files", WritePermission, content: content);
        }
    }

    private async Task<DefinitionSnapshot> SnapshotAsync(string tenantId)
    {
        return Snapshot(Assert.Single(await ListVisibleAsync(tenantId)));
    }

    private async Task<List<WorkflowDefinition>> ListVisibleAsync(string tenantId)
    {
        using (_tenantAccessor.PushContext(new Tenant { Id = tenantId, Name = tenantId }))
        {
            return (await _store.FindManyAsync(new WorkflowDefinitionFilter())).ToList();
        }
    }

    private static WorkflowDefinitionModel CreateModel() => new()
    {
        Id = ExportedVersionId,
        DefinitionId = ExportedDefinitionId,
        Name = "Imported",
        Version = 1,
        IsLatest = true
    };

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
