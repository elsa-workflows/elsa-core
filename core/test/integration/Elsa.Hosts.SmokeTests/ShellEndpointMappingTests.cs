using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;

namespace Elsa.Hosts.SmokeTests;

/// <summary>
/// A shell only maps the endpoints of features that declare them, so an enabled feature can silently answer 404.
/// </summary>
public class ShellEndpointMappingTests(ShellEndpointMappingHostFixture host) : IClassFixture<ShellEndpointMappingHostFixture>
{
    [Theory]
    [InlineData("GET", "/elsa/api/labels")]
    [InlineData("GET", "/elsa/api/tenants")]
    [InlineData("POST", "/elsa/api/scripting/javascript/type-definitions/some-definition")]
    public async Task EndpointOfEnabledFeatureIsMapped(string method, string path)
    {
        using var client = host.CreateClient();

        var response = await client.SendAsync(new(new HttpMethod(method), path));

        // The endpoints require a permission, so an anonymous call is rejected by the endpoint instead of not being found.
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }
}

/// <summary>Boots the modular server with the label and tenant management features enabled in the Default shell.</summary>
public class ShellEndpointMappingHostFixture : ShellHttpWorkflowHostFixture
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["CShells:Shells:Default:Features:Labels"] = "true",
            ["CShells:Shells:Default:Features:TenantManagementEndpoints"] = "true"
        }));
    }
}
