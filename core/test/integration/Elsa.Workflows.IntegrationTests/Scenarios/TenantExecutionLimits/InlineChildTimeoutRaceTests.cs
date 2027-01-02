using Elsa.Common.Models;
using Elsa.Extensions;
using Elsa.Testing.Shared;
using Elsa.Workflows.Activities;
using Elsa.Workflows.Management;
using Elsa.Workflows.Management.Filters;
using Elsa.Workflows.Models;
using Elsa.Workflows.Runtime;
using Elsa.Workflows.Runtime.Activities;
using Elsa.Workflows.Runtime.Options;
using Elsa.Workflows.State;
using Microsoft.Extensions.DependencyInjection;
using Xunit.Abstractions;

namespace Elsa.Workflows.IntegrationTests.Scenarios.TenantExecutionLimits;

/// <summary>
/// Deterministic coverage for the inline-child Cancelled-vs-Faulted race (issue #9688).
/// </summary>
public class InlineChildTimeoutRaceTests(ITestOutputHelper testOutputHelper) : IAsyncLifetime
{
    private readonly IServiceProvider _services = new TestApplicationBuilder(testOutputHelper)
        .AddWorkflow<InlineCancelChildWorkflow>()
        .AddWorkflow<ExecuteInlineCancelChildWorkflow>()
        .AddActivitiesFrom<InlineCancelContinuationActivity>()
        .ConfigureServices(services => services.Configure<TenantExecutionLimitOptions>(options =>
            options.Default.MaxExecutionTime = TimeSpan.FromSeconds(1)))
        .Build();

    public async Task InitializeAsync() => await _services.PopulateRegistriesAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact(DisplayName = "An inline child cancelled on the cancel thread by the parent timeout is stored as cancelled")]
    public async Task InlineChild_ParentTimeout_InlineCancelContinuation_StoredChildStateIsCancelled()
    {
        // Arrange
        var starter = _services.GetRequiredService<IWorkflowStarter>();

        // Act
        var response = await starter.StartWorkflowAsync(new StartWorkflowRequest
        {
            WorkflowDefinitionHandle = WorkflowDefinitionHandle.ByDefinitionId(nameof(ExecuteInlineCancelChildWorkflow), VersionOptions.Published)
        });
        Assert.False(response.CannotStart);
        var parentId = Assert.IsType<string>(response.WorkflowInstanceId);

        var child = await WaitForChildAsync(parentId, nameof(InlineCancelChildWorkflow));

        // Assert
        Assert.Equal(WorkflowStatus.Finished, child.Status);
        Assert.Equal(WorkflowSubStatus.Cancelled, child.SubStatus);
        Assert.False(child.IsExecuting);
        Assert.Empty(child.Incidents);
    }

    private async Task<WorkflowState> WaitForChildAsync(string parentId, string definitionId)
    {
        var store = _services.GetRequiredService<IWorkflowInstanceStore>();
        var filter = new WorkflowInstanceFilter
        {
            DefinitionId = definitionId,
            ParentWorkflowInstanceIds = [parentId]
        };

        for (var attempt = 0; attempt < 600; attempt++)
        {
            var children = (await store.FindManyAsync(filter)).ToList();
            if (children.Count == 1 && children[0].WorkflowState.Status == WorkflowStatus.Finished)
            {
                return children[0].WorkflowState;
            }

            await Task.Delay(50);
        }

        var last = (await store.FindManyAsync(filter)).ToList();
        Assert.Fail($"Child did not finish. Found {last.Count} child instance(s)" +
                    (last.Count == 1 ? $": status {last[0].WorkflowState.Status}/{last[0].WorkflowState.SubStatus}, IsExecuting {last[0].WorkflowState.IsExecuting}" : "."));
        throw new InvalidOperationException();
    }
}

/// <summary>
/// Completes from a cancellation-token callback without <see cref="TaskCreationOptions.RunContinuationsAsynchronously"/>,
/// so the activity continuation (and the fault path) runs inline on the cancel thread.
/// </summary>
public class InlineCancelContinuationActivity : CodeActivity
{
    protected override async ValueTask ExecuteAsync(ActivityExecutionContext context)
    {
        var tcs = new TaskCompletionSource();
        using var registration = context.CancellationToken.Register(() => tcs.TrySetResult());
        await tcs.Task;
        context.CancellationToken.ThrowIfCancellationRequested();
    }
}

public class ExecuteInlineCancelChildWorkflow : WorkflowBase
{
    protected override void Build(IWorkflowBuilder builder)
    {
        builder.Root = new ExecuteWorkflow
        {
            WorkflowDefinitionId = new(nameof(InlineCancelChildWorkflow)),
            WaitForCompletion = new(true)
        };
    }
}

public class InlineCancelChildWorkflow : WorkflowBase
{
    protected override void Build(IWorkflowBuilder builder)
    {
        builder.Root = new InlineCancelContinuationActivity();
    }
}

