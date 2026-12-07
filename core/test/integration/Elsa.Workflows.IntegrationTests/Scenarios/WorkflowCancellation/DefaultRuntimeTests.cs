using Elsa.Common.Models;
using Elsa.Extensions;
using Elsa.Mediator.HostedServices;
using Elsa.Mediator.Options;
using Elsa.Testing.Shared;
using Elsa.Workflows;
using Elsa.Workflows.Activities;
using Elsa.Workflows.IntegrationTests.Scenarios.WorkflowCancellation.Workflows;
using Elsa.Workflows.Models;
using Elsa.Workflows.Runtime;
using Elsa.Workflows.Runtime.Activities;
using Elsa.Workflows.Runtime.Messages;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit.Abstractions;

namespace Elsa.Workflows.IntegrationTests.Scenarios.WorkflowCancellation;

/// <summary>
/// Represents a class containing unit tests for the DefaultRuntime class.
/// </summary>
public class DefaultRuntimeTests
{
    private readonly IServiceProvider _services;
    private readonly CapturingTextWriter _capturingTextWriter = new();
    private readonly IWorkflowRuntime _workflowRuntime;
    private readonly ResumeWaitGate _gate = new();

    /// <summary>
    /// Initializes a new instance of the <see cref="DefaultRuntimeTests"/> class.
    /// </summary>
    public DefaultRuntimeTests(ITestOutputHelper testOutputHelper)
    {
        _services = new TestApplicationBuilder(testOutputHelper)
            .WithCapturingTextWriter(_capturingTextWriter)
            .AddWorkflow<BulkSuspendedWorkflow>()
            .AddWorkflow<ResumeDispatchWorkflow>()
            .AddWorkflow<SimpleChildWorkflow>()
            .AddWorkflow<SimpleSuspendedWorkflow>()
            .AddWorkflow<SuspendedThenWaitWorkflow>()
            .AddActivitiesFrom<WaitUntilCancelled>()
            .ConfigureServices(services =>
            {
                services
                    .AddSingleton(_gate)
                    .AddSingleton(sp =>
                    {
                        var options = sp.GetRequiredService<IOptions<MediatorOptions>>().Value;
                        return ActivatorUtilities.CreateInstance<BackgroundCommandSenderHostedService>(sp, options.CommandWorkerCount);
                    })
                    .AddSingleton(sp =>
                    {
                        var options = sp.GetRequiredService<IOptions<MediatorOptions>>().Value;
                        return ActivatorUtilities.CreateInstance<BackgroundEventPublisherHostedService>(sp, options.NotificationWorkerCount);
                    })
                    ;
            })
            .Build();

        _workflowRuntime = _services.GetRequiredService<IWorkflowRuntime>();
    }

    [Fact(DisplayName = "Cancelling a suspended workflow")]
    public async Task SuspendedCancelTest()
    {
        await _services.PopulateRegistriesAsync();

        const string workflowDefinitionId = nameof(SimpleSuspendedWorkflow);
        var workflowClient = await _workflowRuntime.CreateClientAsync();
        await workflowClient.CreateInstanceAsync(new()
        {
            WorkflowDefinitionHandle = WorkflowDefinitionHandle.ByDefinitionId(workflowDefinitionId, VersionOptions.Published)
        });
        var runWorkflowInstanceResponse = await workflowClient.RunInstanceAsync(RunWorkflowInstanceRequest.Empty);

        Assert.Equal(WorkflowStatus.Running, runWorkflowInstanceResponse.Status);
        Assert.Equal(WorkflowSubStatus.Suspended, runWorkflowInstanceResponse.SubStatus);

        await workflowClient.CancelAsync();
        var lastWorkflowState = await workflowClient.ExportStateAsync();

        Assert.Equal(WorkflowStatus.Finished, lastWorkflowState!.Status);
        Assert.Equal(WorkflowSubStatus.Cancelled, lastWorkflowState.SubStatus);
        Assert.Empty(_capturingTextWriter.Lines);
    }

    [Fact(DisplayName = "A cancelled caller token on resume leaves the last committed bookmarks in place")]
    public async Task CallerTokenCancelLeavesLastCommittedState()
    {
        await _services.PopulateRegistriesAsync();

        var client = await _workflowRuntime.CreateClientAsync();
        await client.CreateInstanceAsync(new()
        {
            WorkflowDefinitionHandle = WorkflowDefinitionHandle.ByDefinitionId(nameof(SuspendedThenWaitWorkflow), VersionOptions.Published)
        });

        var started = await client.RunInstanceAsync(RunWorkflowInstanceRequest.Empty);
        Assert.Equal(WorkflowStatus.Running, started.Status);
        Assert.Equal(WorkflowSubStatus.Suspended, started.SubStatus);

        var checkpoint = await client.ExportStateAsync();
        Assert.NotEmpty(checkpoint.Bookmarks);
        var checkpointBookmarkIds = checkpoint.Bookmarks.Select(x => x.Id).ToList();

        using var callerCancellation = new CancellationTokenSource();
        var resume = new RunWorkflowInstanceRequest { BookmarkId = checkpoint.Bookmarks.Single().Id };
        var run = Task.Run(() => client.RunInstanceAsync(resume, callerCancellation.Token));
        await _gate.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        await callerCancellation.CancelAsync();
        await _gate.Stopped.Task.WaitAsync(TimeSpan.FromSeconds(5));
        try
        {
            await run.WaitAsync(TimeSpan.FromSeconds(5));
        }
        catch (OperationCanceledException)
        {
        }

        var afterCancel = await client.ExportStateAsync();
        Assert.Equal(checkpoint.Status, afterCancel.Status);
        Assert.Equal(checkpoint.SubStatus, afterCancel.SubStatus);
        Assert.Equal(checkpointBookmarkIds, afterCancel.Bookmarks.Select(x => x.Id).ToList());
        Assert.False(afterCancel.Status == WorkflowStatus.Running && afterCancel.SubStatus == WorkflowSubStatus.Suspended && afterCancel.Bookmarks.Count == 0);
    }
}

/// <summary>
/// Starts, suspends on an event, then waits in an activity that honours the cancellation token.
/// </summary>
public class SuspendedThenWaitWorkflow : WorkflowBase
{
    protected override void Build(IWorkflowBuilder builder)
    {
        builder.Root = new Sequence
        {
            Activities =
            {
                new Start(),
                new Event("CallerTokenCancelEvent"),
                new WaitUntilCancelled()
            }
        };
    }
}

/// <summary>Signals the test when the wait starts and when cancellation stops it.</summary>
public sealed class ResumeWaitGate
{
    public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource Stopped { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
}

/// <summary>Waits until the activity cancellation token is cancelled.</summary>
public class WaitUntilCancelled : CodeActivity
{
    protected override async ValueTask ExecuteAsync(ActivityExecutionContext context)
    {
        var gate = context.GetRequiredService<ResumeWaitGate>();
        gate.Started.TrySetResult();
        try
        {
            await Task.Delay(Timeout.Infinite, context.CancellationToken);
        }
        finally
        {
            gate.Stopped.TrySetResult();
        }
    }
}
