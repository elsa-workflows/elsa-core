using System.Net;
using System.Net.Http.Json;
using Elsa.Common.Entities;
using Elsa.Common.Services;
using Elsa.Extensions;
using Elsa.Testing.Shared.Authorization;
using Elsa.UnitTests.Shared;
using Elsa.Workflows.Api.Features;
using Elsa.Workflows.Management;
using Elsa.Workflows.Management.Entities;
using Elsa.Workflows.Management.Filters;
using Elsa.Workflows.Management.Materializers;
using Elsa.Workflows.Management.Options;
using Elsa.Workflows.Management.Stores;
using Elsa.Workflows.State;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Workflows.Api.UnitTests.Endpoints.WorkflowDefinitions;

[Collection(nameof(FastEndpointsCollection))]
public class WorkflowDefinitionMutationAuthorizationTests : IAsyncLifetime
{
    private const string Permission = "workflows/definitions:write,workflows/definitions:delete,workflows/definitions/versions:delete,workflows/definitions/versions:revert,workflows/definitions:publish,workflows/definitions:retract";
    private readonly LatestFirstStore _store = new();
    private readonly MemoryWorkflowInstanceStore _instances = new(new MemoryStore<WorkflowInstance>());
    private AuthorizationTestHost _host = null!;
    private ManagementOptions _managementOptions = null!;

    public async Task InitializeAsync()
    {
        _host = await AuthorizationTestHost.StartAsync<WorkflowsApiFeature>(
            type => type.Namespace?.StartsWith("Elsa.Workflows.Api.Endpoints.WorkflowDefinitions.", StringComparison.Ordinal) == true,
            services =>
            {
                services.AddElsa(elsa => elsa.UseWorkflowsApi());
                services.AddSingleton<IWorkflowDefinitionStore>(_store);
                services.AddSingleton<IWorkflowInstanceStore>(_instances);
                services.PostConfigure<ManagementOptions>(options => _managementOptions = options);
            });
    }

    public async Task DisposeAsync()
    {
        FastEndpointsResolver.Reset();
        await _host.DisposeAsync();
    }

    [Theory]
    [InlineData("delete-definition", false)]
    [InlineData("delete-version", true)]
    [InlineData("publish", false)]
    [InlineData("retract", true)]
    public async Task MixedBatchRefusesEveryMutation(string operation, bool isSystem)
    {
        await SeedAsync("first", "first-id", published: operation == "retract");
        await SeedAsync("second", "second-id", published: operation == "retract", isSystem: isSystem, isReadonly: !isSystem);

        using var response = await SendBulkAsync(operation, "first", "second");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        var definitions = (await _store.FindManyAsync(new())).ToList();
        Assert.Equal(2, definitions.Count);
        Assert.All(definitions, definition => Assert.Equal(operation == "retract", definition.IsPublished));
    }

    [Theory]
    [InlineData("delete-definition")]
    [InlineData("delete-version")]
    [InlineData("publish")]
    [InlineData("retract")]
    public async Task AllowedBatchCompletes(string operation)
    {
        await SeedAsync("first", "first-id", published: operation == "retract");

        using var response = await SendBulkAsync(operation, "first");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var definitions = (await _store.FindManyAsync(new())).ToList();
        if (operation.StartsWith("delete", StringComparison.Ordinal))
            Assert.Empty(definitions);
        else
            Assert.Equal(operation == "publish", Assert.Single(definitions).IsPublished);
    }

    [Fact]
    public async Task ReadOnlyModeForbidsBulkMutation()
    {
        _managementOptions.IsReadOnlyMode = true;
        await SeedAsync("first", "first-id");

        using var response = await SendBulkAsync("delete-definition", "first");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Single(await _store.FindManyAsync(new()));
    }

