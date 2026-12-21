using System.Net;
using System.Text;
using Elsa.Activities.UnitTests.Http.Helpers;
using Elsa.Extensions;
using Elsa.Http;
using Elsa.Testing.Shared;
using Microsoft.Extensions.DependencyInjection;
using Xunit.Abstractions;

namespace Elsa.Activities.IntegrationTests.Http;

public class SendHttpRequestContentTypeTests(ITestOutputHelper testOutputHelper)
{
    [Fact(DisplayName = "SendHttpRequest sends a SOAP body with the declared charset in Content-Type and matching UTF-8 bytes")]
    public async Task SendsSoapBodyWithDeclaredUtf8Charset()
    {
        // Arrange
        const string soapBody = "<soap:Envelope xmlns:soap=\"http://schemas.xmlsoap.org/soap/envelope/\"><soap:Body><City>Düsseldorf</City></soap:Body></soap:Envelope>";
        string? receivedContentType = null;
        byte[]? receivedBody = null;
        var handler = new TestHttpMessageHandler(async (request, cancellationToken) =>
        {
            receivedContentType = request.Content?.Headers.ContentType?.ToString();
            receivedBody = request.Content == null ? null : await request.Content.ReadAsByteArrayAsync(cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        var fixture = new WorkflowTestFixture(testOutputHelper)
            .ConfigureElsa(elsa => elsa.UseHttp(http =>
            {
                http.HttpClientBuilder = builder => builder.ConfigurePrimaryHttpMessageHandler(() => handler);
            }));
        var activity = new SendHttpRequest
        {
            Url = new(new Uri("https://soap.example.com/service")),
            Method = new("POST"),
            Content = new(soapBody),
            ContentType = new("text/xml; charset=utf-8"),
            ExpectedStatusCodes = new List<HttpStatusCodeCase>()
        };
        await fixture.BuildAsync();

        // Act
        await fixture.RunActivityAsync(activity);

        // Assert
        Assert.Equal("text/xml; charset=utf-8", receivedContentType);
        Assert.Equal(Encoding.UTF8.GetBytes(soapBody), receivedBody);
    }
}
