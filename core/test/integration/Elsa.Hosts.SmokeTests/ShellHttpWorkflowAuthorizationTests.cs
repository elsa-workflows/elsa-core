using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using CShells.Features;
using Elsa.Http;
using Elsa.ModularServer.Web;
using Elsa.Workflows;
using Elsa.Workflows.Activities;
using JetBrains.Annotations;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Hosts.SmokeTests;

/// <summary>
/// HTTP workflows on the modular server run inside each shell's own middleware pipeline. These tests pin that a protected
/// HTTP workflow sees the authenticated user there, and that a shell without authentication still serves anonymous ones.
/// </summary>
public class ShellHttpWorkflowAuthorizationTests(ShellHttpWorkflowHostFixture host) : IClassFixture<ShellHttpWorkflowHostFixture>
{
    [Fact]
    public async Task AnonymousRequestToAuthorizedHttpWorkflowIsUnauthorized()
    {
        // Arrange
        using var client = host.CreateClient();

        // Act
        var response = await SendUntilRouteIsServedAsync(client, () => new(HttpMethod.Get, SmokeHttpWorkflows.AuthorizedUrl));

        // Assert
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task AuthenticatedRequestToAuthorizedHttpWorkflowIsServed()
    {
        // Arrange
        using var client = host.CreateClient();
        var accessToken = await LoginAsync(client);

        // Act
        var response = await SendUntilRouteIsServedAsync(client, () => new(HttpMethod.Get, SmokeHttpWorkflows.AuthorizedUrl)
        {
            Headers = { Authorization = new AuthenticationHeaderValue("Bearer", accessToken) }
        });

        // Assert
        Assert.NotEqual(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(SmokeHttpWorkflows.ResponseText, await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task ShellWithoutAuthenticationServesAnonymousHttpWorkflow()
    {
        // Arrange
        using var client = host.CreateClient();

        // Act
        var response = await SendUntilRouteIsServedAsync(client, () => new(HttpMethod.Get, SmokeHttpWorkflows.AnonymousUrlInShellWithoutAuthentication));

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(SmokeHttpWorkflows.ResponseText, await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task ShellWithExternalAuthenticationWithoutExplicitIdentityServesHttpWorkflow()
    {
        // Arrange
        using var client = host.CreateClient();

        // Act
        var response = await SendUntilRouteIsServedAsync(client, () => new(HttpMethod.Get, SmokeHttpWorkflows.AnonymousUrlInShellWithExternalAuthentication));

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(SmokeHttpWorkflows.ResponseText, await response.Content.ReadAsStringAsync());
    }

    private static async Task<string> LoginAsync(HttpClient client)
    {
        var response = await client.PostAsJsonAsync("/elsa/api/identity/login", new { username = "admin", password = "password" });
        response.EnsureSuccessStatusCode();
        var login = await response.Content.ReadFromJsonAsync<LoginResult>();
        Assert.False(string.IsNullOrWhiteSpace(login?.AccessToken), "The development admin user could not log in.");
        return login!.AccessToken!;
    }

    /// <summary>
    /// A shell activates on its first request and indexes code-first HTTP triggers while starting, so the route can
    /// briefly answer 404. Retry only that, so every other status is asserted as is.
    /// </summary>
    private static async Task<HttpResponseMessage> SendUntilRouteIsServedAsync(HttpClient client, Func<HttpRequestMessage> createRequest)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);

        while (true)
        {
            var response = await client.SendAsync(createRequest());

            if (response.StatusCode != HttpStatusCode.NotFound || DateTime.UtcNow > deadline)
                return response;

            await Task.Delay(TimeSpan.FromMilliseconds(250));
        }
    }

    [UsedImplicitly]
    private sealed record LoginResult(string? AccessToken);
}

/// <summary>
/// Boots the modular server with the smoke HTTP workflows enabled in the Default shell (which has authentication) and in
/// an extra shell at <c>/open</c> that has no authentication feature.
/// </summary>
public class ShellHttpWorkflowHostFixture : WebApplicationFactory<ModularServerHost>
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        builder.UseSetting("Nuplane:Setup:UseInMemoryStore", "true");
        builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            [$"CShells:Shells:Default:Features:{SmokeHttpWorkflowsFeature.Name}"] = "true",
            ["CShells:Shells:Open:Configuration:WebRouting:Path"] = SmokeHttpWorkflows.ShellWithoutAuthenticationPath,
            ["CShells:Shells:Open:Features:Resilience"] = "true",
            ["CShells:Shells:Open:Features:Http"] = "true",
            ["CShells:Shells:Open:Features:SqliteWorkflowPersistence:ConnectionString"] = "Data Source=elsa_smoke_open.db;Cache=Shared",
            [$"CShells:Shells:Open:Features:{SmokeHttpWorkflowsFeature.Name}"] = "true",
            ["CShells:Shells:ExternalAuth:Configuration:WebRouting:Path"] = SmokeHttpWorkflows.ShellWithExternalAuthenticationPath,
            ["CShells:Shells:ExternalAuth:Features:Resilience"] = "true",
            ["CShells:Shells:ExternalAuth:Features:Http"] = "true",
            ["CShells:Shells:ExternalAuth:Features:SqliteWorkflowPersistence:ConnectionString"] = "Data Source=elsa_smoke_external_auth.db;Cache=Shared",
            ["CShells:Shells:ExternalAuth:Features:OpenIdConnectExternalAuthentication"] = "true",
            ["CShells:Shells:ExternalAuth:Configuration:Identity:SigningKey"] = "smoke-test-signing-key-with-at-least-32-chars",
            [$"CShells:Shells:ExternalAuth:Features:{SmokeHttpWorkflowsFeature.Name}"] = "true"
        }));
    }
}

