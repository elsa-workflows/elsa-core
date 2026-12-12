using Elsa.Testing.Shared;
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

    [Fact(DisplayName = "A resume callback that throws does not leak into the next scheduled activity")]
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
        state = await ResumeAsync(runner, workflow, state, faultingActivity.Id);

        // Assert: the callback ran once, and the next activity ran its own ExecuteAsync rather than the leaked callback.
        Assert.Equal(1, faultingActivity.ResumeCount);
        Assert.Equal(1, container.FaultsSeen);
        Assert.Equal(new[] { "after" }, _fixture.CapturingTextWriter.Lines);
        Assert.Equal(WorkflowStatus.Finished, state.Status);
        Assert.Equal(WorkflowSubStatus.Finished, state.SubStatus);
        Assert.Empty(state.Incidents);
    }

    private async Task<Workflow> BuildWorkflowAsync(IActivity root)
    {
        await _fixture.BuildAsync();
        var builder = _fixture.Services.GetRequiredService<IWorkflowBuilderFactory>().CreateBuilder();
        return await builder.BuildWorkflowAsync(new TestWorkflow(x => x.Root = root));
    }

    private static async Task<WorkflowState> ResumeAsync(IWorkflowRunner runner, Workflow workflow, WorkflowState state, string activityId)
    {
        var bookmark = state.Bookmarks.Single(x => x.ActivityId == activityId);
        var options = new RunWorkflowOptions { BookmarkId = bookmark.Id };
        return (await runner.RunAsync(workflow, state, options)).WorkflowState;
    }
}
