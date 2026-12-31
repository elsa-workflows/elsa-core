using Elsa.Common.Multitenancy;
using Elsa.Extensions;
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
    private readonly IServiceProvider _services = new TestApplicationBuilder(testOutputHelper)
        .ConfigureElsa(elsa => elsa.UseWorkflowRuntime())
        .Build();

    [Fact(DisplayName = "A create-only start keeps the ambient tenant")]
    public async Task CreateOnlyStartUsesAmbientTenant()
    {
        // Arrange
        var (workflowGraph, workflowState) = await CreatePendingWorkflowAsync("create-only");
        var tenantAccessor = _services.GetRequiredService<ITenantAccessor>();
        using var _ = tenantAccessor.PushContext(new Tenant { Id = "tenant-a", Name = "Tenant A" });

        // Act: a new instance started under tenant-a.
        var runner = _services.GetRequiredService<IWorkflowRunner>();
        var result = await runner.RunAsync(workflowGraph, workflowState, new RunWorkflowOptions
        {
            RequireNewInstance = true
        });

        // Assert
        Assert.Equal("tenant-a", result.WorkflowExecutionContext.TenantId);
    }

    [Fact(DisplayName = "A resumed instance keeps the tenant carried by its state even when the ambient tenant differs")]
    public async Task StateTenantTakesPrecedenceOverAmbientTenant()
    {
        // Arrange
        var (workflowGraph, workflowState) = await CreatePendingWorkflowAsync("resume");
        workflowState.TenantId = "tenant-a";
        var tenantAccessor = _services.GetRequiredService<ITenantAccessor>();
        using var _ = tenantAccessor.PushContext(new Tenant { Id = "tenant-b", Name = "Tenant B" });

        // Act
        var runner = _services.GetRequiredService<IWorkflowRunner>();
        var result = await runner.RunAsync(workflowGraph, workflowState, new RunWorkflowOptions());

        // Assert
        Assert.Equal("tenant-a", result.WorkflowExecutionContext.TenantId);
        var bookmark = new Bookmark
        {
            Id = "bookmark-1",
            Name = "test-bookmark",
            Hash = "test-bookmark-hash"
        };
        Assert.Equal("tenant-a", result.WorkflowExecutionContext.MapBookmark(bookmark).TenantId);
    }

    [Fact(DisplayName = "A WorkflowHost resume keeps the tenant carried by its state even when the ambient tenant differs")]
    public async Task WorkflowHostResumeKeepsStateTenant()
    {
        // Arrange
        var (workflowGraph, workflowState) = await CreatePendingWorkflowAsync("host-resume");
        workflowState.TenantId = "tenant-a";
        workflowState.Status = WorkflowStatus.Running;
        var tenantAccessor = _services.GetRequiredService<ITenantAccessor>();
        using var _ = tenantAccessor.PushContext(new Tenant { Id = "tenant-b", Name = "Tenant B" });

        // Act: the obsolete WorkflowHost receives only a WorkflowState; the tenant must survive on it.
        var hostFactory = _services.GetRequiredService<IWorkflowHostFactory>();
        var host = await hostFactory.CreateAsync(workflowGraph, workflowState);
        var result = await host.RunWorkflowAsync();

        // Assert
        Assert.Equal("tenant-a", result.WorkflowExecutionContext.TenantId);
        var bookmark = new Bookmark
        {
            Id = "bookmark-1",
            Name = "test-bookmark",
            Hash = "test-bookmark-hash"
        };
        Assert.Equal("tenant-a", result.WorkflowExecutionContext.MapBookmark(bookmark).TenantId);
        Assert.Equal("tenant-a", result.WorkflowState.TenantId);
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
