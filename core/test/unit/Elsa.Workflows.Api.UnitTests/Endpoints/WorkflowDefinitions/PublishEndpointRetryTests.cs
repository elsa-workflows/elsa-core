using System.Net;
using System.Net.Http.Json;
using Elsa.Common.Entities;
using Elsa.Common.Services;
using Elsa.Testing.Shared.Authorization;
using Elsa.UnitTests.Shared;
using Elsa.Extensions;
using Elsa.Workflows.Activities;
using Elsa.Workflows.Api.Features;
using Elsa.Workflows.Management;
using Elsa.Workflows.Management.Entities;
using Elsa.Workflows.Management.Filters;
using Elsa.Workflows.Management.Materializers;
using Elsa.Workflows.Management.Stores;
using Elsa.Workflows.Runtime;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace Elsa.Workflows.Api.UnitTests.Endpoints.WorkflowDefinitions;

/// <summary>
/// Characterises the publish endpoint's retry behavior: republishing an already-published definition does not publish again, but still
/// reconciles the per-tenant copies of its triggers, so a tenant whose fan-out failed during the original publish is repaired.
/// </summary>
[Collection(nameof(FastEndpointsCollection))]
public class PublishEndpointRetryTests : IAsyncLifetime
{
    private const string Permission = "workflows/definitions:write,workflows/definitions:delete,workflows/definitions/versions:delete,workflows/definitions/versions:revert,workflows/definitions:publish,workflows/definitions:retract";
    private const string DefinitionId = "retry-definition";
    private readonly LatestFirstStore _store = new();
    private readonly ITriggerIndexer _triggerIndexer = Substitute.For<ITriggerIndexer>();
    private AuthorizationTestHost _host = null!;

    public async Task InitializeAsync()
    {
        _host = await AuthorizationTestHost.StartAsync<WorkflowsApiFeature>(
            type => type.Namespace?.StartsWith("Elsa.Workflows.Api.Endpoints.WorkflowDefinitions.", StringComparison.Ordinal) == true,
            services =>
            {
                services.AddElsa(elsa => elsa.UseWorkflowsApi());
                services.AddSingleton<IWorkflowDefinitionStore>(_store);
                services.AddSingleton(_triggerIndexer);
            });
    }

    public async Task DisposeAsync()
    {
        FastEndpointsResolver.Reset();
        await _host.DisposeAsync();
    }

    [Fact(DisplayName = "Republishing an already-published definition reconciles its triggers without publishing again")]
    public async Task RepublishAlreadyPublished_RunsTriggerReconciliationWithoutRepublishing()
    {
        await SeedAsync(published: true);

        using var response = await _host.SendAsync(HttpMethod.Post, $"/workflow-definitions/{DefinitionId}/publish", Permission, content: JsonContent.Create(new { }));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        await _triggerIndexer.Received(1).IndexTriggersAsync(Arg.Any<Workflow>(), Arg.Any<CancellationToken>());
        await _triggerIndexer.DidNotReceive().IndexTriggersAsync(Arg.Any<WorkflowDefinition>(), Arg.Any<CancellationToken>());
    }

    [Fact(DisplayName = "Publishing a draft publishes it and does not run the retry reconciliation of the workflow overload")]
    public async Task PublishDraft_PublishesThroughTheDefinitionOverload()
    {
        await SeedAsync(published: false);

        using var response = await _host.SendAsync(HttpMethod.Post, $"/workflow-definitions/{DefinitionId}/publish", Permission, content: JsonContent.Create(new { }));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        await _triggerIndexer.Received(1).IndexTriggersAsync(Arg.Any<WorkflowDefinition>(), Arg.Any<CancellationToken>());
        await _triggerIndexer.DidNotReceive().IndexTriggersAsync(Arg.Any<Workflow>(), Arg.Any<CancellationToken>());
    }

    private Task SeedAsync(bool published) => _store.SaveAsync(new WorkflowDefinition
    {
        Id = $"{DefinitionId}-v1",
        DefinitionId = DefinitionId,
        Name = DefinitionId,
        Version = 1,
        IsLatest = true,
        IsPublished = published,
        MaterializerName = JsonWorkflowMaterializer.MaterializerName,
        StringData = """{"type":"Elsa.Sequence","activities":[]}"""
    });

    private sealed class LatestFirstStore() : MemoryWorkflowDefinitionStore(new MemoryStore<WorkflowDefinition>()), IWorkflowDefinitionStore
    {
        Task<WorkflowDefinition?> IWorkflowDefinitionStore.FindAsync(WorkflowDefinitionFilter filter, CancellationToken cancellationToken) =>
            FindAsync(filter, new WorkflowDefinitionOrder<int>(definition => definition.Version, OrderDirection.Descending), cancellationToken);
    }
}
