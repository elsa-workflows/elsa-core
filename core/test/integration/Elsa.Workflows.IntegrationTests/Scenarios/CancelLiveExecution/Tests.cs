using Elsa.Common.Models;
using Elsa.Extensions;
using Elsa.Testing.Shared;
using Elsa.Workflows;
using Elsa.Workflows.Activities;
using Elsa.Workflows.Management;
using Elsa.Workflows.Management.Filters;
using Elsa.Workflows.Models;
using Elsa.Workflows.Runtime;
using Elsa.Workflows.Runtime.Activities;
using Elsa.Workflows.Runtime.Messages;
using Microsoft.Extensions.DependencyInjection;
using Xunit.Abstractions;

namespace Elsa.Workflows.IntegrationTests.Scenarios.CancelLiveExecution;

/// <summary>
/// Cancelling a running instance through the client stops the in-flight execution (issue #9691).
/// </summary>
public class Tests(ITestOutputHelper output) : IAsyncLifetime
{
    private readonly IServiceProvider _services = new TestApplicationBuilder(output)
        .AddActivitiesFrom<GatedWaitActivity>()
        .AddWorkflow<GatedWaitWorkflow>()
        .AddWorkflow<GatedChildWorkflow>()
        .AddWorkflow<ExecuteGatedChildWorkflow>()
        .AddWorkflow<SuspendedCancelWorkflow>()
        .Build();

    public Task InitializeAsync() => _services.PopulateRegistriesAsync();
    public Task DisposeAsync() => Task.CompletedTask;

    [Fact(DisplayName = "CancelAsync on an in-flight instance stops the run and stores Finished/Cancelled")]
    public async Task CancelAsync_InFlightInstance_StopsRunAndStoresCancelled()
    {
        // Arrange
        GatedWaitActivity.Reset();
        var runtime = _services.GetRequiredService<IWorkflowRuntime>();
        var registry = _services.GetRequiredService<IExecutionCycleRegistry>();
        var client = await runtime.CreateClientAsync();
        var run = client.CreateAndRunInstanceAsync(new()
        {
            WorkflowDefinitionHandle = WorkflowDefinitionHandle.ByDefinitionId(nameof(GatedWaitWorkflow), VersionOptions.Published)
        });
        await GatedWaitActivity.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));

        // Act
        await client.CancelAsync();
        await GatedWaitActivity.Cancelled.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await AwaitRunAsync(run);

        // Assert
        Assert.DoesNotContain(registry.ListActiveCycles(), cycle => cycle.WorkflowInstanceId == client.WorkflowInstanceId);
        var state = await client.ExportStateAsync();
        Assert.Equal(WorkflowStatus.Finished, state.Status);
        Assert.Equal(WorkflowSubStatus.Cancelled, state.SubStatus);
    }

    [Fact(DisplayName = "Cancelling a parent waiting on an inline child stores both as Cancelled")]
    public async Task CancelAsync_ParentWaitingOnInlineChild_StoresBothCancelled()
    {
        // Arrange
        GatedWaitActivity.Reset();
        var runtime = _services.GetRequiredService<IWorkflowRuntime>();
        var store = _services.GetRequiredService<IWorkflowInstanceStore>();
        var client = await runtime.CreateClientAsync();
        var run = client.CreateAndRunInstanceAsync(new()
        {
            WorkflowDefinitionHandle = WorkflowDefinitionHandle.ByDefinitionId(nameof(ExecuteGatedChildWorkflow), VersionOptions.Published)
        });
        await GatedWaitActivity.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var parentId = client.WorkflowInstanceId;

        // Act
        await client.CancelAsync();
        await AwaitRunAsync(run);

        // Assert
        var parent = await client.ExportStateAsync();
        Assert.Equal(WorkflowStatus.Finished, parent.Status);
        Assert.Equal(WorkflowSubStatus.Cancelled, parent.SubStatus);

        var children = (await store.FindManyAsync(new WorkflowInstanceFilter
        {
            DefinitionId = nameof(GatedChildWorkflow),
            ParentWorkflowInstanceIds = [parentId]
        })).ToList();
        var child = Assert.Single(children);
        Assert.Equal(WorkflowStatus.Finished, child.Status);
        Assert.Equal(WorkflowSubStatus.Cancelled, child.SubStatus);
    }

    [Fact(DisplayName = "CancelAsync on a suspended instance with no live cycle still stores Finished/Cancelled")]
    public async Task CancelAsync_SuspendedInstance_StoresCancelled()
    {
        // Arrange
        var runtime = _services.GetRequiredService<IWorkflowRuntime>();
        var registry = _services.GetRequiredService<IExecutionCycleRegistry>();
        var client = await runtime.CreateClientAsync();
        var suspended = await client.CreateAndRunInstanceAsync(new()
        {
            WorkflowDefinitionHandle = WorkflowDefinitionHandle.ByDefinitionId(nameof(SuspendedCancelWorkflow), VersionOptions.Published)
        });
        Assert.Equal(WorkflowSubStatus.Suspended, suspended.SubStatus);
        Assert.DoesNotContain(registry.ListActiveCycles(), cycle => cycle.WorkflowInstanceId == client.WorkflowInstanceId);

        // Act
        await client.CancelAsync();

        // Assert
        var state = await client.ExportStateAsync();
        Assert.Equal(WorkflowStatus.Finished, state.Status);
        Assert.Equal(WorkflowSubStatus.Cancelled, state.SubStatus);
    }

    private static async Task AwaitRunAsync(Task<RunWorkflowInstanceResponse> run)
    {
        try
        {
            await run.WaitAsync(TimeSpan.FromSeconds(10));
        }
        catch (OperationCanceledException)
        {
            // A token-honouring live run surfaces cancellation after Cancel().
        }
    }
}

/// <summary>
/// Signals start, then waits until its activity token is cancelled.
/// </summary>
public class GatedWaitActivity : CodeActivity
{
    public static TaskCompletionSource Started { get; private set; } = CreateGate();
    public static TaskCompletionSource Cancelled { get; private set; } = CreateGate();

    public static void Reset()
    {
        Started = CreateGate();
        Cancelled = CreateGate();
    }

    protected override async ValueTask ExecuteAsync(ActivityExecutionContext context)
    {
        using var registration = context.CancellationToken.Register(() => Cancelled.TrySetResult());
        Started.TrySetResult();
        await Task.Delay(Timeout.InfiniteTimeSpan, context.CancellationToken);
    }

    private static TaskCompletionSource CreateGate() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);
}

public class GatedWaitWorkflow : WorkflowBase
{
    protected override void Build(IWorkflowBuilder builder) => builder.Root = new GatedWaitActivity();
}

public class GatedChildWorkflow : WorkflowBase
{
    protected override void Build(IWorkflowBuilder builder) => builder.Root = new GatedWaitActivity();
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

public class SuspendedCancelWorkflow : WorkflowBase
{
    protected override void Build(IWorkflowBuilder builder) => builder.Root = new Event("cancel-live-go");
}
