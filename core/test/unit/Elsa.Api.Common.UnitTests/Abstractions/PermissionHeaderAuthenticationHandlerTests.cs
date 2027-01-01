using System.Net;
using Elsa.Testing.Shared.Authorization;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Api.Common.UnitTests.Abstractions;

public class PermissionHeaderAuthenticationHandlerTests
{
    [Fact]
    public async Task Request_WithUserAndPermissions_OnTestServer_IsAuthenticated()
    {
        // Arrange
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseTestServer();
        AddHeaderAuthentication(builder.Services);

        await using var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapGet("/ping", () => "ok").RequireAuthorization();
        await app.StartAsync();

        using var request = new HttpRequestMessage(HttpMethod.Get, "/ping");
        request.Headers.Add(PermissionHeaderAuthenticationHandler.UserHeaderName, "test-user");
        request.Headers.Add(PermissionHeaderAuthenticationHandler.PermissionsHeaderName, "tests/alpha:view");

        // Act
        var response = await app.GetTestClient().SendAsync(request);

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Request_WithUserAndPermissions_OnNonTestServer_IsNotAuthenticated()
    {
        // Arrange
        var builder = WebApplication.CreateSlimBuilder();
        builder.Services.AddSingleton<IServer, StubServer>();
        AddHeaderAuthentication(builder.Services);

        await using var app = builder.Build();
        Assert.IsType<StubServer>(app.Services.GetService<IServer>());

        var httpContext = new DefaultHttpContext
        {
            RequestServices = app.Services
        };
        httpContext.Request.Headers[PermissionHeaderAuthenticationHandler.UserHeaderName] = "test-user";
        httpContext.Request.Headers[PermissionHeaderAuthenticationHandler.PermissionsHeaderName] = "tests/alpha:view";

        // Act
        var result = await httpContext.AuthenticateAsync(PermissionHeaderAuthenticationHandler.SchemeName);

        // Assert
        Assert.False(result.Succeeded);
        Assert.True(result.None);
    }

    private static void AddHeaderAuthentication(IServiceCollection services)
    {
        services
            .AddAuthentication(PermissionHeaderAuthenticationHandler.SchemeName)
            .AddScheme<AuthenticationSchemeOptions, PermissionHeaderAuthenticationHandler>(PermissionHeaderAuthenticationHandler.SchemeName, _ => { });
        services.AddAuthorization();
    }

    private sealed class StubServer : IServer
    {
        public IFeatureCollection Features { get; } = new FeatureCollection();

        public void Dispose()
        {
        }

        public Task StartAsync<TContext>(IHttpApplication<TContext> application, CancellationToken cancellationToken)
            where TContext : notnull
        {
            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken cancellationToken)
        {
            return Task.CompletedTask;
        }
    }
}
