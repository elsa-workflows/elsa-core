using System.Reflection;
using Elsa.Common;
using Elsa.Common.Models;
using Elsa.Extensions;
using Elsa.Testing.Shared;
using Elsa.Workflows.Management;
using Elsa.Workflows.Management.Filters;
using Elsa.Workflows.Runtime;
using Elsa.Workflows.Runtime.Filters;
using Microsoft.Extensions.DependencyInjection;
using Xunit.Abstractions;

namespace Elsa.Workflows.IntegrationTests.GracefulShutdown;

/// <summary>
/// End-to-end test for the drain orchestrator's deadline-breach path against a real workflow execution. A workflow
/// containing a gated activity is started on a background task; the orchestrator is invoked while that activity
/// is still held; the test asserts the drain-cancelled workflow stays
/// <see cref="WorkflowStatus.Finished"/> / <see cref="WorkflowSubStatus.Cancelled"/> and a
/// <c>WorkflowInterrupted</c> forensic log entry is written.
///
/// This is the integration-level companion to the unit tests in <c>DrainOrchestratorWaitTests</c> — it exercises the
/// production DI graph, the real <see cref="Pipelines.WorkflowExecution.IWorkflowExecutionPipeline"/>, and the
/// <c>ExecutionCycleHandle.Disposed</c>-await sequencing that ensures the orchestrator's <c>Interrupted</c> persistence wins
/// the race against the workflow runner's terminal commit.
/// </summary>
public class DeadlineBreachEndToEndTests
{
    private readonly IServiceProvider _services;
    private readonly IWorkflowRunner _workflowRunner;
    private readonly IDrainOrchestrator _orchestrator;

    public DeadlineBreachEndToEndTests(ITestOutputHelper testOutputHelper)
    {
        _services = new TestApplicationBuilder(testOutputHelper)
            .AddActivitiesFrom<DeadlineBreachEndToEndTests>()
            .ConfigureElsa(elsa => elsa
                .UseWorkflowRuntime(runtime => runtime.ConfigureGracefulShutdown(o =>
                {
                    // Short deadline; the activity is held until cancelled, so the wait phase always expires.
                    o.DrainDeadline = TimeSpan.FromMilliseconds(50);
                    o.IngressPauseTimeout = TimeSpan.FromMilliseconds(50);
                })))
            .Build();
        _workflowRunner = _services.GetRequiredService<IWorkflowRunner>();
        _orchestrator = _services.GetRequiredService<IDrainOrchestrator>();
    }

    [Fact(DisplayName = "Drain deadline breach leaves a Finished/Cancelled instance as-is with a WorkflowInterrupted log entry and does not requeue it")]
    public async Task DeadlineBreachLeavesFinishedCancelledAndDoesNotRequeue()
    {
        // Arrange
        await _services.PopulateRegistriesAsync();

        var activityState = new ObservableActivityState();
        var workflow = new TestWorkflow(builder => builder.Root = new ObservableActivity
        {
            State = activityState,
        });

        var workflowTask = Task.Run(() => _workflowRunner.RunAsync(workflow));
        DrainOutcome outcome;
        try
        {
            // Act
            // Started sits inside try/finally so a timeout still releases Hold.
            await activityState.Started.Task.WaitAsync(TimeSpan.FromSeconds(2));

            var handle = Assert.Single(_services.GetRequiredService<IExecutionCycleRegistry>().ListActiveCycles());
            var drainTask = _orchestrator.DrainAsync(DrainTrigger.HostStopSignal);

            // Keep Hold gated until TryCancel has recorded the force-cancel, then release so
            // the runner can commit Cancelled during drain Phase B. Completing Hold from the
            // execution token (even queued) can dispose the cycle during TryCancel's callback
            // and drop ExecutionCyclesForceCancelledCount to 0.
            await WaitUntilTryCancelHasRecordedAsync(handle, TimeSpan.FromSeconds(5));
            activityState.Hold.TrySetCanceled();
            outcome = await drainTask;
        }
        finally
        {
            activityState.Hold.TrySetCanceled();
            try
            {
                await workflowTask.WaitAsync(TimeSpan.FromSeconds(5));
            }
            catch (Exception ex) when (!ex.IsFatal())
            {
                // Runner may complete normally or surface OCE; either is acceptable.
            }
        }

        // Assert
        Assert.Equal(DrainResult.DeadlineExceeded, outcome.OverallResult);
        Assert.Equal(1, outcome.ExecutionCyclesForceCancelledCount);
        Assert.Single(outcome.ForceCancelledInstanceIds);

        // The runner committed Finished/Cancelled after the force-cancel. Drain must leave that
        // row as-is (#8419): promoting it to Running/Interrupted would requeue a workflow whose
        // serialized state has no scheduled work.
        using var scope = _services.CreateScope();
        var instanceStore = scope.ServiceProvider.GetRequiredService<IWorkflowInstanceStore>();
        var cancelledId = Assert.Single(outcome.ForceCancelledInstanceIds);
        var cancelled = await instanceStore.FindAsync(new WorkflowInstanceFilter { Id = cancelledId });

        Assert.NotNull(cancelled);
        Assert.Equal(WorkflowStatus.Finished, cancelled.Status);
        Assert.Equal(WorkflowSubStatus.Cancelled, cancelled.SubStatus);

        var restarter = new RecordingRestarter();
        var scanner = ActivatorUtilities.CreateInstance<Elsa.Workflows.Runtime.Services.InterruptedRecoveryScanner>(scope.ServiceProvider, restarter);
        var requeued = await scanner.ScanAndRequeueAsync(CancellationToken.None);
        Assert.Equal(0, requeued);
        Assert.Empty(restarter.RestartedIds);

        var interruptedInstances = (await instanceStore.FindManyAsync(
            new WorkflowInstanceFilter { WorkflowSubStatus = WorkflowSubStatus.Interrupted },
            CancellationToken.None)).ToList();
        Assert.Empty(interruptedInstances);

        // A WorkflowInterrupted forensic log entry was written for the force-cancelled execution cycle.
        var logStore = scope.ServiceProvider.GetRequiredService<IWorkflowExecutionLogStore>();
        var logRecords = await logStore.FindManyAsync(
            new WorkflowExecutionLogRecordFilter(),
            PageArgs.FromPage(0, 100),
            CancellationToken.None);
        var interruptedLog = logRecords.Items.FirstOrDefault(r => r.EventName == WorkflowInterruptedPayload.WorkflowInterruptedEventName);

        Assert.NotNull(interruptedLog);
        Assert.IsType<WorkflowInterruptedPayload>(interruptedLog!.Payload);
        var payload = (WorkflowInterruptedPayload)interruptedLog.Payload!;
        Assert.Equal(WorkflowInterruptedPayload.ReasonDeadlineBreach, payload.Reason);
    }