    [Theory]
    [InlineData("/workflow-definition-versions/protected")]
    [InlineData("/workflow-definitions/first/version/2")]
    [InlineData("/workflow-definitions/first")]
    public async Task ProtectedVersionCannotBeDeleted(string path)
    {
        await SeedAsync("first", "protected", isSystem: true, version: 2);
        await SeedAsync("first", "historical", version: 1, isLatest: false);

        using var response = await _host.SendAsync(HttpMethod.Delete, path, Permission);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(2, (await _store.FindManyAsync(new())).Count());
    }

    [Theory]
    [InlineData("by-id")]
    [InlineData("by-version")]
    [InlineData("bulk")]
    public async Task DeletingOneWorkflowVersionPreservesOtherVersions(string route)
    {
        await SeedAsync("first", "v1", version: 1, isLatest: false);
        await SeedAsync("first", "v2", version: 2, isLatest: false);
        await SeedAsync("first", "v3", version: 3);

        using var response = route switch
        {
            "by-id" => await _host.SendAsync(HttpMethod.Delete, "/workflow-definition-versions/v2", Permission),
            "by-version" => await _host.SendAsync(HttpMethod.Delete, "/workflow-definitions/first/version/2", Permission),
            _ => await _host.SendAsync(HttpMethod.Post, "/bulk-actions/delete/workflow-definitions/by-id", Permission,
                content: JsonContent.Create(new { ids = new[] { "v2" } }))
        };

        Assert.Equal(route == "by-id" ? HttpStatusCode.NoContent : HttpStatusCode.OK, response.StatusCode);
        var definitions = (await _store.FindManyAsync(new())).OrderBy(definition => definition.Version).ToArray();
        Assert.Equal(new[] { "v1", "v3" }, definitions.Select(definition => definition.Id));
        Assert.Equal("v3", Assert.Single(definitions, definition => definition.IsLatest).Id);
    }

    [Fact]
    public async Task BulkVersionDeletionRemovesOnlyInstancesOfSelectedVersions()
    {
        await SeedAsync("workflow", "version-1", version: 1, isLatest: false);
        await SeedAsync("workflow", "version-2", version: 2);
        await SeedInstanceAsync("instance-1", "version-1", 1);
        await SeedInstanceAsync("instance-2", "version-2", 2);

        using var response = await _host.SendAsync(HttpMethod.Post, "/bulk-actions/delete/workflow-definitions/by-id", Permission,
            content: JsonContent.Create(new { ids = new[] { "version-1" } }));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("instance-2", Assert.Single(await _instances.FindManyAsync(new())).Id);
    }

    [Fact]
    public async Task MutationOfASharedDefinitionRequiresOwnershipBeforeCleanup()
    {
        await SeedAsync("workflow", "version-1", tenantId: "*");
        await SeedInstanceAsync("instance-1", "version-1", 1);

        using var response = await _host.SendAsync(HttpMethod.Delete, "/workflow-definitions/workflow", Permission);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Single(await _store.FindManyAsync(new()));
        Assert.Single(await _instances.FindManyAsync(new()));
    }

    [Fact]
    public async Task DeletingAnOlderVersionKeepsTheExistingProtectedLatestVersion()
    {
        await SeedAsync("first", "historical", version: 1, isLatest: false);
        await SeedAsync("first", "latest", version: 2, isReadonly: true);

        using var response = await _host.SendAsync(HttpMethod.Delete, "/workflow-definition-versions/historical", Permission);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        var latest = Assert.Single(await _store.FindManyAsync(new()));
        Assert.Equal("latest", latest.Id);
        Assert.True(latest.IsLatest);
        Assert.True(latest.IsReadonly);
    }

    [Fact]
    public async Task DeletingThePublishedVersionKeepsTheNewerDraft()
    {
        await SeedAsync("first", "published", published: true, version: 1, isLatest: false);
        await SeedAsync("first", "draft", version: 2);

        using var response = await _host.SendAsync(HttpMethod.Delete, "/workflow-definition-versions/published", Permission);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        var draft = Assert.Single(await _store.FindManyAsync(new()));
        Assert.Equal("draft", draft.Id);
        Assert.True(draft.IsLatest);
        Assert.False(draft.IsPublished);
    }

