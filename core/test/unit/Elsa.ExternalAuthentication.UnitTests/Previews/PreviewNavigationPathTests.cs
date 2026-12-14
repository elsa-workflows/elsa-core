using Elsa.ExternalAuthentication.Endpoints.Previews;
using Microsoft.AspNetCore.Http;

namespace Elsa.ExternalAuthentication.UnitTests.Previews;

public class PreviewNavigationPathTests
{
    [Theory]
    [InlineData("", "/external-authentication/connections/connection-1/preview", "tenant-1", "/external-authentication/previews/handle%2F1/authorize?tenant=tenant-1")]
    [InlineData("", "/elsa/api/external-authentication/connections/connection-1/preview", "tenant-1", "/elsa/api/external-authentication/previews/handle%2F1/authorize?tenant=tenant-1")]
    [InlineData("/root", "/elsa/api/external-authentication/connections/connection-1/preview", "tenant-1", "/root/elsa/api/external-authentication/previews/handle%2F1/authorize?tenant=tenant-1")]
    [InlineData("", "/external-authentication/connections/connection-1/preview", "", "/external-authentication/previews/handle%2F1/authorize")]
    [InlineData("", "/external-authentication/connections/connection-1/preview", "tenant 1", "/external-authentication/previews/handle%2F1/authorize?tenant=tenant%201")]
    public void AuthorizePathPreservesPathBaseAndMappedRoutePrefix(string pathBase, string requestPath, string tenantId, string expected)
    {
        var result = InitiatePreview.BuildAuthorizePath(new PathString(pathBase), new PathString(requestPath), "handle/1", tenantId);

        Assert.Equal(expected, result);
    }
}
