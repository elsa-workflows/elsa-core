using System.Net;
using System.Net.Http.Json;
using Elsa.Common.Multitenancy;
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
public sealed class PermissionStampEndpointTests : IAsyncLifetime
{
    private static readonly User Reader = new() { Id = "reader-id", Name = "reader", Roles = ["reader"], TenantId = Tenant.DefaultTenantId };
    private WebApplication _app = null!;
    private HttpClient _client = null!;
    private MemoryStore<Role> _roles = null!;

    public async Task InitializeAsync()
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

        builder.Services.Configure<PermissionStampOptions>(options => options.IsEnabled = true);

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

        _app = builder.Build();
        _app.Services.GetRequiredService<MemoryStore<User>>().Save(Reader, x => x.Id);
        _roles = _app.Services.GetRequiredService<MemoryStore<Role>>();
        _roles.Save(new Role { Id = "reader", Name = "reader", Permissions = ["identity/users:view"] }, x => x.Id);
        _app.UseAuthentication();
        _app.UseAuthorization();
        _app.UseFastEndpoints();
        await _app.StartAsync();
        _client = _app.GetTestClient();
    }

    public async Task DisposeAsync()
    {
        FastEndpointsResolver.Reset();
        _client.Dispose();
        await _app.StopAsync();
        await _app.DisposeAsync();
    }

    [Fact]
    public async Task AnAccessTokenIsRejectedAfterTheRolePermissionsChange()
    {
        // Arrange
        var tokens = await LoginAsync(Reader);
        _roles.Save(new Role { Id = "reader", Name = "reader" }, x => x.Id);

        // Act
        var response = await SendAuthorizedAsync(HttpMethod.Get, "/identity/users", tokens.AccessToken);

        // Assert
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task AnAccessTokenStillWorksWhileTheStampMatches()
    {
        // Arrange
        var tokens = await LoginAsync(Reader);

        // Act
        var response = await SendAuthorizedAsync(HttpMethod.Get, "/identity/users", tokens.AccessToken);

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private async Task<IssuedTokens> LoginAsync(User user) =>
        await ReadTokensAsync(await _client.PostAsJsonAsync("/identity/login", new { username = user.Name, password = "unchecked" }));

    private async Task<HttpResponseMessage> SendAuthorizedAsync(HttpMethod method, string path, string accessToken)
    {
        using var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = new("Bearer", accessToken);
        return await _client.SendAsync(request);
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

/// <summary>
/// With the stamp off, emptying a role's permissions does not change an already-issued access token.
/// </summary>
[Collection(nameof(FastEndpointsCollection))]
public sealed class PermissionStampDisabledEndpointTests : IAsyncLifetime
{
    private static readonly User Reader = new() { Id = "reader-id", Name = "reader", Roles = ["reader"] };
    private WebApplication _app = null!;
    private HttpClient _client = null!;
    private MemoryStore<Role> _roles = null!;

    public async Task InitializeAsync()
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

        _app = builder.Build();
        _app.Services.GetRequiredService<MemoryStore<User>>().Save(Reader, x => x.Id);
        _roles = _app.Services.GetRequiredService<MemoryStore<Role>>();
        _roles.Save(new Role { Id = "reader", Name = "reader", Permissions = ["identity/users:view"] }, x => x.Id);
        _app.UseAuthentication();
        _app.UseAuthorization();
        _app.UseFastEndpoints();
        await _app.StartAsync();
        _client = _app.GetTestClient();
    }

    public async Task DisposeAsync()
    {
        FastEndpointsResolver.Reset();
        _client.Dispose();
        await _app.StopAsync();
        await _app.DisposeAsync();
    }

    [Fact]
    public async Task AnAccessTokenStillWorksAfterTheRolePermissionsChangeWhenTheStampIsDisabled()
    {
        // Arrange
        var tokens = await LoginAsync(Reader);
        _roles.Save(new Role { Id = "reader", Name = "reader" }, x => x.Id);

        // Act
        var response = await SendAuthorizedAsync(HttpMethod.Get, "/identity/users", tokens.AccessToken);

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private async Task<IssuedTokens> LoginAsync(User user) =>
        await ReadTokensAsync(await _client.PostAsJsonAsync("/identity/login", new { username = user.Name, password = "unchecked" }));

    private async Task<HttpResponseMessage> SendAuthorizedAsync(HttpMethod method, string path, string accessToken)
    {
        using var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = new("Bearer", accessToken);
        return await _client.SendAsync(request);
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