    [Theory]
    [InlineData("/workflow-definition-versions/latest")]
    [InlineData("/workflow-definitions/first/version/2")]
    public async Task VersionDeletionCannotPromoteProtectedHistoricalVersion(string path)
    {
        await SeedAsync("first", "historical", version: 1, isLatest: false, isReadonly: true);
        await SeedAsync("first", "latest", version: 2);

        using var response = await _host.SendAsync(HttpMethod.Delete, path, Permission);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        var definitions = (await _store.FindManyAsync(new())).ToList();
        Assert.Equal("latest", Assert.Single(definitions, definition => definition.IsLatest).Id);
        Assert.Equal(2, definitions.Count);
    }

    [Fact]
    public async Task RevertCannotUnmarkProtectedLatestVersion()
    {
        await SeedAsync("first", "historical", version: 1, isLatest: false);
        await SeedAsync("first", "latest", version: 2, isReadonly: true);

        using var response = await _host.SendAsync(HttpMethod.Post, "/workflow-definitions/first/revert/1", Permission);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        var definitions = (await _store.FindManyAsync(new())).ToList();
        Assert.Equal("latest", Assert.Single(definitions, definition => definition.IsLatest).Id);
        Assert.Equal(2, definitions.Count);
    }

    [Fact]
    public async Task BulkPublishCannotUnpublishProtectedVersionOfTheSameDefinition()
    {
        await SeedAsync("first", "published", published: true, version: 1, isLatest: false, isSystem: true);
        await SeedAsync("first", "draft", version: 2);

        using var response = await SendBulkAsync("publish", "first");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        var definitions = (await _store.FindManyAsync(new())).ToList();
        Assert.Equal("published", Assert.Single(definitions, definition => definition.IsPublished).Id);
        Assert.Equal("draft", Assert.Single(definitions, definition => definition.IsLatest).Id);
    }

    [Theory]
    [InlineData(false, HttpStatusCode.OK)]
    [InlineData(true, HttpStatusCode.Forbidden)]
    public async Task RetractTargetsThePublishedVersionWhenANewerDraftExists(bool isReadonly, HttpStatusCode expectedStatus)
    {
        await SeedAsync("first", "published", published: true, version: 1, isLatest: false, isReadonly: isReadonly);
        await SeedAsync("first", "draft", version: 2);

        using var response = await _host.SendAsync(HttpMethod.Post, "/workflow-definitions/first/retract", Permission,
            content: JsonContent.Create(new { }));

        Assert.Equal(expectedStatus, response.StatusCode);
        var definitions = (await _store.FindManyAsync(new())).ToList();
        Assert.Equal(2, definitions.Count);
        Assert.Equal("draft", Assert.Single(definitions, definition => definition.IsLatest).Id);
        Assert.Equal(isReadonly, Assert.Single(definitions, definition => definition.Id == "published").IsPublished);
    }