/// <summary>Registers the smoke HTTP workflows in a shell.</summary>
[ShellFeature(SmokeHttpWorkflowsFeature.Name, DependsOn = ["Http"])]
[UsedImplicitly]
public sealed class SmokeHttpWorkflowsFeature : IShellFeature
{
    public const string Name = "SmokeHttpWorkflows";

    public void ConfigureServices(IServiceCollection services)
    {
        services.AddWorkflow<AuthorizedSmokeHttpWorkflow>();
        services.AddWorkflow<AnonymousSmokeHttpWorkflow>();
    }
}

public static class SmokeHttpWorkflows
{
    public const string ResponseText = "served";
    public const string ShellWithoutAuthenticationPath = "open";
    public const string ShellWithExternalAuthenticationPath = "externalauth";
    public const string AuthorizedPath = "smoke/authorized";
    public const string AnonymousPath = "smoke/anonymous";
    public const string AuthorizedUrl = "/workflows/" + AuthorizedPath;
    public const string AnonymousUrlInShellWithoutAuthentication = "/" + ShellWithoutAuthenticationPath + "/workflows/" + AnonymousPath;
    public const string AnonymousUrlInShellWithExternalAuthentication = "/" + ShellWithExternalAuthenticationPath + "/workflows/" + AnonymousPath;

    public static IActivity Create(string path, bool authorize) => new Sequence
    {
        Activities =
        [
            new HttpEndpoint
            {
                Path = new(path),
                SupportedMethods = new([HttpMethods.Get]),
                Authorize = new(authorize),
                CanStartWorkflow = true
            },
            new WriteHttpResponse
            {
                Content = new(ResponseText),
                ContentType = new("text/plain"),
                StatusCode = new(HttpStatusCode.OK)
            }
        ]
    };
}

[UsedImplicitly]
public class AuthorizedSmokeHttpWorkflow : WorkflowBase
{
    protected override void Build(IWorkflowBuilder builder) => builder.Root = SmokeHttpWorkflows.Create(SmokeHttpWorkflows.AuthorizedPath, authorize: true);
}

[UsedImplicitly]
public class AnonymousSmokeHttpWorkflow : WorkflowBase
{
    protected override void Build(IWorkflowBuilder builder) => builder.Root = SmokeHttpWorkflows.Create(SmokeHttpWorkflows.AnonymousPath, authorize: false);
}