public class ParentCallerCancellationTests(ITestOutputHelper testOutputHelper) : IAsyncLifetime
{
    private readonly IServiceProvider _services = new TestApplicationBuilder(testOutputHelper)
        .AddWorkflow<GatedChildWorkflow>()
        .AddWorkflow<ExecuteGatedChildWorkflow>()
        .AddActivitiesFrom<SignalThenWaitActivity>()
        .ConfigureServices(services => services.Configure<TenantExecutionLimitOptions>(options =>
            options.Default.MaxExecutionTime = TimeSpan.FromMinutes(5)))
        .Build();

    public async Task InitializeAsync() => await _services.PopulateRegistriesAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact(DisplayName = "Root-caller cancellation of a parent does not commit the inline child")]
    public async Task InlineChild_ParentCallerCancellation_ChildIsNotCommitted()
    {
        // Arrange
        SignalThenWaitActivity.Reset();
        using var cts = new CancellationTokenSource();
        var starter = _services.GetRequiredService<IWorkflowStarter>();
        var store = _services.GetRequiredService<IWorkflowInstanceStore>();

        // Act
        var startTask = starter.StartWorkflowAsync(new StartWorkflowRequest
        {
            WorkflowDefinitionHandle = WorkflowDefinitionHandle.ByDefinitionId(nameof(ExecuteGatedChildWorkflow), VersionOptions.Published)
        }, cts.Token);
        await SignalThenWaitActivity.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => startTask);

        var parents = (await store.FindManyAsync(new WorkflowInstanceFilter
        {
            DefinitionId = nameof(ExecuteGatedChildWorkflow)
        })).ToList();
        Assert.Single(parents);
        var parentId = parents[0].Id;

        var children = (await store.FindManyAsync(new WorkflowInstanceFilter
        {
            DefinitionId = nameof(GatedChildWorkflow),
            ParentWorkflowInstanceIds = [parentId]
        })).ToList();

        // Assert
        Assert.Empty(children);
        Assert.NotEqual(WorkflowStatus.Finished, parents[0].WorkflowState.Status);
    }
}

public class SignalThenWaitActivity : CodeActivity
{
    public static TaskCompletionSource Started { get; private set; } = CreateStarted();

    public static void Reset() => Started = CreateStarted();

    protected override async ValueTask ExecuteAsync(ActivityExecutionContext context)
    {
        Started.TrySetResult();
        await Task.Delay(Timeout.InfiniteTimeSpan, context.CancellationToken);
    }

    private static TaskCompletionSource CreateStarted() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);
}

public class ExecuteGatedChildWorkflow : WorkflowBase
{
    protected override void Build(IWorkflowBuilder builder)
    {
        builder.Root = new ExecuteWorkflow
        {
            WorkflowDefinitionId = new(nameof(GatedChildWorkflow)),
            WaitForCompletion = new(true)
        };
    }
}

public class GatedChildWorkflow : WorkflowBase
{
    protected override void Build(IWorkflowBuilder builder)
    {
        builder.Root = new SignalThenWaitActivity();
    }
}

public class TopLevelTimeoutTests(ITestOutputHelper testOutputHelper) : IAsyncLifetime
{
    private readonly IServiceProvider _services = new TestApplicationBuilder(testOutputHelper)
        .AddWorkflow<SlowChildWorkflow>()
        .AddActivitiesFrom<SlowActivity>()
        .ConfigureServices(services => services.Configure<TenantExecutionLimitOptions>(options =>
            options.Default.MaxExecutionTime = TimeSpan.FromSeconds(1)))
        .Build();

    public async Task InitializeAsync() => await _services.PopulateRegistriesAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact(DisplayName = "A top-level timeout Cancel() stores the instance as cancelled")]
    public async Task TopLevel_Timeout_StoredStateIsCancelled()
    {
        // Arrange
        var starter = _services.GetRequiredService<IWorkflowStarter>();

        // Act
        var response = await starter.StartWorkflowAsync(new StartWorkflowRequest
        {
            WorkflowDefinitionHandle = WorkflowDefinitionHandle.ByDefinitionId(nameof(SlowChildWorkflow), VersionOptions.Published)
        });
        Assert.False(response.CannotStart);
        var instanceId = Assert.IsType<string>(response.WorkflowInstanceId);

        var runtime = _services.GetRequiredService<IWorkflowRuntime>();
        var client = await runtime.CreateClientAsync(instanceId);
        WorkflowState state = await client.ExportStateAsync();
        for (var attempt = 0; attempt < 600 && state.Status != WorkflowStatus.Finished; attempt++)
        {
            await Task.Delay(50);
            state = await client.ExportStateAsync();
        }

        // Assert
        Assert.Equal(WorkflowStatus.Finished, state.Status);
        Assert.Equal(WorkflowSubStatus.Cancelled, state.SubStatus);
        Assert.False(state.IsExecuting);
    }
}
