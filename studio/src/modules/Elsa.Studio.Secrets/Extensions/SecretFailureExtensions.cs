using System.Text.Json;
using Elsa.Studio.Extensions;
using Refit;

namespace Elsa.Studio.Secrets.Extensions;

/// <summary>Presents a failed secrets request to the user with the reason the backend gave.</summary>
internal static class SecretFailureExtensions
{
    /// <summary>
    /// Returns the first message in the response's <c>errors</c>. Falls back to <c>ToUserMessage</c> for a 401 or 403
    /// response, for a response without readable errors, and for any other exception.
    /// </summary>
    public static string ToSecretFailureMessage(this Exception exception)
    {
        if (exception is ApiException apiException && !exception.IsAuthorizationFailure() && FindFirstError(apiException.Content) is { } error)
            return error;

        return exception.ToUserMessage();
    }

    private static string? FindFirstError(string? content)
    {
        if (string.IsNullOrWhiteSpace(content))
            return null;

        try
        {
            using var document = JsonDocument.Parse(content);

            if (document.RootElement.ValueKind != JsonValueKind.Object ||
                !document.RootElement.TryGetProperty("errors", out var errors) ||
                errors.ValueKind != JsonValueKind.Object)
                return null;

            return errors.EnumerateObject()
                .Where(property => property.Value.ValueKind == JsonValueKind.Array)
                .SelectMany(property => property.Value.EnumerateArray())
                .Where(message => message.ValueKind == JsonValueKind.String)
                .Select(message => message.GetString())
                .FirstOrDefault(message => !string.IsNullOrWhiteSpace(message));
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
