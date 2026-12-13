using Elsa.Testing.Shared;
using Elsa.Testing.Shared.Activities;
using Elsa.Workflows.Activities;
using Elsa.Workflows.IntegrationTests.Scenarios.FaultSignals.Activities;
using Elsa.Workflows.Models;
using Elsa.Workflows.Options;
using Elsa.Workflows.Signals;
using Elsa.Workflows.State;
using Microsoft.Extensions.DependencyInjection;
using Xunit.Abstractions;

namespace Elsa.Workflows.IntegrationTests.Scenarios.FaultSignals;

/// <summary>
/// Integration tests for an activity that faults while it is being resumed from a bookmark, when an ancestor claims the
/// fault through <see cref="FaultSignal"/> and the workflow keeps running.
/// </summary>
public class ResumeFaultTests(ITestOutputHelper testOutputHelper)
{
    private readonly WorkflowTestFixture _fixture = new(testOutputHelper);

    [Fact(DisplayName = "A resume callback that throws does not carry over to the next scheduled activity")]
    public async Task ClaimedResumeFault_NextActivityRunsItsOwnCode()
    {
        // Arrange: the container claims the fault and completes the faulted child, so it schedules the next child.
        var faultingActivity = new FaultingOnResumeActivity();
        var container = new FaultHandlingContainer(async (signal, context) =>
        {
            context.StopPropagation();
            signal.FaultedContext.TransitionTo(ActivityStatus.Running);
            await signal.FaultedContext.CompleteActivityAsync();
        })
        {
            Activities =
            {
                faultingActivity,
                new WriteLine("after")
            }
        };

        var workflow = await BuildWorkflowAsync(container);
        var runner = _fixture.Services.GetRequiredService<IWorkflowRunner>();
        var state = (await runner.RunAsync(workflow)).WorkflowState;

        // Act: resuming the bookmark runs the throwing callback.
        state = (await ResumeAsync(runner, workflow, state, faultingActivity.Id)).WorkflowState;

        // Assert: the callback ran once, and the next activity ran its own ExecuteAsync rather than a callback that remained set.
        Assert.Equal(1, faultingActivity.ResumeCount);
        Assert.Equal(1, container.FaultsSeen);
        Assert.Equal(new[] { "after" }, _fixture.CapturingTextWriter.Lines);
        Assert.Equal(WorkflowStatus.Finished, state.Status);
        Assert.Equal(WorkflowSubStatus.Finished, state.SubStatus);
        Assert.Empty(state.Incidents);
    }

    [Fact(DisplayName = "An input that throws on resume does not carry the resume callback over to the next scheduled activity")]
    public async Task ClaimedInputFaultOnResume_NextActivityRunsItsOwnCode()
    {
        // Arrange: inputs are evaluated again on resume, and this one throws only then, before the resume callback runs.
        var evaluations = 0;
        var resumableActivity = new ResumableActivity
        {
            Value = new(_ => ++evaluations > 1 ? throw new InvalidOperationException("Whoops on resume!") : "first run")
        };
        var container = new FaultHandlingContainer(async (signal, context) =>
        {
            context.StopPropagation();
            signal.FaultedContext.TransitionTo(ActivityStatus.Running);
            await signal.FaultedContext.CompleteActivityAsync();
        })
        {
            Activities =
            {
                resumableActivity,
                new WriteLine("after")
            }
        };

        var workflow = await BuildWorkflowAsync(container);
        var runner = _fixture.Services.GetRequiredService<IWorkflowRunner>();
        var state = (await runner.RunAsync(workflow)).WorkflowState;

        // Act
        state = (await ResumeAsync(runner, workflow, state, resumableActivity.Id)).WorkflowState;

        // Assert: the resume callback never ran, and the next activity ran its own ExecuteAsync.
        Assert.Equal(2, evaluations);
        Assert.Equal(0, resumableActivity.ResumeCount);
        Assert.Equal(1, container.FaultsSeen);
        Assert.Equal(new[] { "after" }, _fixture.CapturingTextWriter.Lines);
        Assert.Equal(WorkflowSubStatus.Finished, state.SubStatus);
        Assert.Empty(state.Incidents);
    }

    [Fact(DisplayName = "A resume that fails its precondition does not keep the resume callback")]
    public async Task ResumeWithFailedPrecondition_ClearsTheResumeCallback()
    {
        // Arrange: on resume, CanExecuteAsync answers false, so the invoker returns before running the callback.
        var resumableActivity = new ResumableActivity { CanExecuteOnResume = false };
        var workflow = await BuildWorkflowAsync(new TestContainer
        {
            Activities =
            {
                resumableActivity
            }
        });
        var runner = _fixture.Services.GetRequiredService<IWorkflowRunner>();
        var state = (await runner.RunAsync(workflow)).WorkflowState;

        // Act
        var result = await ResumeAsync(runner, workflow, state, resumableActivity.Id);

        // Assert: nothing ran the callback, and no later work item in this execution can pick it up.
        Assert.Equal(0, resumableActivity.ResumeCount);
        Assert.Equal(ActivityStatus.Pending, result.GetActivityStatus(resumableActivity));
        Assert.Null(result.WorkflowExecutionContext.ExecuteDelegate);
    }

    private async Task<Workflow> BuildWorkflowAsync(IActivity root)
    {
        await _fixture.BuildAsync();
        var builder = _fixture.Services.GetRequiredService<IWorkflowBuilderFactory>().CreateBuilder();
        return await builder.BuildWorkflowAsync(new TestWorkflow(x => x.Root = root));
    }

    private static async Task<RunWorkflowResult> ResumeAsync(IWorkflowRunner runner, Workflow workflow, WorkflowState state, string activityId)
    {
        var bookmark = state.Bookmarks.Single(x => x.ActivityId == activityId);
        var options = new RunWorkflowOptions { BookmarkId = bookmark.Id };
        return await runner.RunAsync(workflow, state, options);
    }
}
