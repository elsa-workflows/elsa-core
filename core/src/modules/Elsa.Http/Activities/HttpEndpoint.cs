using System.Runtime.CompilerServices;
using System.Text.Json;
using Elsa.Expressions.Models;
using Elsa.Extensions;
using Elsa.Http.Bookmarks;
using Elsa.Http.Extensions;
using Elsa.Http.UIHints;
using Elsa.Workflows;
using Elsa.Workflows.Activities.Flowchart.Models;
using Elsa.Workflows.Attributes;
using Elsa.Workflows.UIHints;
using Elsa.Workflows.Models;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Http;

/// <summary>
/// Wait for an inbound HTTP request that matches the specified path and methods.
/// </summary>
[Activity("Elsa", "HTTP", "Wait for an inbound HTTP request that matches the specified path and methods.", DisplayName = "HTTP Endpoint")]
[Output(IsSerializable = false)]
public class HttpEndpoint : Trigger<HttpRequest>
{
    internal const string HttpContextInputKey = "HttpContext";
    internal const string PathInputKey = "Path";

    private static readonly HashSet<string> CredentialHeaders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Authorization", "Proxy-Authorization", "Cookie", "Cookie2", "Set-Cookie", "Set-Cookie2",
        "X-Forwarded-Client-Cert", "X-ARR-ClientCert", "X-Goog-IAP-JWT-Assertion", "X-MS-CLIENT-PRINCIPAL"
    };

    /// <inheritdoc />
    public HttpEndpoint([CallerFilePath] string? source = null, [CallerLineNumber] int? line = null) : base(source, line)
    {
    }
    
    /// <inheritdoc />
    public HttpEndpoint(Input<string> path, Input<string> method, [CallerFilePath] string? source = null, [CallerLineNumber] int? line = null) : base(source, line)
    {
        Path = path;
        SupportedMethods = new(ObjectLiteral.From(new[] { method }));
    }
    
    /// <inheritdoc />
    public HttpEndpoint(Input<string> path, [CallerFilePath] string? source = null, [CallerLineNumber] int? line = null) : base(source, line)
    {
        Path = path;
    }

    /// <summary>
    /// The path to associate with the workflow.
    /// </summary>
    [Input(
        Description = "The path to associate with the workflow.",
        UIHint = InputUIHints.SingleLine,
        UIHandler = typeof(HttpEndpointPathUIHandler)
    )]
    public Input<string> Path { get; set; } = null!;

    /// <summary>
    /// The HTTP methods to accept.
    /// </summary>
    [Input(
        Description = "The HTTP methods to accept.",
        Options = new[] { "GET", "POST", "PUT", "HEAD", "DELETE" },
        UIHint = InputUIHints.CheckList)]
    public Input<ICollection<string>> SupportedMethods { get; set; } = new(ObjectLiteral.From(new[] { HttpMethods.Get }));

    /// <summary>
    /// Allow authenticated requests only.
    /// </summary>
    [Input(Description = "Require authentication and enforce the configured policy. When off, the Policy setting has no effect.", Category = "Security")]
    public Input<bool> Authorize { get; set; } = new(false);

    /// <summary>
    /// The authorization policy evaluated only when Authorize is enabled.
    /// </summary>
    [Input(Description = "Optional authorization policy. Turn on Authorize to enforce this policy for starts and resumes.", Category = "Security")]
    public Input<string?> Policy { get; set; } = new(default(string?));

    /// <summary>
    /// The maximum time allowed to process the request.
    /// </summary>
    [Input(Description = "The maximum time allowed to process the request.", Category = "Upload")]
    public Input<TimeSpan?> RequestTimeout { get; set; } = null!;

    /// <summary>
    /// The maximum request size allowed in bytes.
    /// </summary>
    [Input(Description = "The maximum request size allowed in bytes.", Category = "Upload")]
    public Input<long?> RequestSizeLimit { get; set; } = null!;

    /// <summary>
    /// The maximum request size allowed in bytes.
    /// </summary>
    [Input(Description = "The maximum file size allowed in bytes for an individual file.", Category = "Upload")]
    public Input<long?> FileSizeLimit { get; set; } = null!;

    /// <summary>
    /// The allowed file extensions,
    /// </summary>
    [Input(Description = "Only file extensions in this list are allowed. Leave empty to allow all extensions", Category = "Upload", UIHint = InputUIHints.MultiText)]
    public Input<ICollection<string>> AllowedFileExtensions { get; set; } = null!;

    /// <summary>
    /// The allowed file extensions,
    /// </summary>
    [Input(Description = "File extensions in this list are forbidden. Leave empty to not block any extension.", Category = "Upload", UIHint = InputUIHints.MultiText)]
    public Input<ICollection<string>> BlockedFileExtensions { get; set; } = null!;

    /// <summary>
    /// The allowed file extensions,
    /// </summary>
    [Input(Description = "Only MIME types in this list are allowed. Leave empty to allow all types", Category = "Upload", UIHint = InputUIHints.MultiText)]
    public Input<ICollection<string>> AllowedMimeTypes { get; set; } = null!;

    /// <summary>
    /// A value indicating whether to expose the "Request too large" outcome.
    /// </summary>
    [Input(Description = "A value indicating whether to expose the \"Request too large\" outcome.", Category = "Outcomes")]
    public bool ExposeRequestTooLargeOutcome { get; set; }

    /// <summary>
    /// A value indicating whether to expose the "File too large" outcome.
    /// </summary>
    [Input(Description = "A value indicating whether to expose the \"File too large\" outcome.", Category = "Outcomes")]
    public bool ExposeFileTooLargeOutcome { get; set; }

    /// <summary>
    /// A value indicating whether to expose the "Invalid file extension" outcome.
    /// </summary>
    [Input(Description = "A value indicating whether to expose the \"Invalid file extension\" outcome.", Category = "Outcomes")]
    public bool ExposeInvalidFileExtensionOutcome { get; set; }

    /// <summary>
    /// A value indicating whether to expose the "Invalid file MIME type" outcome.
    /// </summary>
    [Input(Description = "A value indicating whether to expose the \"Invalid file MIME type\" outcome.", Category = "Outcomes")]
    public bool ExposeInvalidFileMimeTypeOutcome { get; set; }

    /// <summary>
    /// The parsed request content, if any.
    /// </summary>
    [Output(Description = "The parsed request content, if any.")]
    public Output<object?> ParsedContent { get; set; } = null!;

    /// <summary>
    /// The uploaded files, if any.
    /// </summary>
    [Output(Description = "The uploaded files, if any.", IsSerializable = false)]
    public Output<IFormFile[]> Files { get; set; } = null!;

    /// <summary>
    /// The first uploaded file, if any.
    /// </summary>
    [Output(Description = "The first uploaded file, if any.", IsSerializable = false)]
    public Output<IFormFile?> File { get; set; } = null!;

    /// <summary>
    /// The parsed route data, if any.
    /// </summary>
    [Output(Description = "The parsed route data, if any.")]
    public Output<IDictionary<string, object>> RouteData { get; set; } = null!;

    /// <summary>
    /// The querystring data, if any.
    /// </summary>
    [Output(Description = "The querystring data, if any.")]
    public Output<IDictionary<string, object>> QueryStringData { get; set; } = null!;

    /// <summary>
    /// The request headers suitable for workflow state and history. Use the live request to access credentials.
    /// </summary>
    [Output(Description = "Request headers with credential headers omitted.")]
    public Output<IDictionary<string, object>> Headers { get; set; } = null!;

    /// <inheritdoc />
    protected override IEnumerable<object> GetTriggerPayloads(TriggerIndexingContext context)
    {
        context.TriggerName = HttpStimulusNames.HttpEndpoint;
        return GetBookmarkPayloads(context.ExpressionExecutionContext);
    }

    /// <inheritdoc />
    protected override async ValueTask ExecuteAsync(ActivityExecutionContext context)
    {
        var options = GetEndpointOptions(context.ExpressionExecutionContext);
        await context.WaitForHttpRequestAsync(options, OnResumeAsync, Elsa.Http.HttpStimulusNames.HttpEndpoint);
    }

    private async ValueTask OnResumeAsync(ActivityExecutionContext context)
    {
        var httpContextAccessor = context.GetRequiredService<IHttpContextAccessor>();
        var httpContext = httpContextAccessor.HttpContext;

        if (httpContext == null)
        {
            // We're executing in a non-HTTP context (e.g. in a virtual actor).
            // Create a bookmark to allow the invoker to export the state and resume execution from there.
            context.CreateCrossBoundaryBookmark();
            return;
        }

        // Bookmarks created by earlier versions may carry default options, so enforce the activity's current options on resume.
        if (!context.IsTriggerOfWorkflow() && !await AuthorizeAsync(context, httpContext))
        {
            httpContext.Response.StatusCode = StatusCodes.Status401Unauthorized;

            // Keep the existing bookmark so that the workflow stays suspended without creating duplicates.
            context.WorkflowExecutionContext.ResumedBookmarkContext = null;
            return;
        }

        await HandleRequestAsync(context);
    }

    private async Task HandleRequestAsync(ActivityExecutionContext context)
    {
        var httpContextAccessor = context.GetRequiredService<IHttpContextAccessor>();
        var httpContext = httpContextAccessor.HttpContext!;
        
        // Provide the received HTTP request as output.
        var request = httpContext.Request;
        context.Set(Result, request);

        // Read route data, if any.
        var path = context.GetWorkflowInput<PathString>(PathInputKey);
        var routeData = GetRouteData(httpContext, path);
        var routeDictionary = routeData.Values.ToDictionary(route => route.Key, route => route.Value!);
        var queryStringDictionary = httpContext.Request.Query.ToObjectDictionary();
        var headersDictionary = request.Headers.Where(header => !IsCredentialHeader(header.Key)).ToObjectDictionary();

        context.Set(RouteData, routeDictionary);
        context.Set(QueryStringData, queryStringDictionary);
        context.Set(Headers, headersDictionary);

        // Validate declared request size before reading, then enforce the same limit while reading.
        if (!ValidateDeclaredRequestSize(context, httpContext))
        {
            await HandleRequestTooLargeAsync(context, httpContext);
            return;
        }

        ApplyRequestSizeLimit(context, request);

        try
        {
            // Handle Form Fields
            if (request.HasFormContentType)
            {
                var form = await request.ReadFormAsync(context.CancellationToken);
                var formFields = form.ToObjectDictionary();

                ParsedContent.Set(context, formFields);

                // Read files, if any.
                var files = form.Files;

                if (files.Any())
                {
                    if (!ValidateFileSizes(context, httpContext, files))
                    {
                        await HandleFileSizeTooLargeAsync(context, httpContext);
                        return;
                    }

                    if (!ValidateFileExtensionWhitelist(context, httpContext, files))
                    {
                        await HandleInvalidFileExtensionWhitelistAsync(context, httpContext);
                        return;
                    }

                    if (!ValidateFileExtensionBlacklist(context, httpContext, files))
                    {
                        await HandleInvalidFileExtensionBlacklistAsync(context, httpContext);
                        return;
                    }

                    if (!ValidateFileMimeTypes(context, httpContext, files))
                    {
                        await HandleInvalidFileMimeTypesAsync(context, httpContext);
                        return;
                    }

                    Files.Set(context, files.ToArray());
                    File.Set(context, files.FirstOrDefault());
                }
            }
            else
            {
                // Parse Non-Form content.
                try
                {
                    var content = await ParseContentAsync(context, request);
                    ParsedContent.Set(context, content);
                }
                catch (JsonException)
                {
                    await HandleInvalidJsonPayloadAsync(context, httpContext);
                    return;
                }
            }
        }
        catch (RequestBodyTooLargeException)
        {
            await HandleRequestTooLargeAsync(context, httpContext);
            return;
        }

        // Complete.
        await context.CompleteActivityAsync();
    }

    private static bool IsCredentialHeader(string name) =>
        CredentialHeaders.Contains(name) ||
        name.Contains("api-key", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("apikey", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("token", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("secret", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("signature", StringComparison.OrdinalIgnoreCase);

    private bool ValidateDeclaredRequestSize(ActivityExecutionContext context, HttpContext httpContext)
    {
        var requestSizeLimit = RequestSizeLimit.GetOrDefault(context);

        if (!requestSizeLimit.HasValue)
            return true;

        var requestSize = httpContext.Request.ContentLength ?? 0;
        return requestSize <= requestSizeLimit;
    }

    private void ApplyRequestSizeLimit(ActivityExecutionContext context, HttpRequest request)
    {
        var requestSizeLimit = RequestSizeLimit.GetOrDefault(context);

        if (!requestSizeLimit.HasValue || request.Body is RequestSizeLimitStream)
            return;

        request.Body = new RequestSizeLimitStream(request.Body, requestSizeLimit.Value);
    }

    private async Task HandleRequestTooLargeAsync(ActivityExecutionContext context, HttpContext httpContext)
    {
        var exposeRequestTooLargeOutcome = ExposeRequestTooLargeOutcome;

        if (exposeRequestTooLargeOutcome)
        {
            await context.CompleteActivityWithOutcomesAsync("Request too large");
        }
        else
        {
            var response = httpContext.Response;
            response.StatusCode = StatusCodes.Status413PayloadTooLarge;
            await response.WriteAsJsonAsync(new
            {
                Message = $"The maximum request size allowed is {RequestSizeLimit.Get(context)} bytes."
            });
            await response.Body.FlushAsync();
            await FinishRejectedRequestAsync(context);
        }
    }

    private bool ValidateFileSizes(ActivityExecutionContext context, HttpContext httpContext, IFormFileCollection files)
    {
        var fileSizeLimit = FileSizeLimit.GetOrDefault(context);

        if (!fileSizeLimit.HasValue)
            return true;

        if (!files.Any(file => file.Length > fileSizeLimit.Value))
            return true;

        return false;
    }

    private async Task HandleFileSizeTooLargeAsync(ActivityExecutionContext context, HttpContext httpContext)
    {
        var exposeFileTooLargeOutcome = ExposeFileTooLargeOutcome;

        if (exposeFileTooLargeOutcome)
        {
            await context.CompleteActivityWithOutcomesAsync("File too large");
        }
        else
        {
            var response = httpContext.Response;
            response.StatusCode = StatusCodes.Status413PayloadTooLarge;
            await response.WriteAsJsonAsync(new
            {
                Message = $"The maximum file size allowed is {FileSizeLimit.Get(context)} bytes."
            });
            await response.Body.FlushAsync();
            await FinishRejectedRequestAsync(context);
        }
    }

    private bool ValidateFileExtensionWhitelist(ActivityExecutionContext context, HttpContext httpContext, IFormFileCollection files)
    {
        var allowedFileExtensions = AllowedFileExtensions.GetOrDefault(context);

        if (allowedFileExtensions == null || !allowedFileExtensions.Any())
            return true;

        if (files.All(file => allowedFileExtensions.Contains(System.IO.Path.GetExtension(file.FileName), StringComparer.OrdinalIgnoreCase)))
            return true;

        return false;
    }

    private async Task HandleInvalidFileExtensionWhitelistAsync(ActivityExecutionContext context, HttpContext httpContext)
    {
        if (ExposeInvalidFileExtensionOutcome)
        {
            await context.CompleteActivityWithOutcomesAsync("Invalid file extension");
            return;
        }

        var response = httpContext.Response;
        var allowedFileExtensions = AllowedFileExtensions.GetOrDefault(context)!;
        response.StatusCode = StatusCodes.Status415UnsupportedMediaType;
        await response.WriteAsJsonAsync(new
        {
            Message = $"Only the following file extensions are allowed: {string.Join(", ", allowedFileExtensions)}"
        });
        await response.Body.FlushAsync();
        await FinishRejectedRequestAsync(context);
    }

    private bool ValidateFileExtensionBlacklist(ActivityExecutionContext context, HttpContext httpContext, IFormFileCollection files)
    {
        var blockedFileExtensions = BlockedFileExtensions.GetOrDefault(context);

        if (blockedFileExtensions == null || !blockedFileExtensions.Any())
            return true;

        if (!files.Any(file => blockedFileExtensions.Contains(System.IO.Path.GetExtension(file.FileName), StringComparer.OrdinalIgnoreCase)))
            return true;

        return false;
    }

    private async Task HandleInvalidFileExtensionBlacklistAsync(ActivityExecutionContext context, HttpContext httpContext)
    {
        if (ExposeInvalidFileExtensionOutcome)
        {
            await context.CompleteActivityWithOutcomesAsync("Invalid file extension");
            return;
        }

        var blockedFileExtensions = BlockedFileExtensions.GetOrDefault(context)!;
        var response = httpContext.Response;
        response.StatusCode = StatusCodes.Status415UnsupportedMediaType;
        await response.WriteAsJsonAsync(new
        {
            Message = $"The following file extensions are not allowed: {string.Join(", ", blockedFileExtensions)}"
        });
        await response.Body.FlushAsync();
        await FinishRejectedRequestAsync(context);
    }

    private bool ValidateFileMimeTypes(ActivityExecutionContext context, HttpContext httpContext, IFormFileCollection files)
    {
        var allowedMimeTypes = AllowedMimeTypes.GetOrDefault(context);

        if (allowedMimeTypes == null || !allowedMimeTypes.Any())
            return true;

        if (files.All(file => allowedMimeTypes.Contains(file.ContentType, StringComparer.OrdinalIgnoreCase)))
            return true;

        return false;
    }

    private async Task HandleInvalidFileMimeTypesAsync(ActivityExecutionContext context, HttpContext httpContext)
    {
        if (ExposeInvalidFileMimeTypeOutcome)
        {
            await context.CompleteActivityWithOutcomesAsync("Invalid file MIME type");
            return;
        }

        var allowedMimeTypes = AllowedMimeTypes.GetOrDefault(context)!;
        var response = httpContext.Response;
        response.StatusCode = StatusCodes.Status415UnsupportedMediaType;
        await response.WriteAsJsonAsync(new
        {
            Message = $"Only the following MIME types are allowed: {string.Join(", ", allowedMimeTypes)}"
        });
        await response.Body.FlushAsync();
        await FinishRejectedRequestAsync(context);
    }

    private async Task HandleInvalidJsonPayloadAsync(ActivityExecutionContext context, HttpContext httpContext)
    {
        var response = httpContext.Response;
        response.StatusCode = StatusCodes.Status400BadRequest;
        await response.WriteAsJsonAsync(new
        {
            Message = "The request body is not valid JSON."
        });
        await response.Body.FlushAsync();
        await FinishRejectedRequestAsync(context);
    }

    /// <summary>
    /// The error response is already written. Finish the run so the instance does not stay
    /// suspended without a bookmark, and do not continue to activities connected to Done.
    /// </summary>
    private static async Task FinishRejectedRequestAsync(ActivityExecutionContext context)
    {
        var workflowContext = context.WorkflowExecutionContext;
        workflowContext.Scheduler.Clear();
        workflowContext.ClearCompletionCallbacks();
        await context.CompleteActivityAsync(Outcomes.Empty);

        var ancestor = context.ParentActivityExecutionContext;
        while (ancestor != null)
        {
            if (ancestor.Status == ActivityStatus.Running)
                await ancestor.CompleteActivityAsync(Outcomes.Empty);

            ancestor = ancestor.ParentActivityExecutionContext;
        }

        workflowContext.Bookmarks.Clear();
    }

    private async Task<object?> ParseContentAsync(ActivityExecutionContext context, HttpRequest httpRequest)
    {
        if (!HasContent(httpRequest))
            return null;

        var cancellationToken = context.CancellationToken;
        var targetType = ParsedContent.GetTargetType(context);
        var contentStream = httpRequest.Body;
        var contentType = httpRequest.ContentType!;
        var headers = httpRequest.Headers.ToDictionary(x => x.Key, x => x.Value.ToArray());

        return await context.ParseContentAsync(contentStream, contentType, targetType, headers!, cancellationToken);
    }

    private static bool HasContent(HttpRequest httpRequest)
    {
        if (httpRequest.ContentLength > 0)
            return true;

        return httpRequest.ContentLength == null && !string.IsNullOrWhiteSpace(httpRequest.ContentType);
    }

    private IEnumerable<object> GetBookmarkPayloads(ExpressionExecutionContext context) => context.GetHttpEndpointStimuli(GetEndpointOptions(context));

    private HttpEndpointOptions GetEndpointOptions(ExpressionExecutionContext context) => new()
    {
        Path = context.Get(Path)!,
        Methods = SupportedMethods.GetOrDefault(context) ?? new List<string> { HttpMethods.Get },
        Authorize = Authorize.GetOrDefault(context),
        Policy = Policy.GetOrDefault(context),
        RequestTimeout = RequestTimeout.GetOrDefault(context),
        RequestSizeLimit = RequestSizeLimit.GetOrDefault(context)
    };

    private async Task<bool> AuthorizeAsync(ActivityExecutionContext context, HttpContext httpContext)
    {
        var options = GetEndpointOptions(context.ExpressionExecutionContext);

        if (!options.Authorize)
            return true;

        var authorizationHandler = context.GetRequiredService<IHttpEndpointAuthorizationHandler>();
        return await authorizationHandler.AuthorizeAsync(new(httpContext, context.WorkflowExecutionContext.Workflow, options.Policy));
    }

    private static RouteData GetRouteData(HttpContext httpContext, string path)
    {
        var routeData = httpContext.GetRouteData();
        var routeTable = httpContext.RequestServices.GetRequiredService<IRouteTable>();
        var routeMatcher = httpContext.RequestServices.GetRequiredService<IRouteMatcher>();

        var matchingRouteQuery =
            from route in routeTable
            let routeValues = routeMatcher.Match(route.Route, path)
            where routeValues != null
            select new { route, routeValues };

        var matchingRoute = matchingRouteQuery.FirstOrDefault();

        if (matchingRoute == null)
            return routeData;

        foreach (var (key, value) in matchingRoute.routeValues!)
            routeData.Values[key] = value;

        return routeData;
    }

    private sealed class RequestSizeLimitStream(Stream inner, long requestSizeLimit) : Stream
    {
        private long _bytesRead;

        public override bool CanRead => inner.CanRead;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => inner.Length;

        public override long Position
        {
            get => inner.Position;
            set => throw new NotSupportedException();
        }

        public override void Flush() => inner.Flush();

        public override int Read(byte[] buffer, int offset, int count)
        {
            var bytesRead = inner.Read(buffer, offset, GetPermittedReadCount(count));
            CountBytesRead(bytesRead);
            return bytesRead;
        }

        public override int Read(Span<byte> buffer)
        {
            var bytesRead = inner.Read(buffer[..GetPermittedReadCount(buffer.Length)]);
            CountBytesRead(bytesRead);
            return bytesRead;
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var bytesRead = await inner.ReadAsync(buffer[..GetPermittedReadCount(buffer.Length)], cancellationToken);
            CountBytesRead(bytesRead);
            return bytesRead;
        }

        public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            var bytesRead = await inner.ReadAsync(buffer, offset, GetPermittedReadCount(count), cancellationToken);
            CountBytesRead(bytesRead);
            return bytesRead;
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        private int GetPermittedReadCount(int requestedCount)
        {
            if (requestedCount == 0)
                return 0;

            var remainingBytes = requestSizeLimit - _bytesRead;
            if (remainingBytes >= requestedCount)
                return requestedCount;

            if (remainingBytes < 0)
                return 1;

            return (int)remainingBytes + 1;
        }

        private void CountBytesRead(int bytesRead)
        {
            _bytesRead += bytesRead;

            if (_bytesRead > requestSizeLimit)
                throw new RequestBodyTooLargeException();
        }
    }

    private sealed class RequestBodyTooLargeException : Exception;
}
