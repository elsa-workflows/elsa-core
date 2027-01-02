using Elsa.Common;
using Elsa.Common.Models;
using Elsa.Extensions;
using Elsa.Testing.Shared;
using Elsa.Workflows;
using Elsa.Workflows.Activities;
using Elsa.Workflows.Management;
using Elsa.Workflows.Management.Filters;
using Elsa.Workflows.Models;
using Elsa.Workflows.Runtime;
using Elsa.Workflows.Runtime.Messages;
using Microsoft.Extensions.DependencyInjection;
using Xunit.Abstractions;

namespace Elsa.Workflows.IntegrationTests.GracefulShutdown;

/// <summary>
/// A user cancellation of a running instance must stay <see cref="WorkflowSubStatus.Cancelled"/>
/// and must not be requeued after drain.
/// </summary>
public class UserCancelDuringDrainTests
{
    private readonly ITestOutputHelper _testOutputHelper;
    private readonly IServiceProvider _services;
    private readonly IWorkflowRuntime _workflowRuntime;
    private readonly IDrainOrchestrator _orchestrator;

    public UserCancelDuringDrainTests(ITestOutputHelper testOutputHelper)
    {
        _testOutputHelper = testOutputHelper;
        _services = new TestApplicationBuilder(testOutputHelper)
            .AddActivitiesFrom<UserCancelDuringDrainTests>()
            .AddWorkflow<LongRunningObservableWorkflow>()
            .ConfigureElsa(elsa => elsa
                .UseWorkflowRuntime(runtime => runtime.ConfigureGracefulShutdown(o =>
                {
                    o.DrainDeadline = TimeSpan.FromMilliseconds(50);
                    o.IngressPauseTimeout = TimeSpan.FromMilliseconds(50);
                })))
            .Build();
        _workflowRuntime = _services.GetRequiredService<IWorkflowRuntime>();
        _orchestrator = _services.GetRequiredService<IDrainOrchestrator>();
    }

    [Fact(DisplayName = "User cancellation of a running instance is not promoted to Interrupted or requeued after drain")]
    public async Task NormalCancelThenDrainDoesNotRequeue()
    {
        await _services.PopulateRegistriesAsync();

        var client = await _workflowRuntime.CreateClientAsync();
        await client.CreateInstanceAsync(new CreateWorkflowInstanceRequest
        {
            WorkflowDefinitionHandle = WorkflowDefinitionHandle.ByDefinitionId(nameof(LongRunningObservableWorkflow), VersionOptions.Published)
        });

        var cycles = _services.GetRequiredService<IExecutionCycleRegistry>();
        var runTask = Task.Run(() => client.RunInstanceAsync(RunWorkflowInstanceRequest.Empty));
        await WaitUntilAsync(() => cycles.ActiveCount > 0, TimeSpan.FromSeconds(2));
        var originalHandle = Assert.Single(cycles.ListActiveCycles(), handle => handle.WorkflowInstanceId == client.WorkflowInstanceId);

        await client.CancelAsync();

        using var scope = _services.CreateScope();
        var instanceStore = scope.ServiceProvider.GetRequiredService<IWorkflowInstanceStore>();
        await WaitUntilAsync(async () =>
        {
            var current = await instanceStore.FindAsync(new WorkflowInstanceFilter { Id = client.WorkflowInstanceId });
            return current is { Status: WorkflowStatus.Finished, SubStatus: WorkflowSubStatus.Cancelled };
        }, TimeSpan.FromSeconds(10));

        try
        {
            await runTask.WaitAsync(TimeSpan.FromSeconds(5));
        }
        catch (OperationCanceledException)
        {
            // A token-honouring run surfaces OCE after Cancel().
        }

        await originalHandle.Disposed.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.DoesNotContain(cycles.ListActiveCycles(), handle => handle.Id == originalHandle.Id);

        await _orchestrator.DrainAsync(DrainTrigger.HostStopSignal);

        var instance = await instanceStore.FindAsync(new WorkflowInstanceFilter { Id = client.WorkflowInstanceId });
        Assert.NotNull(instance);
        Assert.Equal(WorkflowStatus.Finished, instance.Status);
        Assert.Equal(WorkflowSubStatus.Cancelled, instance.SubStatus);

        var restarter = new RecordingRestarter();
        var scanner = ActivatorUtilities.CreateInstance<Elsa.Workflows.Runtime.Services.InterruptedRecoveryScanner>(scope.ServiceProvider, restarter);
        var requeued = await scanner.ScanAndRequeueAsync(CancellationToken.None);

        Assert.Equal(0, requeued);
        Assert.Empty(restarter.RestartedIds);
    }

