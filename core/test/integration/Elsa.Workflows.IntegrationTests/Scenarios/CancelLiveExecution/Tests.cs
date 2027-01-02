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
using Elsa.Workflows.Runtime.Options;
using Elsa.Workflows.Runtime.Services;
using Elsa.Workflows.State;
using Microsoft.Extensions.DependencyInjection;
using Xunit.Abstractions;

namespace Elsa.Workflows.IntegrationTests.Scenarios.CancelLiveExecution;

/// <summary>
/// Cancelling a running instance through the client stops the in-flight execution (issue #9691).
/// </summary>
[Collection(nameof(CancelLiveExecution))]
public class Tests(ITestOutputHelper output) : IAsyncLifetime
{
    private readonly IServiceProvider _services = new TestApplicationBuilder(output)
        .AddActivitiesFrom<GatedWaitActivity>()
        .AddActivitiesFrom<TokenIgnoringGatedActivity>()
        .AddWorkflow<GatedWaitWorkflow>()
        .AddWorkflow<GatedChildWorkflow>()
        .AddWorkflow<ExecuteGatedChildWorkflow>()
        .AddWorkflow<SuspendedCancelWorkflow>()
        .AddWorkflow<TokenIgnoringGatedWorkflow>()
        .Build();

    public Task InitializeAsync() => _services.PopulateRegistriesAsync();
    public async Task DisposeAsync() => await ((IAsyncDisposable)_services).DisposeAsync();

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

    [Fact(DisplayName = "CancelAsync of a token-ignoring in-flight instance persists Cancelled after the cycle unwinds past the settle bound")]
    public async Task CancelAsync_TokenIgnoringInFlight_PersistsCancelledAfterUnwind()
    {
        // Arrange
        TokenIgnoringGatedActivity.Reset();
        var services = CreateServices(TimeSpan.FromMilliseconds(50));
        await services.PopulateRegistriesAsync();
        try
        {
            var runtime = services.GetRequiredService<IWorkflowRuntime>();
            var client = await runtime.CreateClientAsync();
            var run = client.CreateAndRunInstanceAsync(new()
            {
                WorkflowDefinitionHandle = WorkflowDefinitionHandle.ByDefinitionId(nameof(TokenIgnoringGatedWorkflow), VersionOptions.Published)
            });
            await TokenIgnoringGatedActivity.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));

            // Act: CancelAsync returns while the activity is still ignoring its token.
            await client.CancelAsync();
            Assert.False(TokenIgnoringGatedActivity.Released.Task.IsCompleted);
            var pending = await client.ExportStateAsync();
            Assert.Equal(WorkflowStatus.Running, pending.Status);

            TokenIgnoringGatedActivity.Released.TrySetResult();
            await AwaitRunAsync(run);

