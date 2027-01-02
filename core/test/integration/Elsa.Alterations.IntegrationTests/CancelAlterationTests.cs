using Elsa.Alterations.AlterationTypes;
using Elsa.Alterations.Core.Abstractions;
using Elsa.Alterations.Core.Contexts;
using Elsa.Alterations.Core.Contracts;
using Elsa.Alterations.Extensions;
using Elsa.Common.Models;
using Elsa.Extensions;
using Elsa.Testing.Shared;
using Elsa.Workflows;
using Elsa.Workflows.Activities;
using Elsa.Workflows.Models;
using Elsa.Workflows.Runtime;
using Elsa.Workflows.Runtime.Activities;
using Elsa.Workflows.Runtime.Messages;
using Elsa.Workflows.Runtime.Services;
using Elsa.Workflows.State;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit.Abstractions;

namespace Elsa.Alterations.IntegrationTests;

public sealed class CancelAlterationTests(ITestOutputHelper output) : IAsyncLifetime
{
    private readonly IServiceProvider _services = new TestApplicationBuilder(output)
        .ConfigureElsa(elsa => elsa.UseAlterations(alterations => alterations.AddAlteration<RecordedStep, RecordedStepHandler>()))
        .AddActivitiesFrom<CancelAlterationGatedActivity>()
        .AddActivitiesFrom<CancelAlterationTokenIgnoringActivity>()
        .AddWorkflow<CancelAlterationWorkflow>()
        .AddWorkflow<CancelAlterationGatedWorkflow>()
        .AddWorkflow<CancelAlterationTokenIgnoringWorkflow>()
        .Build();

    public Task InitializeAsync() => _services.PopulateRegistriesAsync();
    public async Task DisposeAsync() => await ((IAsyncDisposable)_services).DisposeAsync();

    [Fact(DisplayName = "The Cancel alteration persists a suspended instance as Finished/Cancelled")]
    public async Task CancelAlterationPersistsFinishedCancelled()
    {
        // Arrange
        var client = await _services.GetRequiredService<IWorkflowRuntime>().CreateClientAsync();
        var suspended = await client.CreateAndRunInstanceAsync(new()
        {
            WorkflowDefinitionHandle = WorkflowDefinitionHandle.ByDefinitionId(nameof(CancelAlterationWorkflow), VersionOptions.Published)
        });
        Assert.Equal(WorkflowSubStatus.Suspended, suspended.SubStatus);

        // Act
        var results = await _services.GetRequiredService<IAlterationRunner>().RunAsync([client.WorkflowInstanceId], [new Cancel()]);

        // Assert
        Assert.True(Assert.Single(results).IsSuccessful);
        var state = await client.ExportStateAsync();
        Assert.Equal((WorkflowStatus.Finished, WorkflowSubStatus.Cancelled), (state.Status, state.SubStatus));
    }

