using System.Net;
using Elsa.Workflows;
using Elsa.Workflows.Activities;
using Elsa.Workflows.Activities.Flowchart.Activities;
using Elsa.Workflows.Activities.Flowchart.Models;
using Microsoft.AspNetCore.Http;
using Endpoint = Elsa.Workflows.Activities.Flowchart.Models.Endpoint;

namespace Elsa.Http.IntegrationTests.Activities.Workflows;

/// <summary>
/// Workflows whose next activity would overwrite an error response if <see cref="HttpEndpoint"/>
/// continued after rejecting the request.
/// </summary>
internal static class RejectedRequestWorkflows
{
    public const string ContinuedMessage = "continued";
    public const string InvalidJsonMessage = "The request body is not valid JSON.";

    public const string JsonFlowchartDefinitionId = "rejected-json-flowchart";
    public const string JsonSequenceDefinitionId = "rejected-json-sequence";
    public const string RequestSizeDefinitionId = "rejected-request-size";
    public const string FileSizeDefinitionId = "rejected-file-size";
    public const string BlockedExtensionDefinitionId = "rejected-blocked-extension";

    public const long SmallLimit = 8;

    public static Flowchart FlowchartFrom(HttpEndpoint endpoint)
    {
        var done = SuccessResponse();
        return new Flowchart
        {
            Start = endpoint,
            Activities = { endpoint, done },
            Connections =
            {
                new Connection(new Endpoint(endpoint, "Done"), new Endpoint(done))
            }
        };
    }

    public static Sequence SequenceFrom(HttpEndpoint endpoint) => new()
    {
        Activities =
        {
            endpoint,
            SuccessResponse()
        }
    };

    public static HttpEndpoint PostEndpoint(string path) => new()
    {
        Path = new(path),
        SupportedMethods = new([HttpMethods.Post]),
        CanStartWorkflow = true
    };

    private static WriteHttpResponse SuccessResponse() => new()
    {
        Content = new(ContinuedMessage),
        ContentType = new("text/plain"),
        StatusCode = new(HttpStatusCode.OK)
    };
}

public class RejectedJsonFlowchartWorkflow : WorkflowBase
{
    protected override void Build(IWorkflowBuilder builder)
    {
        builder.WithDefinitionId(RejectedRequestWorkflows.JsonFlowchartDefinitionId);
        var endpoint = RejectedRequestWorkflows.PostEndpoint(RejectedRequestWorkflows.JsonFlowchartDefinitionId);
        endpoint.ParsedContent = new(builder.WithVariable<object>());
        builder.Root = RejectedRequestWorkflows.FlowchartFrom(endpoint);
    }
}

public class RejectedJsonSequenceWorkflow : WorkflowBase
{
    protected override void Build(IWorkflowBuilder builder)
    {
        builder.WithDefinitionId(RejectedRequestWorkflows.JsonSequenceDefinitionId);
        var endpoint = RejectedRequestWorkflows.PostEndpoint(RejectedRequestWorkflows.JsonSequenceDefinitionId);
        endpoint.ParsedContent = new(builder.WithVariable<object>());
        builder.Root = RejectedRequestWorkflows.SequenceFrom(endpoint);
    }
}

public class RejectedRequestSizeWorkflow : WorkflowBase
{
    protected override void Build(IWorkflowBuilder builder)
    {
        builder.WithDefinitionId(RejectedRequestWorkflows.RequestSizeDefinitionId);
        var endpoint = RejectedRequestWorkflows.PostEndpoint(RejectedRequestWorkflows.RequestSizeDefinitionId);
        endpoint.RequestSizeLimit = new(RejectedRequestWorkflows.SmallLimit);
        builder.Root = RejectedRequestWorkflows.FlowchartFrom(endpoint);
    }
}

public class RejectedFileSizeWorkflow : WorkflowBase
{
    protected override void Build(IWorkflowBuilder builder)
    {
        builder.WithDefinitionId(RejectedRequestWorkflows.FileSizeDefinitionId);
        var endpoint = RejectedRequestWorkflows.PostEndpoint(RejectedRequestWorkflows.FileSizeDefinitionId);
        endpoint.FileSizeLimit = new(RejectedRequestWorkflows.SmallLimit);
        builder.Root = RejectedRequestWorkflows.FlowchartFrom(endpoint);
    }
}

public class RejectedBlockedExtensionWorkflow : WorkflowBase
{
    protected override void Build(IWorkflowBuilder builder)
    {
        builder.WithDefinitionId(RejectedRequestWorkflows.BlockedExtensionDefinitionId);
        var endpoint = RejectedRequestWorkflows.PostEndpoint(RejectedRequestWorkflows.BlockedExtensionDefinitionId);
        endpoint.BlockedFileExtensions = new([".exe"]);
        builder.Root = RejectedRequestWorkflows.FlowchartFrom(endpoint);
    }
}

/// <summary>
/// The author handles an oversized request, so the activity must follow that outcome
/// instead of writing the built-in 413 and finishing on its own.
/// </summary>
public class ExposedRequestTooLargeWorkflow : WorkflowBase
{
    public const string DefinitionId = "exposed-request-too-large";
    public const string OutcomeMessage = "too-large-outcome";

    protected override void Build(IWorkflowBuilder builder)
    {
        builder.WithDefinitionId(DefinitionId);
        var endpoint = RejectedRequestWorkflows.PostEndpoint(DefinitionId);
        endpoint.RequestSizeLimit = new(RejectedRequestWorkflows.SmallLimit);
        endpoint.ExposeRequestTooLargeOutcome = true;

        var tooLarge = new WriteHttpResponse
        {
            Content = new(OutcomeMessage),
            ContentType = new("text/plain"),
            StatusCode = new(HttpStatusCode.RequestEntityTooLarge)
        };
        var done = new WriteHttpResponse
        {
            Content = new(RejectedRequestWorkflows.ContinuedMessage),
            ContentType = new("text/plain"),
            StatusCode = new(HttpStatusCode.OK)
        };

        builder.Root = new Flowchart
        {
            Start = endpoint,
            Activities = { endpoint, tooLarge, done },
            Connections =
            {
                new Connection(new Endpoint(endpoint, "Done"), new Endpoint(done)),
                new Connection(new Endpoint(endpoint, "Request too large"), new Endpoint(tooLarge))
            }
        };
    }
}

/// <summary>
/// Starts on one endpoint, then waits on a second endpoint. A rejection there must not run the final response.
/// </summary>
public class ResumedEndpointRejectedJsonWorkflow : WorkflowBase
{
    public const string DefinitionId = "resumed-endpoint-rejected-json";
    public const string StartPath = "resumed-endpoint-rejected-json/start";
    public const string ResumePath = "resumed-endpoint-rejected-json/resume";

    protected override void Build(IWorkflowBuilder builder)
    {
        builder.WithDefinitionId(DefinitionId);
        var parsedContent = builder.WithVariable<object>();

        var start = RejectedRequestWorkflows.PostEndpoint(StartPath);
        start.ParsedContent = new(parsedContent);

        var resume = RejectedRequestWorkflows.PostEndpoint(ResumePath);
        resume.CanStartWorkflow = false;
        resume.ParsedContent = new(parsedContent);

        var done = new WriteHttpResponse
        {
            Content = new(RejectedRequestWorkflows.ContinuedMessage),
            ContentType = new("text/plain"),
            StatusCode = new(HttpStatusCode.OK)
        };

        builder.Root = new Sequence
        {
            Activities = { start, resume, done }
        };
    }
}