            // Assert: the timeout continuation persisted Cancelled once the cycle unwound.
            var state = await WaitForCancelledAsync(client);
            Assert.Equal(WorkflowStatus.Finished, state.Status);
            Assert.Equal(WorkflowSubStatus.Cancelled, state.SubStatus);
        }
        finally
        {
            TokenIgnoringGatedActivity.Released.TrySetResult();
            await ((IAsyncDisposable)services).DisposeAsync();
        }
    }

    [Fact(DisplayName = "Cancelling the caller token after the live cycle is signalled still persists Cancelled when it unwinds")]
    public async Task CancelAsync_CallerTokenCancelledAfterSignal_PersistsCancelledAfterUnwind()
    {
        // Arrange
        TokenIgnoringGatedActivity.Reset();
        var runtime = _services.GetRequiredService<IWorkflowRuntime>();
        var registry = _services.GetRequiredService<IExecutionCycleRegistry>();
        var client = await runtime.CreateClientAsync();
        var run = client.CreateAndRunInstanceAsync(new()
        {
            WorkflowDefinitionHandle = WorkflowDefinitionHandle.ByDefinitionId(nameof(TokenIgnoringGatedWorkflow), VersionOptions.Published)
        });
        await TokenIgnoringGatedActivity.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));

        try
        {
            using var cts = new CancellationTokenSource();

            // Act: CancelAsync signals the cycle, then the caller token is cancelled while it waits to unwind.
            var cancel = client.CancelAsync(cts.Token);
            await WaitUntilAsync(() =>
            {
                foreach (var cycle in registry.ListActiveCycles())
                {
                    if (cycle.WorkflowInstanceId == client.WorkflowInstanceId && cycle.IsCancelled)
                    {
                        return true;
                    }
                }

                return false;
            }, TimeSpan.FromSeconds(10));

            await cts.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancel.WaitAsync(TimeSpan.FromSeconds(10)));
            Assert.False(TokenIgnoringGatedActivity.Released.Task.IsCompleted);
            var pending = await client.ExportStateAsync();
            Assert.Equal(WorkflowStatus.Running, pending.Status);

            TokenIgnoringGatedActivity.Released.TrySetResult();
            await AwaitRunAsync(run);

            // Assert: the cancellation-independent continuation persisted Cancelled once the cycle unwound.
            var state = await WaitForCancelledAsync(client);
            Assert.Equal(WorkflowStatus.Finished, state.Status);
            Assert.Equal(WorkflowSubStatus.Cancelled, state.SubStatus);
        }
        finally
        {
            TokenIgnoringGatedActivity.Released.TrySetResult();
        }
    }

    [Fact(DisplayName = "A second CancelAsync of an already-cancelling cycle waits for unwind and does not persist concurrently")]
    public async Task CancelAsync_OverlappingSecondCancel_DoesNotPersistWhileFirstUnwinds()
    {
        // Arrange
        TokenIgnoringGatedActivity.Reset();
        var runtime = _services.GetRequiredService<IWorkflowRuntime>();
        var registry = _services.GetRequiredService<IExecutionCycleRegistry>();
        var client = await runtime.CreateClientAsync();
        var run = client.CreateAndRunInstanceAsync(new()
        {
            WorkflowDefinitionHandle = WorkflowDefinitionHandle.ByDefinitionId(nameof(TokenIgnoringGatedWorkflow), VersionOptions.Published)
        });
        await TokenIgnoringGatedActivity.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));

        try
        {
            // Act
            var first = client.CancelAsync();
            await WaitUntilAsync(() =>
            {
                foreach (var cycle in registry.ListActiveCycles())
                {
                    if (cycle.WorkflowInstanceId == client.WorkflowInstanceId && cycle.IsCancelled)
                    {
                        return true;
                    }
                }

                return false;
            }, TimeSpan.FromSeconds(10));

            var second = client.CancelAsync();
            Assert.False(TokenIgnoringGatedActivity.Released.Task.IsCompleted);
            var mid = await client.ExportStateAsync();
            Assert.Equal(WorkflowStatus.Running, mid.Status);

            TokenIgnoringGatedActivity.Released.TrySetResult();
            await first.WaitAsync(TimeSpan.FromSeconds(10));
            await second.WaitAsync(TimeSpan.FromSeconds(10));
            await AwaitRunAsync(run);

            // Assert
            var state = await WaitForCancelledAsync(client);
            Assert.Equal(WorkflowStatus.Finished, state.Status);
            Assert.Equal(WorkflowSubStatus.Cancelled, state.SubStatus);
        }
        finally
        {
            TokenIgnoringGatedActivity.Released.TrySetResult();
        }
    }

    [Fact(DisplayName = "DeleteAsync while a deferred cancel persist is pending does not re-insert the deleted row")]
    public async Task DeleteAsync_WhileDeferredPersistPending_DoesNotReinsertDeletedRow()
    {
        // Arrange: the activity honours cancel but holds the cycle until the test allows unwind, so the live
        // run never commits. That isolates the deferred persist vs delete serialization from #9699.
        HoldAfterCancelActivity.Reset();
        var services = CreateServices(TimeSpan.FromMilliseconds(50));
        await services.PopulateRegistriesAsync();
        try
        {
            var runtime = services.GetRequiredService<IWorkflowRuntime>();
            var store = services.GetRequiredService<IWorkflowInstanceStore>();
            var registry = services.GetRequiredService<IExecutionCycleRegistry>();
            var client = await runtime.CreateClientAsync();
            var run = client.CreateAndRunInstanceAsync(new()
            {
                WorkflowDefinitionHandle = WorkflowDefinitionHandle.ByDefinitionId(nameof(HoldAfterCancelWorkflow), VersionOptions.Published)
            });
            await HoldAfterCancelActivity.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));

            // Act: settle times out while the cycle is held, so cancel attaches a deferred persist.
            await client.CancelAsync();
            var pending = await client.ExportStateAsync();
            Assert.Equal(WorkflowStatus.Running, pending.Status);

            var deleted = await client.DeleteAsync().WaitAsync(TimeSpan.FromSeconds(10));
            Assert.True(deleted);
            Assert.Null(await store.FindAsync(new WorkflowInstanceFilter { Id = client.WorkflowInstanceId }));

            HoldAfterCancelActivity.HoldUnwind.TrySetResult();
            await AwaitRunAsync(run);
            await WaitUntilAsync(() =>
            {
                foreach (var cycle in registry.ListActiveCycles())
                {
                    if (cycle.WorkflowInstanceId == client.WorkflowInstanceId)
                    {
                        return false;
                    }
                }

                return true;
            }, TimeSpan.FromSeconds(10));

            // Assert: after unwind, the deferred persist reloads under the same lock and must not insert the row.
            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(2);
            while (DateTime.UtcNow < deadline)
            {
                Assert.Null(await store.FindAsync(new WorkflowInstanceFilter { Id = client.WorkflowInstanceId }));
                await Task.Delay(20);
            }
        }
        finally
        {
            HoldAfterCancelActivity.HoldUnwind.TrySetResult();
            await ((IAsyncDisposable)services).DisposeAsync();
        }
    }

    private IServiceProvider CreateServices(TimeSpan settleTimeout)
    {
        return new TestApplicationBuilder(output)
            .AddActivitiesFrom<GatedWaitActivity>()
            .AddActivitiesFrom<TokenIgnoringGatedActivity>()
            .AddActivitiesFrom<HoldAfterCancelActivity>()
            .AddWorkflow<GatedWaitWorkflow>()
            .AddWorkflow<GatedChildWorkflow>()
            .AddWorkflow<ExecuteGatedChildWorkflow>()
            .AddWorkflow<SuspendedCancelWorkflow>()
            .AddWorkflow<TokenIgnoringGatedWorkflow>()
            .AddWorkflow<HoldAfterCancelWorkflow>()
            .ConfigureServices(services => services.Configure<LiveExecutionCancelOptions>(options =>
            {
                options.SettleTimeout = settleTimeout;
            }))
            .Build();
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

    private static async Task<WorkflowState> WaitForCancelledAsync(IWorkflowClient client)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (DateTime.UtcNow < deadline)
        {
            var state = await client.ExportStateAsync();
            if (state is { Status: WorkflowStatus.Finished, SubStatus: WorkflowSubStatus.Cancelled })
            {
                return state;
            }

            await Task.Delay(20);
        }

        return await client.ExportStateAsync();
    }

    private static async Task WaitUntilAsync(Func<bool> condition, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (condition())
            {
                return;
            }

            await Task.Delay(20);
        }

        throw new TimeoutException($"Condition was not met within {timeout}.");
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

