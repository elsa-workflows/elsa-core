using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Elsa.Common.Services;
using Elsa.Extensions;
using Elsa.Testing.Shared.Authorization;
using Elsa.UnitTests.Shared;
using Elsa.Workflows.Api.Features;
using Elsa.Workflows.Management;
using Elsa.Workflows.Management.Entities;
using Elsa.Workflows.Management.Models;
using Elsa.Workflows.Management.Stores;
using Elsa.Workflows.Models;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Workflows.Api.UnitTests.Endpoints.WorkflowDefinitions;

[Collection(nameof(FastEndpointsCollection))]
public class WorkflowPublicationValidationErrorTests : IAsyncLifetime
{
    private const string Path = "/workflow-definitions";
    private const string WritePermission = "workflows/definitions:write";
    private const string PublishPermission = "workflows/definitions:publish";
    private const string ActivityId = "http-endpoint";
    private readonly MemoryWorkflowDefinitionStore _store = new(new MemoryStore<WorkflowDefinition>());
    private AuthorizationTestHost _host = null!;

    public async Task InitializeAsync()
    {
        _host = await AuthorizationTestHost.StartAsync<WorkflowsApiFeature>(
            type => type.Namespace is "Elsa.Workflows.Api.Endpoints.WorkflowDefinitions.Post"
                or "Elsa.Workflows.Api.Endpoints.WorkflowDefinitions.Publish",
            services =>
            {
                services.AddElsa(elsa => elsa.UseWorkflowsApi());
                services.AddSingleton<IWorkflowDefinitionStore>(_store);
                services.AddSingleton<IWorkflowDiagnosticProvider, BlockingDiagnosticProvider>();
            });
    }

    public async Task DisposeAsync()
    {
        FastEndpointsResolver.Reset();
        await _host.DisposeAsync();
    }

    [Fact]
    public async Task SaveAndPublishKeepsGeneralErrorsAndAddsStructuredValidationErrors()
    {
        using var fieldError = await _host.SendAsync(HttpMethod.Post, Path, $"{WritePermission},{PublishPermission}",
            content: JsonContent.Create(new { model = new { name = "" }, publish = true }));
        using var response = await _host.SendAsync(HttpMethod.Post, Path, $"{WritePermission},{PublishPermission}",
            content: JsonContent.Create(new { model = new { name = "Broken publish" }, publish = true }));

        Assert.Equal(fieldError.Content.Headers.ContentType?.MediaType, response.Content.Headers.ContentType?.MediaType);
        var fieldBody = await fieldError.Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(fieldBody.TryGetProperty("validationErrors", out _));
        Assert.NotEmpty(fieldBody.GetProperty("errors").GetProperty("name").EnumerateArray());

        await AssertPublicationProblemAsync(response);
        Assert.DoesNotContain(await _store.FindManyAsync(new()), definition => definition.Name == "Broken publish");
    }

    [Fact]
    public async Task PublishKeepsGeneralErrorsAndAddsStructuredValidationErrors()
    {
        using var create = await _host.SendAsync(HttpMethod.Post, Path, WritePermission,
            content: JsonContent.Create(new { model = new { name = "Draft" } }));
        Assert.Equal(HttpStatusCode.OK, create.StatusCode);
        var draft = Assert.Single(await _store.FindManyAsync(new()), definition => definition.Name == "Draft");

        using var response = await _host.SendAsync(HttpMethod.Post, $"{Path}/{draft.DefinitionId}/publish", PublishPermission,
            content: JsonContent.Create(new { }));

        await AssertPublicationProblemAsync(response);
        var stored = Assert.Single(await _store.FindManyAsync(new()), definition => definition.DefinitionId == draft.DefinitionId);
        Assert.False(stored.IsPublished);
        Assert.Equal(draft.Version, stored.Version);
    }

    private static async Task AssertPublicationProblemAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);

        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(400, body.GetProperty("statusCode").GetInt32());
        Assert.Equal("One or more errors occurred!", body.GetProperty("message").GetString());

        var errors = Assert.Single(body.GetProperty("errors").EnumerateObject());
        Assert.Equal("generalErrors", errors.Name);
        Assert.Equal(
            new[] { "Trigger should have a payload", "Workflow name is duplicated.", "Review this workflow." },
            errors.Value.EnumerateArray().Select(item => item.GetString()).ToArray());

        var validationErrors = body.GetProperty("validationErrors").EnumerateArray().ToArray();
        Assert.Equal(3, validationErrors.Length);
        AssertDiagnostic(validationErrors[0], "Trigger should have a payload", ActivityId, "trigger.missing-payload");
        AssertDiagnostic(validationErrors[1], "Workflow name is duplicated.", null, null);
        AssertDiagnostic(validationErrors[2], "Review this workflow.", ActivityId, "test.warning");
    }

    private static void AssertDiagnostic(JsonElement diagnostic, string message, string? activityId, string? code)
    {
        Assert.Equal(["message", "activityId", "code"], diagnostic.EnumerateObject().Select(property => property.Name).ToArray());
        Assert.Equal(message, diagnostic.GetProperty("message").GetString());
        Assert.Equal(activityId, diagnostic.GetProperty("activityId").GetString());
        Assert.Equal(code, diagnostic.GetProperty("code").GetString());
    }

    private sealed class BlockingDiagnosticProvider : IWorkflowDiagnosticProvider
    {
        public IEnumerable<WorkflowValidationError> GetDiagnostics(WorkflowGraph graph) =>
        [
            new("Trigger should have a payload", ActivityId) { Code = "trigger.missing-payload" },
            new("Workflow name is duplicated."),
            new("Review this workflow.", ActivityId) { Code = "test.warning", IsWarning = true }
        ];
    }
}