    [Fact(DisplayName = "The Cancel alteration stops an in-flight instance and stores Finished/Cancelled")]
    public async Task CancelAlteration_InFlightInstance_StopsRunAndStoresCancelled()
    {
        // Arrange
        CancelAlterationGatedActivity.Reset();
        var runtime = _services.GetRequiredService<IWorkflowRuntime>();
        var registry = _services.GetRequiredService<IExecutionCycleRegistry>();
        var client = await runtime.CreateClientAsync();
        var run = client.CreateAndRunInstanceAsync(new()
        {
            WorkflowDefinitionHandle = WorkflowDefinitionHandle.ByDefinitionId(nameof(CancelAlterationGatedWorkflow), VersionOptions.Published)
        });
        await CancelAlterationGatedActivity.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));

        // Act
        var results = await _services.GetRequiredService<IAlterationRunner>().RunAsync([client.WorkflowInstanceId], [new Cancel()]);
        await CancelAlterationGatedActivity.Cancelled.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await AwaitRunAsync(run);

        // Assert
        Assert.True(Assert.Single(results).IsSuccessful);
        Assert.DoesNotContain(registry.ListActiveCycles(), cycle => cycle.WorkflowInstanceId == client.WorkflowInstanceId);
        var state = await client.ExportStateAsync();
        Assert.Equal((WorkflowStatus.Finished, WorkflowSubStatus.Cancelled), (state.Status, state.SubStatus));
    }

    [Fact(DisplayName = "A Cancel wait timeout does not apply the batch; cancelled state is persisted after unwind")]
    public async Task CancelAlteration_TokenIgnoringInFlight_TimesOutUnsuccessfullyThenPersistsCancelled()
    {
        // Arrange
        CancelAlterationTokenIgnoringActivity.Reset();
        var canceler = _services.GetRequiredService<LiveExecutionCanceler>();
        var previousTimeout = canceler.SettleTimeout;
        canceler.SettleTimeout = TimeSpan.FromMilliseconds(50);
        try
        {
            var runtime = _services.GetRequiredService<IWorkflowRuntime>();
            var client = await runtime.CreateClientAsync();
            var run = client.CreateAndRunInstanceAsync(new()
            {
                WorkflowDefinitionHandle = WorkflowDefinitionHandle.ByDefinitionId(nameof(CancelAlterationTokenIgnoringWorkflow), VersionOptions.Published)
            });
            await CancelAlterationTokenIgnoringActivity.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));

            // Act
            var result = Assert.Single(await _services.GetRequiredService<IAlterationRunner>().RunAsync(
                [client.WorkflowInstanceId],
                [new Cancel()]));

            // Assert: the wait timed out, so the batch was not applied.
            Assert.False(result.IsSuccessful);
            Assert.Contains(result.Log.LogEntries, entry =>
                entry.LogLevel == LogLevel.Error
                && entry.Message.Contains("were not applied", StringComparison.Ordinal)
                && entry.Message.Contains(nameof(Cancel), StringComparison.Ordinal));
            Assert.False(CancelAlterationTokenIgnoringActivity.Released.Task.IsCompleted);
            var pending = await client.ExportStateAsync();
            Assert.Equal(WorkflowStatus.Running, pending.Status);

            CancelAlterationTokenIgnoringActivity.Released.TrySetResult();
            await AwaitRunAsync(run);

            var state = await WaitForCancelledAsync(client);
            Assert.Equal((WorkflowStatus.Finished, WorkflowSubStatus.Cancelled), (state.Status, state.SubStatus));
        }
        finally
        {
            canceler.SettleTimeout = previousTimeout;
            CancelAlterationTokenIgnoringActivity.Released.TrySetResult();
        }
    }

    [Fact(DisplayName = "A mixed batch applies every alteration in order after a live cycle unwinds")]
    public async Task CancelAlteration_MixedBatch_AppliesInOrderAfterUnwind()
    {
        // Arrange
        CancelAlterationGatedActivity.Reset();
        RecordedStep.Reset();
        var runtime = _services.GetRequiredService<IWorkflowRuntime>();
        var client = await runtime.CreateClientAsync();
        var run = client.CreateAndRunInstanceAsync(new()
        {
            WorkflowDefinitionHandle = WorkflowDefinitionHandle.ByDefinitionId(nameof(CancelAlterationGatedWorkflow), VersionOptions.Published)
        });
        await CancelAlterationGatedActivity.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));

        // Act
        IAlteration[] batch = [new RecordedStep(), new Cancel()];
        var results = await _services.GetRequiredService<IAlterationRunner>().RunAsync([client.WorkflowInstanceId], batch);
        await CancelAlterationGatedActivity.Cancelled.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await AwaitRunAsync(run);

        // Assert
        var result = Assert.Single(results);
        Assert.True(result.IsSuccessful);
        Assert.Equal(new[] { nameof(RecordedStep) }, RecordedStep.Applied);
        var messages = result.Log.LogEntries.Select(entry => entry.Message).ToList();
        var recordedIndex = messages.FindIndex(message => message.Contains("RecordedStep succeeded", StringComparison.Ordinal));
        var cancelIndex = messages.FindIndex(message => message.Contains("Cancel succeeded", StringComparison.Ordinal));
        Assert.True(recordedIndex >= 0);
        Assert.True(cancelIndex >= 0);
        Assert.True(recordedIndex < cancelIndex);
        var state = await client.ExportStateAsync();
        Assert.Equal((WorkflowStatus.Finished, WorkflowSubStatus.Cancelled), (state.Status, state.SubStatus));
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

    public class CancelAlterationWorkflow : WorkflowBase
    {
        protected override void Build(IWorkflowBuilder builder) => builder.Root = new Event("cancel-alteration-go");
    }

    public class CancelAlterationGatedWorkflow : WorkflowBase
    {
        protected override void Build(IWorkflowBuilder builder) => builder.Root = new CancelAlterationGatedActivity();
    }

    public class CancelAlterationTokenIgnoringWorkflow : WorkflowBase
    {
        protected override void Build(IWorkflowBuilder builder) => builder.Root = new CancelAlterationTokenIgnoringActivity();
    }

    public class CancelAlterationGatedActivity : CodeActivity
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

    public class CancelAlterationTokenIgnoringActivity : CodeActivity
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

    public sealed class RecordedStep : AlterationBase
    {
        public static List<string> Applied { get; private set; } = [];

        public static void Reset() => Applied = [];
    }

    public sealed class RecordedStepHandler : AlterationHandlerBase<RecordedStep>
    {
        protected override ValueTask HandleAsync(AlterationContext context, RecordedStep alteration)
        {
            RecordedStep.Applied.Add(nameof(RecordedStep));
            context.Succeed();
            return ValueTask.CompletedTask;
        }
    }
}
