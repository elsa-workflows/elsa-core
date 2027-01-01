using System.Net;
using System.Net.Http.Json;
using Elsa.Common.Services;
using Elsa.Extensions;
using Elsa.Features.Services;
using Elsa.Identity.Contracts;
using Elsa.Identity.Entities;
using Elsa.Identity.Features;
using Elsa.Identity.HostedServices;
using Elsa.Identity.Models;
using Elsa.Identity.Options;
using Elsa.Identity.Permissions;
using Elsa.UnitTests.Shared;
using FastEndpoints;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace Elsa.Identity.UnitTests.Endpoints;

/// <summary>
/// Access-token validation re-checks the permission stamp against the user's current grants.
/// </summary>
[Collection(nameof(FastEndpointsCollection))]
public sealed class PermissionStampEndpointTests : FastEndpointsHostTests
{
    private static readonly User Reader = new() { Id = "reader-id", Name = "reader", Roles = ["reader"] };
    private WebApplication _app = null!;
    private HttpClient _client = null!;
    private MemoryStore<Role> _roles = null!;

    public override async Task InitializeAsync()
    {
        (_app, _client, _roles) = await PermissionStampEndpointHost.StartAsync(Reader, stampEnabled: true);
    }

    protected override async Task DisposeHostAsync()
    {
        await PermissionStampEndpointHost.StopAsync(_app, _client);
    }

    [Fact]
    public async Task AnAccessTokenIsRejectedAfterTheRolePermissionsChange()
    {
        // Arrange
        var tokens = await PermissionStampEndpointHost.LoginAsync(_client, Reader);
        _roles.Save(new Role { Id = "reader", Name = "reader" }, x => x.Id);

        // Act
        var response = await PermissionStampEndpointHost.SendAuthorizedAsync(_client, HttpMethod.Get, "/identity/users", tokens.AccessToken);

        // Assert
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task AnAccessTokenStillWorksWhileTheStampMatches()
    {
        // Arrange
        var tokens = await PermissionStampEndpointHost.LoginAsync(_client, Reader);

        // Act
        var response = await PermissionStampEndpointHost.SendAuthorizedAsync(_client, HttpMethod.Get, "/identity/users", tokens.AccessToken);

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }
}

/// <summary>
/// With the stamp off, emptying a role's permissions does not change an already-issued access token.
/// </summary>
[Collection(nameof(FastEndpointsCollection))]
public sealed class PermissionStampDisabledEndpointTests : FastEndpointsHostTests
{
    private static readonly User Reader = new() { Id = "reader-id", Name = "reader", Roles = ["reader"] };
    private WebApplication _app = null!;
    private HttpClient _client = null!;
    private MemoryStore<Role> _roles = null!;

    public override async Task InitializeAsync()
    {
        (_app, _client, _roles) = await PermissionStampEndpointHost.StartAsync(Reader, stampEnabled: false);
    }

    protected override async Task DisposeHostAsync()
    {
        await PermissionStampEndpointHost.StopAsync(_app, _client);
    }

    [Fact]
    public async Task AnAccessTokenStillWorksAfterTheRolePermissionsChangeWhenTheStampIsDisabled()
    {
        // Arrange
        var tokens = await PermissionStampEndpointHost.LoginAsync(_client, Reader);
        _roles.Save(new Role { Id = "reader", Name = "reader" }, x => x.Id);

        // Act
        var response = await PermissionStampEndpointHost.SendAuthorizedAsync(_client, HttpMethod.Get, "/identity/users", tokens.AccessToken);

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }
}

file static class PermissionStampEndpointHost
{
    public static async Task<(WebApplication App, HttpClient Client, MemoryStore<Role> Roles)> StartAsync(User reader, bool stampEnabled)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseTestServer();
        var module = Substitute.For<IModule>();
        module.Services.Returns(builder.Services);
        new IdentityFeature(module) { TokenOptions = options => options.SigningKey = IdentityTokenTestConstants.SigningKey }.Apply();
        new DefaultAuthenticationFeature(module).Apply();

        foreach (var diagnostic in builder.Services.Where(x => x.ImplementationType?.Namespace == typeof(StoredPermissionValidator).Namespace).ToList())
        {
            builder.Services.Remove(diagnostic);
        }

        if (stampEnabled)
        {
            builder.Services.Configure<PermissionStampOptions>(options => options.IsEnabled = true);
        }

        builder.Services
            .AddSingleton<Elsa.Common.ISystemClock, Elsa.Common.Services.SystemClock>()
            .AddElsaAuthorization()
            .AddPermissionDescriptors<IdentityPermissionsDescriptorProvider>()
            .AddScoped<IUserCredentialsValidator, NameOnlyCredentialsValidator>()
            .AddFastEndpoints(options =>
            {
                options.Assemblies = [typeof(IdentityFeature).Assembly];
                options.Filter = x => x.Namespace is "Elsa.Identity.Endpoints.Login"
                    or "Elsa.Identity.Endpoints.Users.List";
            });

        var app = builder.Build();
        app.Services.GetRequiredService<MemoryStore<User>>().Save(reader, x => x.Id);
        var roles = app.Services.GetRequiredService<MemoryStore<Role>>();
        roles.Save(new Role { Id = "reader", Name = "reader", Permissions = ["identity/users:view"] }, x => x.Id);
        app.UseAuthentication();
        app.UseAuthorization();
        app.UseFastEndpoints();
        await app.StartAsync();
        return (app, app.GetTestClient(), roles);
    }

    public static async Task StopAsync(WebApplication app, HttpClient client)
    {
        client.Dispose();
        await app.StopAsync();
        await app.DisposeAsync();
    }

    public static async Task<IssuedTokens> LoginAsync(HttpClient client, User user) =>
        await ReadTokensAsync(await client.PostAsJsonAsync("/identity/login", new { username = user.Name, password = "unchecked" }));

    public static async Task<HttpResponseMessage> SendAuthorizedAsync(HttpClient client, HttpMethod method, string path, string accessToken)
    {
        using var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = new("Bearer", accessToken);
        return await client.SendAsync(request);
    }

    private static async Task<IssuedTokens> ReadTokensAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = (await response.Content.ReadFromJsonAsync<LoginResponse>())!;
        Assert.True(body.IsAuthenticated);
        return new(body.AccessToken!, body.RefreshToken!);
    }

    private sealed class NameOnlyCredentialsValidator(IUserProvider userProvider) : IUserCredentialsValidator
    {
        public async ValueTask<User?> ValidateAsync(string username, string password, CancellationToken cancellationToken = default) =>
            await userProvider.FindByNameAsync(username, cancellationToken);
    }
}
