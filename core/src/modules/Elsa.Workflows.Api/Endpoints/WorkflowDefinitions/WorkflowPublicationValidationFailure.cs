using System.Text.Json;
using System.Text.Json.Serialization;
using Elsa.Workflows;
using Elsa.Workflows.Management.Models;
using FastEndpoints;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Workflows.Api.Endpoints.WorkflowDefinitions;

/// <summary>
/// Writes the 400 returned when publishing a workflow definition fails validation.
/// </summary>
/// <remarks>
/// <para>
/// <c>AddError(message)</c> keeps only the message, grouped under <c>generalErrors</c>, so
/// <see cref="WorkflowValidationError.ActivityId"/> and <see cref="WorkflowValidationError.Code"/> never reach the client.
/// FastEndpoints can surface that detail only by replacing <c>Config.ErrOpts.ResponseBuilder</c>, and that builder is
/// process-wide: changing it would reshape every endpoint's error response. These two endpoints therefore write the
/// envelope themselves.
/// </para>
/// <para>
/// The envelope keeps the <c>generalErrors</c> list <c>AddError(message)</c> would have produced, in the same order,
/// including warnings returned alongside a blocking error, and adds <c>validationErrors</c>. That member is an extension
/// of the existing <c>application/problem+json</c> body: each entry carries <c>message</c>, <c>activityId</c> and
/// <c>code</c>. Callers that only read <c>errors.generalErrors</c> are unchanged.
/// </para>
/// </remarks>
internal static class WorkflowPublicationValidationFailure
{
    /// <summary>
    /// The key FastEndpoints groups a message-only <c>AddError</c> under. Camel-cased from the default
    /// <c>GeneralErrors</c> field, which this host does not rename.
    /// </summary>
    private const string GeneralErrorsKey = "generalErrors";

    /// <summary>
    /// FastEndpoints' default error content type. The Elsa response serializer writes this string as given and does not append a charset.
    /// </summary>
    private const string ProblemContentType = "application/problem+json";

    /// <summary>Sends <paramref name="validationErrors"/> as a 400 problem response.</summary>
    public static async Task SendAsync(HttpResponse httpResponse, IEnumerable<WorkflowValidationError> validationErrors, CancellationToken cancellationToken)
    {
        var errors = validationErrors as IReadOnlyCollection<WorkflowValidationError> ?? validationErrors.ToArray();
        var response = new WorkflowPublicationValidationErrorResponse
        {
            StatusCode = StatusCodes.Status400BadRequest,
            Errors = new Dictionary<string, IReadOnlyList<string>>
            {
                [GeneralErrorsKey] = errors.Select(error => error.Message).ToArray()
            },
            ValidationErrors = errors.Select(error => new WorkflowPublicationValidationError(error.Message, error.ActivityId, error.Code)).ToArray()
        };

        var httpContext = httpResponse.HttpContext;
        httpContext.MarkResponseStart();
        httpResponse.StatusCode = StatusCodes.Status400BadRequest;
        httpResponse.ContentType = ProblemContentType;

        var serializer = httpContext.RequestServices.GetRequiredService<IApiSerializer>();
        await JsonSerializer.SerializeAsync(httpResponse.Body, response, serializer.GetOptions(), cancellationToken);
    }

    private sealed class WorkflowPublicationValidationErrorResponse
    {
        public int StatusCode { get; init; }

        public string Message { get; init; } = "One or more errors occurred!";

        public required IReadOnlyDictionary<string, IReadOnlyList<string>> Errors { get; init; }

        public required IReadOnlyList<WorkflowPublicationValidationError> ValidationErrors { get; init; }
    }

    /// <summary>One publication diagnostic, with null activity id and code still present so clients can rely on the keys.</summary>
    private sealed record WorkflowPublicationValidationError(
        string Message,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? ActivityId,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? Code);
}
