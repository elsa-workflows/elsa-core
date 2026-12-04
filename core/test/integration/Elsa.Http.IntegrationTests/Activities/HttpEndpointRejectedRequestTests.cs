using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Elsa.Extensions;
using Elsa.Http.IntegrationTests.Activities.Workflows;
using Elsa.Testing.Shared;
using Elsa.Workflows;
using Elsa.Workflows.Management;
using Elsa.Workflows.Management.Entities;
using Elsa.Workflows.Management.Filters;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Elsa.Http.IntegrationTests.Activities;

/// <summary>
/// A rejected HttpEndpoint request must answer with a generic error and must not leave a
/// suspended instance that has no bookmark.
/// </summary>
public class HttpEndpointRejectedRequestTests : IAsyncLifetime
{
    private WebApplication _app = null!;
    private HttpClient _client = null!;

    public async Task InitializeAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Services.AddElsa(elsa => elsa
            .UseWorkflowManagement()
            .UseWorkflowRuntime()
            .UseWorkflows()
            .UseHttp()
            .AddWorkflow<RejectedJsonFlowchartWorkflow>()
            .AddWorkflow<RejectedJsonSequenceWorkflow>()
            .AddWorkflow<RejectedRequestSizeWorkflow>()
            .AddWorkflow<RejectedFileSizeWorkflow>()
            .AddWorkflow<RejectedBlockedExtensionWorkflow>()
            .AddWorkflow<ExposedRequestTooLargeWorkflow>()
            .AddWorkflow<ResumedEndpointRejectedJsonWorkflow>());