    [Fact]
    public async Task RetractReportsAnUnpublishedDefinitionWithoutChangingItsDraft()
    {
        await SeedAsync("first", "draft");

        using var response = await _host.SendAsync(HttpMethod.Post, "/workflow-definitions/first/retract", Permission,
            content: JsonContent.Create(new { }));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var draft = Assert.Single(await _store.FindManyAsync(new()));
        Assert.True(draft.IsLatest);
        Assert.False(draft.IsPublished);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RetractionReportsAConditionalWriteConflict(bool bulk)
    {
        await SeedAsync("first", "published", published: true);
        _store.RejectRetraction = true;

        using var response = bulk
            ? await SendBulkAsync("retract", "first")
            : await _host.SendAsync(HttpMethod.Post, "/workflow-definitions/first/retract", Permission, content: JsonContent.Create(new { }));

        Assert.Equal(bulk ? HttpStatusCode.OK : HttpStatusCode.Conflict, response.StatusCode);
        if (bulk)
        {
            using var body = await response.Content.ReadFromJsonAsync<System.Text.Json.JsonDocument>();
            Assert.Equal("first", Assert.Single(body!.RootElement.GetProperty("skipped").EnumerateArray()).GetString());
            Assert.Empty(body.RootElement.GetProperty("retracted").EnumerateArray());
        }

        Assert.True(Assert.Single(await _store.FindManyAsync(new())).IsPublished);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PublishRequestsCannotUnpublishProtectedVersionOfTheSameDefinition(bool saveInline)
    {
        await SeedAsync("first", "published", published: true, version: 1, isLatest: false, isSystem: true);
        await SeedAsync("first", "draft", version: 2);

        using var response = saveInline
            ? await _host.SendAsync(HttpMethod.Post, "/workflow-definitions", Permission,
                content: JsonContent.Create(new { model = new { definitionId = "first", name = "Changed" }, publish = true }))
            : await _host.SendAsync(HttpMethod.Post, "/workflow-definitions/first/publish", Permission, content: JsonContent.Create(new { }));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        var definitions = (await _store.FindManyAsync(new())).ToList();
        Assert.Equal("published", Assert.Single(definitions, definition => definition.IsPublished).Id);
        var draft = Assert.Single(definitions, definition => definition.IsLatest);
        Assert.Equal("draft", draft.Id);
        Assert.Equal("first", draft.Name);
    }

    [Theory]
    [InlineData("single", false)]
    [InlineData("inline", false)]
    [InlineData("bulk", false)]
    [InlineData("single", true)]
    [InlineData("inline", true)]
    [InlineData("bulk", true)]
    public async Task PublicationUsesAConditionalWriteForTheSelectedVersionSet(string route, bool rejected)
    {
        await SeedAsync("first", "published", published: true, version: 1, isLatest: false);
        await SeedAsync("first", "draft", version: 2);
        _store.RejectPublication = rejected;

        using var response = route switch
        {
            "inline" => await _host.SendAsync(HttpMethod.Post, "/workflow-definitions", Permission,
                content: JsonContent.Create(new { model = new { definitionId = "first", name = "Changed" }, publish = true })),
            "bulk" => await SendBulkAsync("publish", "first"),
            _ => await _host.SendAsync(HttpMethod.Post, "/workflow-definitions/first/publish", Permission, content: JsonContent.Create(new { }))
        };

        Assert.Equal(rejected && route != "bulk" ? HttpStatusCode.Conflict : HttpStatusCode.OK, response.StatusCode);
        if (rejected && route == "bulk")
        {
            using var body = await response.Content.ReadFromJsonAsync<System.Text.Json.JsonDocument>();
            Assert.Equal("first", Assert.Single(body!.RootElement.GetProperty("skipped").EnumerateArray()).GetString());
            Assert.Empty(body.RootElement.GetProperty("published").EnumerateArray());
        }

        var versions = (await _store.FindManyAsync(new())).ToArray();
        Assert.Equal(2, versions.Length);
        Assert.Equal("draft", Assert.Single(versions, version => version.IsLatest).Id);
        Assert.Equal(rejected ? "published" : "draft", Assert.Single(versions, version => version.IsPublished).Id);
    }

    [Theory(DisplayName = "Publishing the tenant's own version succeeds and leaves the shared * version published")]
    [InlineData("single")]
    [InlineData("inline")]
    [InlineData("bulk")]
    public async Task PublishingOwnVersionLeavesSharedVersionPublished(string route)
    {
        await SeedAsync("first", "shared", published: true, version: 3, tenantId: "*");
        await SeedAsync("first", "own", version: 1);

        using var response = await PublishAsync(route, "first");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var versions = (await _store.FindManyAsync(new())).ToDictionary(version => version.Id);
        Assert.True(versions["own"].IsPublished);
        Assert.True(versions["own"].IsLatest);
        Assert.True(versions["shared"].IsPublished);
        Assert.True(versions["shared"].IsLatest);
    }

    [Theory(DisplayName = "A tenant cannot publish a shared * version")]
    [InlineData("single")]
    [InlineData("inline")]
    [InlineData("bulk")]
    public async Task PublishingASharedVersionRequiresOwnership(string route)
    {
        await SeedAsync("first", "shared-published", published: true, version: 1, isLatest: false, tenantId: "*");
        await SeedAsync("first", "shared-draft", version: 2, tenantId: "*");

        using var response = await PublishAsync(route, "first");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        var versions = (await _store.FindManyAsync(new())).ToDictionary(version => version.Id);
        Assert.True(versions["shared-published"].IsPublished);
        Assert.False(versions["shared-draft"].IsPublished);
        Assert.True(versions["shared-draft"].IsLatest);
    }

    private async Task<HttpResponseMessage> PublishAsync(string route, string definitionId) => route switch
    {
        "inline" => await _host.SendAsync(HttpMethod.Post, "/workflow-definitions", Permission,
            content: JsonContent.Create(new { model = new { definitionId, name = "Changed" }, publish = true })),
        "bulk" => await SendBulkAsync("publish", definitionId),
        _ => await _host.SendAsync(HttpMethod.Post, $"/workflow-definitions/{definitionId}/publish", Permission, content: JsonContent.Create(new { }))
    };

    private Task<HttpResponseMessage> SendBulkAsync(string operation, params string[] ids)
    {
        var (path, content) = operation switch
        {
            "delete-definition" => ("/bulk-actions/delete/workflow-definitions/by-definition-id", JsonContent.Create(new { definitionIds = ids })),
            "delete-version" => ("/bulk-actions/delete/workflow-definitions/by-id", JsonContent.Create(new { ids = ids.Select(id => $"{id}-id") })),
            _ => ($"/bulk-actions/{operation}/workflow-definitions/by-definition-ids", JsonContent.Create(new { definitionIds = ids }))
        };

        return _host.SendAsync(HttpMethod.Post, path, Permission, content: content);
    }

    private Task SeedAsync(string definitionId, string id, bool published = false, int version = 1, bool isLatest = true,
        bool isSystem = false, bool isReadonly = false, string? tenantId = null) => _store.SaveAsync(new WorkflowDefinition
    {
        Id = id,
        DefinitionId = definitionId,
        TenantId = tenantId,
        Name = definitionId,
        Version = version,
        IsLatest = isLatest,
        IsPublished = published,
        IsSystem = isSystem,
        IsReadonly = isReadonly,
        MaterializerName = JsonWorkflowMaterializer.MaterializerName,
        StringData = """{"type":"Elsa.Sequence","activities":[]}"""
    });

    private ValueTask SeedInstanceAsync(string id, string versionId, int version) => _instances.AddAsync(new WorkflowInstance
    {
        Id = id,
        DefinitionId = "workflow",
        DefinitionVersionId = versionId,
        Version = version,
        Status = WorkflowStatus.Finished,
        WorkflowState = new WorkflowState { Id = id, DefinitionId = "workflow", DefinitionVersionId = versionId, DefinitionVersion = version }
    });

    private sealed class LatestFirstStore() : MemoryWorkflowDefinitionStore(new MemoryStore<WorkflowDefinition>()), IWorkflowDefinitionStore
    {
        public bool RejectRetraction { get; set; }
        public bool RejectPublication { get; set; }

        Task<WorkflowDefinition?> IWorkflowDefinitionStore.FindAsync(WorkflowDefinitionFilter filter, CancellationToken cancellationToken) =>
            FindAsync(filter, new WorkflowDefinitionOrder<int>(definition => definition.Version, OrderDirection.Descending), cancellationToken);

        Task<bool> IWorkflowDefinitionStore.TryRetractAsync(WorkflowDefinition expected, CancellationToken cancellationToken) =>
            RejectRetraction ? Task.FromResult(false) : TryRetractAsync(expected, cancellationToken);

        Task<bool> IWorkflowDefinitionStore.TryPublishAsync(WorkflowDefinition definition, Func<IReadOnlyCollection<WorkflowDefinition>, bool> matchesExpected,
            CancellationToken cancellationToken) => RejectPublication ? Task.FromResult(false) : TryPublishAsync(definition, matchesExpected, cancellationToken);
    }
}
