using System.Net;
using System.Net.Http.Json;
using Elsa.Authorization;
using Elsa.Common.Models;
using Elsa.Extensions;
using Elsa.Testing.Shared.Authorization;
using Elsa.UnitTests.Shared;
using Elsa.Workflows.Activities;
using Elsa.Workflows.Api.Features;
using Elsa.Workflows.Management;
using Elsa.Workflows.Models;
using Elsa.Workflows.Runtime;
using FastEndpoints;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace Elsa.Workflows.Api.UnitTests.Endpoints.WorkflowDefinitions;

[Collection(nameof(FastEndpointsCollection))]
public class ExecuteEndpointExceptionTests : IAsyncLifetime
{
    private const string Path = "/workflow-definitions/{0}/execute";
    private const string ExecutePermission = "workflows/definitions:execute";
    private const string DefinitionId = "endpoint-exception";
    private WebApplication _app = null!;
    private bool _wasSecurityEnabled;

    public async Task InitializeAsync()
    {
        _wasSecurityEnabled = EndpointSecurityOptions.SecurityIsEnabled;
        EndpointSecurityOptions.SecurityIsEnabled = true;

        var definitions = Substitute.For<IWorkflowDefinitionService>();
        var workflow = Workflow.FromActivity(new WriteLine("Hello"));
        var graph = new WorkflowGraph(workflow, new ActivityNode(workflow, string.Empty), []);
        definitions.FindWorkflowGraphAsync(DefinitionId, Arg.Any<VersionOptions>(), Arg.Any<CancellationToken>())
            .Returns(graph);

        var starter = Substitute.For<IWorkflowStarter>();
        starter.StartWorkflowAsync(Arg.Any<StartWorkflowRequest>(), Arg.Any<CancellationToken>())
            .Returns<StartWorkflowResponse>(_ => throw new InvalidOperationException("endpoint failure"));

        try
        {
            var builder = WebApplication.CreateSlimBuilder();
            builder.WebHost.UseTestServer();
            builder.Services.AddFastEndpoints(options =>
            {
                options.Assemblies = [typeof(WorkflowsApiFeature).Assembly];
                options.Filter = type => type.Namespace == "Elsa.Workflows.Api.Endpoints.WorkflowDefinitions.Execute";
            });
            builder.Services.AddElsa(elsa => elsa.UseWorkflowsApi());
            builder.Services.AddSingleton(definitions);
            builder.Services.AddScoped<IWorkflowStarter>(_ => starter);
            builder.Services
                .AddAuthentication(PermissionHeaderAuthenticationHandler.SchemeName)
                .AddScheme<AuthenticationSchemeOptions, PermissionHeaderAuthenticationHandler>(PermissionHeaderAuthenticationHandler.SchemeName, _ => { });
            builder.Services.AddAuthorization();

            _app = builder.Build();
            _app.UseDefaultExceptionHandler();
            _app.UseAuthentication();
            _app.UseAuthorization();
            _app.UseFastEndpoints();
            await _app.StartAsync();
        }
        catch
        {
            EndpointSecurityOptions.SecurityIsEnabled = _wasSecurityEnabled;
            throw;
        }
    }

    public async Task DisposeAsync()
    {
        EndpointSecurityOptions.SecurityIsEnabled = _wasSecurityEnabled;
        FastEndpointsResolver.Reset();
        await _app.StopAsync();
        await _app.DisposeAsync();
    }

    [Theory]
    [InlineData("GET")]
    [InlineData("POST")]
    public async Task Execute_WhenStarterThrows_ReturnsInternalServerError(string method)
    {
        var httpMethod = new HttpMethod(method);
        using var request = new HttpRequestMessage(httpMethod, string.Format(Path, DefinitionId));
        request.Headers.Add(PermissionHeaderAuthenticationHandler.PermissionsHeaderName, ExecutePermission);
        request.Headers.Add(PermissionHeaderAuthenticationHandler.UserHeaderName, "test-user");

        if (method == "POST")
        {
            request.Content = JsonContent.Create(new { });
        }

        using var response = await _app.GetTestClient().SendAsync(request);

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
    }
}