        _app = builder.Build();
        _app.UseWorkflows();
        await _app.StartAsync();
        await _app.Services.PopulateRegistriesAsync();
        _client = _app.GetTestClient();
    }

    public async Task DisposeAsync()
    {
        _client.Dispose();
        await _app.DisposeAsync();
    }

    [Fact]
    public async Task MalformedJson_OnFlowchart_ReturnsGeneric400AndLeavesNoSuspendedInstance()
    {
        var response = await PostJsonAsync(RejectedRequestWorkflows.JsonFlowchartDefinitionId, "{ \"id\": ");

        await AssertGenericBadRequestAsync(response);
        await AssertNoSuspendedInstanceWithoutBookmarksAsync(RejectedRequestWorkflows.JsonFlowchartDefinitionId);
    }

    [Fact]
    public async Task MalformedJson_OnSequence_ReturnsGeneric400AndLeavesNoSuspendedInstance()
    {
        var response = await PostJsonAsync(RejectedRequestWorkflows.JsonSequenceDefinitionId, "{ \"id\": ");

        await AssertGenericBadRequestAsync(response);
        await AssertNoSuspendedInstanceWithoutBookmarksAsync(RejectedRequestWorkflows.JsonSequenceDefinitionId);
    }

    [Fact]
    public async Task MalformedJson_OnResumedEndpoint_Returns400AndKeepsTheBookmark()
    {
        var started = await PostJsonAsync(ResumedEndpointRejectedJsonWorkflow.StartPath, """{"id":1}""");
        Assert.DoesNotContain(RejectedRequestWorkflows.ContinuedMessage, await started.Content.ReadAsStringAsync());

        var before = await FindSingleInstanceAsync(ResumedEndpointRejectedJsonWorkflow.DefinitionId);
        Assert.Equal(WorkflowStatus.Running, before.Status);
        Assert.Equal(WorkflowSubStatus.Suspended, before.SubStatus);
        var bookmarkId = Assert.Single(before.WorkflowState.Bookmarks).Id;

        var rejected = await PostJsonAsync(ResumedEndpointRejectedJsonWorkflow.ResumePath, "{ \"id\": ");
        await AssertGenericBadRequestAsync(rejected);

        var after = await FindSingleInstanceAsync(ResumedEndpointRejectedJsonWorkflow.DefinitionId);
        Assert.Equal(before.Id, after.Id);
        Assert.Equal(WorkflowStatus.Running, after.Status);
        Assert.Equal(WorkflowSubStatus.Suspended, after.SubStatus);
        Assert.Equal(bookmarkId, Assert.Single(after.WorkflowState.Bookmarks).Id);
    }

    [Fact]
    public async Task ValidJson_ContinuesTheWorkflow()
    {
        var response = await PostJsonAsync(RejectedRequestWorkflows.JsonFlowchartDefinitionId, """{"id":1}""");
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains(RejectedRequestWorkflows.ContinuedMessage, body);
        await AssertNoSuspendedInstanceWithoutBookmarksAsync(RejectedRequestWorkflows.JsonFlowchartDefinitionId);
    }

    [Fact]
    public async Task DeclaredRequestTooLarge_Returns413AndLeavesNoSuspendedInstance()
    {
        using var content = new StringContent("0123456789", Encoding.UTF8, "text/plain");
        var response = await _client.PostAsync(WorkflowPath(RejectedRequestWorkflows.RequestSizeDefinitionId), content);

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        await AssertNoSuspendedInstanceWithoutBookmarksAsync(RejectedRequestWorkflows.RequestSizeDefinitionId);
    }

    [Fact]
    public async Task StreamingRequestTooLarge_Returns413AndLeavesNoSuspendedInstance()
    {
        using var content = new NoLengthStringContent("0123456789", "text/plain");
        var response = await _client.PostAsync(WorkflowPath(RejectedRequestWorkflows.RequestSizeDefinitionId), content);

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        await AssertNoSuspendedInstanceWithoutBookmarksAsync(RejectedRequestWorkflows.RequestSizeDefinitionId);
    }

    [Fact]
    public async Task FileTooLarge_Returns413AndLeavesNoSuspendedInstance()
    {
        using var content = new MultipartFormDataContent();
        var file = new ByteArrayContent(new byte[32]);
        file.Headers.ContentType = new MediaTypeHeaderValue("text/plain");
        content.Add(file, "file", "notes.txt");

        var response = await _client.PostAsync(WorkflowPath(RejectedRequestWorkflows.FileSizeDefinitionId), content);
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        Assert.DoesNotContain(RejectedRequestWorkflows.ContinuedMessage, body);
        await AssertNoSuspendedInstanceWithoutBookmarksAsync(RejectedRequestWorkflows.FileSizeDefinitionId);
    }

    [Fact]
    public async Task ExposedRequestTooLargeOutcome_FollowsTheOutcome()
    {
        using var content = new StringContent("0123456789", Encoding.UTF8, "text/plain");
        var response = await _client.PostAsync(WorkflowPath(ExposedRequestTooLargeWorkflow.DefinitionId), content);
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        Assert.Contains(ExposedRequestTooLargeWorkflow.OutcomeMessage, body);
        await AssertNoSuspendedInstanceWithoutBookmarksAsync(ExposedRequestTooLargeWorkflow.DefinitionId);
    }

    [Fact]
    public async Task BlockedFileExtension_Returns415AndLeavesNoSuspendedInstance()
    {
        using var content = new MultipartFormDataContent();
        var file = new ByteArrayContent("payload"u8.ToArray());
        file.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        content.Add(file, "file", "malware.exe");

        var response = await _client.PostAsync(WorkflowPath(RejectedRequestWorkflows.BlockedExtensionDefinitionId), content);
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.UnsupportedMediaType, response.StatusCode);
        Assert.DoesNotContain(RejectedRequestWorkflows.ContinuedMessage, body);
        await AssertNoSuspendedInstanceWithoutBookmarksAsync(RejectedRequestWorkflows.BlockedExtensionDefinitionId);
    }

    private async Task<HttpResponseMessage> PostJsonAsync(string path, string json)
    {
        using var content = new StringContent(json, Encoding.UTF8, "application/json");
        return await _client.PostAsync(WorkflowPath(path), content);
    }

    private static string WorkflowPath(string path) => "/workflows/" + path;

    private static async Task AssertGenericBadRequestAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains(RejectedRequestWorkflows.InvalidJsonMessage, body);
        Assert.DoesNotContain(RejectedRequestWorkflows.ContinuedMessage, body);
        Assert.DoesNotContain("lineNumber", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("bytePositionInLine", body, StringComparison.OrdinalIgnoreCase);
    }

    private async Task<WorkflowInstance> FindSingleInstanceAsync(string definitionId)
    {
        var store = _app.Services.GetRequiredService<IWorkflowInstanceStore>();
        var instances = await store.FindManyAsync(new WorkflowInstanceFilter
        {
            DefinitionId = definitionId
        });
        return Assert.Single(instances);
    }

    private async Task AssertNoSuspendedInstanceWithoutBookmarksAsync(string definitionId)
    {
        var store = _app.Services.GetRequiredService<IWorkflowInstanceStore>();
        var instances = (await store.FindManyAsync(new WorkflowInstanceFilter
        {
            DefinitionId = definitionId
        })).ToList();

        Assert.NotEmpty(instances);
        Assert.DoesNotContain(instances, instance =>
            instance.Status == WorkflowStatus.Running
            && instance.SubStatus is WorkflowSubStatus.Suspended or WorkflowSubStatus.Executing
            && instance.WorkflowState.Bookmarks.Count == 0);
        Assert.All(instances, instance =>
        {
            Assert.Equal(WorkflowStatus.Finished, instance.Status);
            Assert.True(
                instance.SubStatus is WorkflowSubStatus.Finished or WorkflowSubStatus.Faulted,
                $"Expected a terminal sub-status but found {instance.SubStatus}.");
        });
    }

    private sealed class NoLengthStringContent : HttpContent
    {
        private readonly string _content;

        public NoLengthStringContent(string content, string mediaType)
        {
            _content = content;
            Headers.ContentType = new MediaTypeHeaderValue(mediaType);
        }

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context)
        {
            var bytes = Encoding.UTF8.GetBytes(_content);
            return stream.WriteAsync(bytes, 0, bytes.Length);
        }

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }
}
