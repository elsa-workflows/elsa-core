using System.Net;
using Elsa.Studio.Extensions;
using Elsa.Studio.Secrets.Extensions;
using Elsa.Studio.Testing;
using Xunit;

namespace Elsa.Studio.Secrets.Tests;

public class SecretFailureExtensionsTests
{
    private const string Reason = "Elsa Secrets encryption key is not configured.";
    private const string Body = $$"""{ "statusCode": 400, "message": "One or more errors occurred!", "errors": { "generalErrors": ["{{Reason}}"] } }""";

    [Fact]
    public void ABadRequestWithErrors_ShowsTheFirstReason()
    {
        Assert.Equal(Reason, ApiExceptions.Create(HttpStatusCode.BadRequest, Body).ToSecretFailureMessage());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("<html>Bad gateway</html>")]
    [InlineData("[]")]
    [InlineData("""{ "message": "One or more errors occurred!" }""")]
    [InlineData("""{ "errors": "Not the expected shape." }""")]
    [InlineData("""{ "errors": { "generalErrors": [" "] } }""")]
    public void ABodyWithoutReadableErrors_KeepsTheExceptionMessage(string? body)
    {
        var exception = ApiExceptions.Create(HttpStatusCode.BadRequest, body);

        Assert.Equal(exception.Message, exception.ToSecretFailureMessage());
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, AuthorizationFailureExtensions.ForbiddenMessage)]
    [InlineData(HttpStatusCode.Unauthorized, AuthorizationFailureExtensions.UnauthorizedMessage)]
    public void AnAuthorizationFailure_KeepsItsGuidance(HttpStatusCode statusCode, string expected)
    {
        Assert.Equal(expected, ApiExceptions.Create(statusCode, Body).ToSecretFailureMessage());
    }

    [Fact]
    public void AnyOtherException_KeepsItsMessage()
    {
        Assert.Equal("Something broke.", new InvalidOperationException("Something broke.").ToSecretFailureMessage());
    }
}