    [Fact(DisplayName = "User cancellation while the cycle is still active is not promoted to Interrupted or requeued after drain")]
    public async Task UserCancelWhileCycleActiveThenDrainDoesNotRequeue()
    {
        UserCancelDrainGate.Reset();
        var services = new TestApplicationBuilder(_testOutputHelper)
            .AddActivitiesFrom<UserCancelDrainWait>()
            .AddWorkflow<UserCancelDrainWorkflow>()
            .ConfigureElsa(elsa => elsa
                .UseWorkflowRuntime(runtime => runtime.ConfigureGracefulShutdown(o =>
                {
                    o.DrainDeadline = TimeSpan.FromMilliseconds(50);
                    o.IngressPauseTimeout = TimeSpan.FromMilliseconds(50);
                    o.InterruptOnHostStop = true;
                })))
            .Build();
        await services.PopulateRegistriesAsync();

        var runtime = services.GetRequiredService<IWorkflowRuntime>();
        var orchestrator = services.GetRequiredService<IDrainOrchestrator>();
        var cycles = services.GetRequiredService<IExecutionCycleRegistry>();
        var client = await runtime.CreateClientAsync();
        var runTask = client.CreateAndRunInstanceAsync(new()
        {
            WorkflowDefinitionHandle = WorkflowDefinitionHandle.ByDefinitionId(nameof(UserCancelDrainWorkflow), VersionOptions.Published)
        });
        await UserCancelDrainGate.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var originalHandle = Assert.Single(cycles.ListActiveCycles(), handle => handle.WorkflowInstanceId == client.WorkflowInstanceId);

        try
        {
            var cancelTask = client.CancelAsync();
            await WaitUntilAsync(() => originalHandle.IsCancelled, TimeSpan.FromSeconds(10));
            Assert.Contains(cycles.ListActiveCycles(), handle => handle.Id == originalHandle.Id);

            await orchestrator.DrainAsync(DrainTrigger.HostStopSignal);
            Assert.False(originalHandle.Disposed.IsCompleted);

            UserCancelDrainGate.Continue.TrySetResult();
            await cancelTask.WaitAsync(TimeSpan.FromSeconds(10));
            try
            {
                await runTask.WaitAsync(TimeSpan.FromSeconds(5));
            }
            catch (OperationCanceledException)
            {
                // A token-honouring run surfaces OCE after Cancel().
            }

            await originalHandle.Disposed.WaitAsync(TimeSpan.FromSeconds(5));

            using var scope = services.CreateScope();
            var instanceStore = scope.ServiceProvider.GetRequiredService<IWorkflowInstanceStore>();
            var instance = await instanceStore.FindAsync(new WorkflowInstanceFilter { Id = client.WorkflowInstanceId });
            Assert.NotNull(instance);
            Assert.Equal(WorkflowStatus.Finished, instance.Status);
            Assert.Equal(WorkflowSubStatus.Cancelled, instance.SubStatus);

            var restarter = new RecordingRestarter();
            var scanner = ActivatorUtilities.CreateInstance<Elsa.Workflows.Runtime.Services.InterruptedRecoveryScanner>(scope.ServiceProvider, restarter);
            var requeued = await scanner.ScanAndRequeueAsync(CancellationToken.None);

            Assert.Equal(0, requeued);
            Assert.Empty(restarter.RestartedIds);
        }
        finally
        {
            UserCancelDrainGate.Continue.TrySetResult();
        }
    }

    private static async Task WaitUntilAsync(Func<Task<bool>> condition, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (await condition())
                return;
            await Task.Delay(20);
        }

        throw new TimeoutException($"Condition was not met within {timeout}.");
    }

    private static Task WaitUntilAsync(Func<bool> condition, TimeSpan timeout) =>
        WaitUntilAsync(() => Task.FromResult(condition()), timeout);

    private sealed class RecordingRestarter : IWorkflowRestarter
    {
        public List<string> RestartedIds { get; } = new();

        public Task RestartWorkflowAsync(string workflowInstanceId, CancellationToken cancellationToken = default)
        {
            RestartedIds.Add(workflowInstanceId);
            return Task.CompletedTask;
        }
    }
}

/// <summary>Published definition used by <see cref="UserCancelDuringDrainTests"/>.</summary>
public class LongRunningObservableWorkflow : WorkflowBase
{
    protected override void Build(IWorkflowBuilder builder)
    {
        builder.Root = new ObservableActivity { DelayMs = 2000 };
    }
}

public static class UserCancelDrainGate
{
    public static TaskCompletionSource Started { get; private set; } = CreateGate();
    public static TaskCompletionSource Continue { get; private set; } = CreateGate();

    public static void Reset()
    {
        Started = CreateGate();
        Continue = CreateGate();
    }

    private static TaskCompletionSource CreateGate() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);
}

public class UserCancelDrainWait : CodeActivity
{
    protected override async ValueTask ExecuteAsync(ActivityExecutionContext context)
    {
        UserCancelDrainGate.Started.TrySetResult();
        await UserCancelDrainGate.Continue.Task;
    }
}

public class UserCancelDrainWorkflow : WorkflowBase
{
    protected override void Build(IWorkflowBuilder builder) => builder.Root = new UserCancelDrainWait();
}