    [Fact(DisplayName = "Drain that completes within deadline reports CompletedWithinDeadline (success path baseline)")]
    public async Task SuccessPathBaseline()
    {
        await _services.PopulateRegistriesAsync();

        // No workflow running — drain finds zero active execution cycles and returns immediately.
        var outcome = await _orchestrator.DrainAsync(DrainTrigger.HostStopSignal);

        Assert.Equal(DrainResult.CompletedWithinDeadline, outcome.OverallResult);
        Assert.Equal(0, outcome.ExecutionCyclesForceCancelledCount);
    }

    private sealed class RecordingRestarter : IWorkflowRestarter
    {
        public List<string> RestartedIds { get; } = new();

        public Task RestartWorkflowAsync(string workflowInstanceId, CancellationToken cancellationToken = default)
        {
            RestartedIds.Add(workflowInstanceId);
            return Task.CompletedTask;
        }
    }

    /// <summary>
    /// Waits until <see cref="ExecutionCycleHandle.TryCancel"/> has published Cancelled (or the handle
    /// has already disposed). The cycle CTS is cancelled immediately before that recording CAS; Hold
    /// stays incomplete until this returns so Dispose cannot steal the transition.
    /// </summary>
    private static async Task WaitUntilTryCancelHasRecordedAsync(ExecutionCycleHandle handle, TimeSpan timeout)
    {
        using var timeoutCts = new CancellationTokenSource(timeout);
        try
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, handle.CancellationToken).WaitAsync(timeoutCts.Token);
        }
        catch (OperationCanceledException) when (handle.CancellationToken.IsCancellationRequested)
        {
            // TryCancel cancelled the cycle CTS just before the recording CAS.
        }

        var field = typeof(ExecutionCycleHandle).GetField("_lifecycleState", BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new InvalidOperationException("ExecutionCycleHandle._lifecycleState is missing.");
        var spun = new SpinWait();
        while (true)
        {
            timeoutCts.Token.ThrowIfCancellationRequested();
            var state = (int)field.GetValue(handle)!;
            if (state >= 2)
            {
                return;
            }

            spun.SpinOnce();
        }
    }
}

/// <summary>Shared state for <see cref="ObservableActivity"/>: signals when execution started and the natural-completion / cancelled outcome.</summary>
public sealed class ObservableActivityState
{
    public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource Cancelled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource CompletedNaturally { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>
    /// When <see cref="ObservableActivity.State"/> is set, the activity waits on this instead of
    /// <see cref="ObservableActivity.DelayMs"/>. The test completes it after TryCancel has recorded
    /// the force-cancel (or if startup fails) so the cycle cannot dispose during TryCancel.
    /// </summary>
    public TaskCompletionSource Hold { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
}

/// <summary>
/// A test activity that waits while observing its <see cref="ActivityExecutionContext.CancellationToken"/>.
/// With <see cref="State"/> set it waits on <see cref="ObservableActivityState.Hold"/>; otherwise it delays
/// for <see cref="DelayMs"/> milliseconds. Emits <see cref="ObservableActivityState.Started"/> on entry
/// and either <see cref="ObservableActivityState.Cancelled"/> or
/// <see cref="ObservableActivityState.CompletedNaturally"/> at exit.
/// </summary>
public class ObservableActivity : CodeActivity
{
    /// <summary>Delay in milliseconds — using <c>int</c> so the activity remains serializable. Used when <see cref="State"/> is null.</summary>
    public int DelayMs { get; set; }

    /// <summary>Out-of-band signalling channel for the test (set by the test before scheduling).</summary>
    public ObservableActivityState? State { get; set; }

    protected override async ValueTask ExecuteAsync(ActivityExecutionContext context)
    {
        State?.Started.TrySetResult();
        try
        {
            if (State is not null)
            {
                // Do not observe the execution token. Completing here from that token would
                // unwind the cycle during TryCancel's callback, before the force-cancel is
                // recorded. The test releases Hold only after TryCancel has recorded.
                await State.Hold.Task;
            }
            else
            {
                await Task.Delay(TimeSpan.FromMilliseconds(DelayMs), context.CancellationToken);
            }

            State?.CompletedNaturally.TrySetResult();
        }
        catch (OperationCanceledException)
        {
            State?.Cancelled.TrySetResult();
        }
    }
}
