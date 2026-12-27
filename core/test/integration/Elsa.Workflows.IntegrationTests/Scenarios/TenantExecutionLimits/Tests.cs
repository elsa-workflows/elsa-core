using Elsa.Common.Models;
using Elsa.Extensions;
using Elsa.Testing.Shared;
using Elsa.Workflows.Models;
using Elsa.Workflows.Activities;
using Elsa.Workflows.Management;
using Elsa.Workflows.Management.Filters;
using Elsa.Workflows.Runtime;
using Elsa.Workflows.Runtime.Activities;
using Elsa.Workflows.Runtime.Options;
using Elsa.Workflows.State;
using Microsoft.Extensions.DependencyInjection;
using Xunit.Abstractions;

namespace Elsa.Workflows.IntegrationTests.Scenarios.TenantExecutionLimits;

/// <summary>
/// Per-tenant execution limits against stored workflow state (issue #9219).
/// </summary>
public class Tests(ITestOutputHelper testOutputHelper) : IAsyncLifetime
{
    private readonly IServiceProvider _services = new TestApplicationBuilder(testOutputHelper)
        .AddWorkflow<SlowChildWorkflow>()
        .AddWorkflow<ExecuteSlowChildWorkflow>()
        .AddActivitiesFrom<SlowActivity>()
        .ConfigureServices(services => services.Configure<TenantExecutionLimitOptions>(options =>
            // Long enough for the child to start under CI load; the child activity runs far longer.
            options.Default.MaxExecutionTime = TimeSpan.FromSeconds(5)))
        .Build();

    public async Task InitializeAsync() => await _services.PopulateRegistriesAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact(DisplayName = "An inline child cancelled by the parent execution timeout is stored as cancelled")]
    public async Task InlineChild_ParentTimeout_StoredChildStateIsCancelled()
    {
        var starter = _services.GetRequiredService<IWorkflowStarter>();
        var response = await starter.StartWorkflowAsync(new StartWorkflowRequest
        {
            WorkflowDefinitionHandle = WorkflowDefinitionHandle.ByDefinitionId(nameof(ExecuteSlowChildWorkflow), VersionOptions.Published)
        });
        Assert.False(response.CannotStart);
        var parentId = Assert.IsType<string>(response.WorkflowInstanceId);

        // The child runs inline inside the parent execution, so the parent timeout cancels both.
        // The stored child must be terminal Cancelled, not left in its start snapshot (IsExecuting)
        // for interrupted-workflow recovery to run later.
        var child = await WaitForChildAsync(parentId);
        Assert.Equal(WorkflowStatus.Finished, child.Status);
        Assert.Equal(WorkflowSubStatus.Cancelled, child.SubStatus);
        Assert.False(child.IsExecuting);

        var parent = await ExportStateAsync(parentId);
        for (var attempt = 0; attempt < 600 && parent.Status != WorkflowStatus.Finished; attempt++)
        {
            await Task.Delay(50);
            parent = await ExportStateAsync(parentId);
        }
        Assert.Equal(WorkflowStatus.Finished, parent.Status);
        Assert.Equal(WorkflowSubStatus.Cancelled, parent.SubStatus);
    }

    private async Task<WorkflowState> WaitForChildAsync(string parentId)
    {
        var store = _services.GetRequiredService<IWorkflowInstanceStore>();
        var filter = new WorkflowInstanceFilter
        {
            DefinitionId = nameof(SlowChildWorkflow),
            ParentWorkflowInstanceIds = [parentId]
        };

        for (var attempt = 0; attempt < 600; attempt++)
        {
            var children = (await store.FindManyAsync(filter)).ToList();
            if (children.Count == 1 && children[0].WorkflowState.Status == WorkflowStatus.Finished)
                return children[0].WorkflowState;
            await Task.Delay(50);
        }

        var last = (await store.FindManyAsync(filter)).ToList();
        Assert.Fail($"Child did not finish. Found {last.Count} child instance(s)" +
                    (last.Count == 1 ? $": status {last[0].WorkflowState.Status}/{last[0].WorkflowState.SubStatus}, IsExecuting {last[0].WorkflowState.IsExecuting}" : "."));
        throw new InvalidOperationException();
    }

    private async Task<WorkflowState> ExportStateAsync(string instanceId)
    {
        var runtime = _services.GetRequiredService<IWorkflowRuntime>();
        var client = await runtime.CreateClientAsync(instanceId);
        return await client.ExportStateAsync();
    }
}

public class ExecuteSlowChildWorkflow : WorkflowBase
{
    protected override void Build(IWorkflowBuilder builder)
    {
        builder.Root = new ExecuteWorkflow
        {
            WorkflowDefinitionId = new(nameof(SlowChildWorkflow)),
            WaitForCompletion = new(true)
        };
    }
}

public class SlowChildWorkflow : WorkflowBase
{
    protected override void Build(IWorkflowBuilder builder)
    {
        builder.Root = new SlowActivity();
    }
}

/// <summary>Runs until cancelled, surfacing the cancellation as an <see cref="OperationCanceledException"/>.</summary>
public class SlowActivity : CodeActivity
{
    protected override async ValueTask ExecuteAsync(ActivityExecutionContext context)
    {
        await Task.Delay(TimeSpan.FromSeconds(30), context.CancellationToken);
    }
}
