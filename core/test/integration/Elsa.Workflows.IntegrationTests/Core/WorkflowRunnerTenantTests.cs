using Elsa.Common.Multitenancy;
using Elsa.Testing.Shared;
using Elsa.Workflows.Activities;
using Elsa.Workflows.Models;
using Elsa.Workflows.Options;
using Elsa.Workflows.Runtime;
using Elsa.Workflows.State;
using Microsoft.Extensions.DependencyInjection;
using Xunit.Abstractions;

namespace Elsa.Workflows.IntegrationTests.Core;

public class WorkflowRunnerTenantTests(ITestOutputHelper testOutputHelper)
{
    private readonly IServiceProvider _services = new TestApplicationBuilder(testOutputHelper).Build();

    [Fact(DisplayName = "A create-only start ignores the resume tenant and keeps the ambient tenant")]
    public async Task CreateOnlyStartUsesAmbientTenant()
    {
        // Arrange
        var (workflowGraph, workflowState) = await CreatePendingWorkflowAsync("create-only");
        var tenantAccessor = _services.GetRequiredService<ITenantAccessor>();
        using var _ = tenantAccessor.PushContext(new Tenant { Id = "tenant-a", Name = "Tenant A" });

        // Act: a new instance started under tenant-a, with a stale resume tenant on the options.
        var runner = _services.GetRequiredService<IWorkflowRunner>();
        var result = await runner.RunAsync(workflowGraph, workflowState, new RunWorkflowOptions
        {
            RequireNewInstance = true,
            TenantId = "tenant-b"
        });

        // Assert
        Assert.Equal("tenant-a", result.WorkflowExecutionContext.TenantId);
    }

    [Fact(DisplayName = "An execution with an instance tenant keeps that tenant even when the ambient tenant differs")]
    public async Task InstanceTenantTakesPrecedenceOverAmbientTenant()
    {
        // Arrange
        var (workflowGraph, workflowState) = await CreatePendingWorkflowAsync("resume");
        var tenantAccessor = _services.GetRequiredService<ITenantAccessor>();
        using var _ = tenantAccessor.PushContext(new Tenant { Id = "tenant-a", Name = "Tenant A" });

        // Act
        var runner = _services.GetRequiredService<IWorkflowRunner>();
        var result = await runner.RunAsync(workflowGraph, workflowState, new RunWorkflowOptions
        {
            TenantId = "tenant-b"
        });

        // Assert
        Assert.Equal("tenant-b", result.WorkflowExecutionContext.TenantId);
        var bookmark = new Bookmark
        {
            Id = "bookmark-1",
            Name = "test-bookmark",
            Hash = "test-bookmark-hash"
        };
        Assert.Equal("tenant-b", result.WorkflowExecutionContext.MapBookmark(bookmark).TenantId);
    }

    private async Task<(WorkflowGraph, WorkflowState)> CreatePendingWorkflowAsync(string instanceId)
    {
        await _services.PopulateRegistriesAsync();
        var workflow = new Workflow { Root = new WriteLine("Test") };
        var graphBuilder = _services.GetRequiredService<IWorkflowGraphBuilder>();
        var workflowGraph = await graphBuilder.BuildAsync(workflow);
        var stateExtractor = _services.GetRequiredService<IWorkflowStateExtractor>();
        var freshContext = await WorkflowExecutionContext.CreateAsync(_services, workflowGraph, instanceId);
        var workflowState = stateExtractor.Extract(freshContext);
        Assert.Equal(WorkflowSubStatus.Pending, workflowState.SubStatus);
        return (workflowGraph, workflowState);
    }
}