/// <summary>
/// Signals start, then ignores its activity token until the test releases it.
/// </summary>
public class TokenIgnoringGatedActivity : CodeActivity
{
    public static TaskCompletionSource Started { get; private set; } = CreateGate();
    public static TaskCompletionSource Released { get; private set; } = CreateGate();

    public static void Reset()
    {
        Started = CreateGate();
        Released = CreateGate();
    }

    protected override async ValueTask ExecuteAsync(ActivityExecutionContext context)
    {
        Started.TrySetResult();
        await Released.Task;
    }

    private static TaskCompletionSource CreateGate() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);
}

public class TokenIgnoringGatedWorkflow : WorkflowBase
{
    protected override void Build(IWorkflowBuilder builder) => builder.Root = new TokenIgnoringGatedActivity();
}

/// <summary>
/// Honours cancel, then holds the cycle until the test allows unwind so the live run does not commit.
/// </summary>
public class HoldAfterCancelActivity : CodeActivity
{
    public static TaskCompletionSource Started { get; private set; } = CreateGate();
    public static TaskCompletionSource HoldUnwind { get; private set; } = CreateGate();

    public static void Reset()
    {
        Started = CreateGate();
        HoldUnwind = CreateGate();
    }

    protected override async ValueTask ExecuteAsync(ActivityExecutionContext context)
    {
        Started.TrySetResult();
        try
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, context.CancellationToken);
        }
        catch (OperationCanceledException) when (context.CancellationToken.IsCancellationRequested)
        {
            await HoldUnwind.Task;
            throw;
        }
    }

    private static TaskCompletionSource CreateGate() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);
}

public class HoldAfterCancelWorkflow : WorkflowBase
{
    protected override void Build(IWorkflowBuilder builder) => builder.Root = new HoldAfterCancelActivity();
}

[CollectionDefinition(nameof(CancelLiveExecution), DisableParallelization = true)]
public class CancelLiveExecutionCollection;
