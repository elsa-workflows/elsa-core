using Elsa.Testing.Shared;
using Elsa.Workflows;
using Elsa.Workflows.Activities;
using Elsa.Workflows.Activities.Flowchart.Activities;
using Elsa.Workflows.Activities.Flowchart.Extensions;
using Elsa.Workflows.Activities.Flowchart.Models;
using Elsa.Workflows.Options;
using Elsa.Workflows.State;
using Microsoft.Extensions.DependencyInjection;
using Xunit.Abstractions;

namespace Elsa.Activities.IntegrationTests.Flow;

/// <summary>
/// A flowchart with two triggers keeps the entry point it started from, so a resume by bookmark alone continues that branch (#7214).
/// Every scenario starts through the second trigger, persists and restores the state, and resumes by bookmark ID only, twice.
/// </summary>
public class FlowchartEntryPointTests(ITestOutputHelper testOutputHelper)
{
    private readonly WorkflowTestFixture _fixture = new(testOutputHelper);
    private readonly List<string> _log = [];

    [Theory]
    [InlineData(FlowchartExecutionMode.CounterBased)]
    [InlineData(FlowchartExecutionMode.TokenBased)]
    public async Task ResumeByBookmark_ContinuesTheBranchOfTheSecondTrigger(FlowchartExecutionMode executionMode)
    {
        // Arrange
        var flowchart = CreateTwoTriggerFlowchart();

        // Act
        var state = await StartAndResumeByBookmarkAsync(flowchart, "StartB", executionMode, simulateInstanceSuspendedOn3111: false);

        // Assert
        Assert.Equal(["StartB", "AfterB1", "AfterB2"], _log);
        AssertFinishedWithoutBookmarks(state);
    }

    [Theory]
    [InlineData(FlowchartExecutionMode.CounterBased)]
    [InlineData(FlowchartExecutionMode.TokenBased)]
    public async Task ResumeByBookmark_ContinuesTheBranchOfTheSecondTrigger_WhenSuspendedWithoutARecordedEntryPoint(FlowchartExecutionMode executionMode)
    {
        // Arrange
        var flowchart = CreateTwoTriggerFlowchart();

        // Act
        var state = await StartAndResumeByBookmarkAsync(flowchart, "StartB", executionMode, simulateInstanceSuspendedOn3111: true);

        // Assert
        Assert.Equal(["StartB", "AfterB1", "AfterB2"], _log);
        AssertFinishedWithoutBookmarks(state);
    }

    /// <summary>
    /// StartA -> WaitA -> AfterA
    /// StartB -> WaitB1 -> AfterB1 -> WaitB2 -> AfterB2
    /// Both starts can start the workflow. StartA comes first, so it is the flowchart's default start.
    /// </summary>
    private Flowchart CreateTwoTriggerFlowchart()
    {
        var startA = Logger("StartA", canStartWorkflow: true);
        var waitA = new WaitForResume { Id = "WaitA" };
        var afterA = Logger("AfterA");
        var startB = Logger("StartB", canStartWorkflow: true);
        var waitB1 = new WaitForResume { Id = "WaitB1" };
        var afterB1 = Logger("AfterB1");
        var waitB2 = new WaitForResume { Id = "WaitB2" };
        var afterB2 = Logger("AfterB2");

        return new()
        {
            Activities = { startA, waitA, afterA, startB, waitB1, afterB1, waitB2, afterB2 },
            Connections =
            {
                new(startA, waitA),
                new(waitA, afterA),
                new(startB, waitB1),
                new(waitB1, afterB1),
                new(afterB1, waitB2),
                new(waitB2, afterB2)
            }
        };
    }

    /// <summary>
    /// Starts the flowchart through <paramref name="triggerActivityId"/>. Then, for as long as it suspends, persists and restores the state
    /// and resumes by bookmark ID only, the way a timer or a host restart resumes it.
    /// With <paramref name="simulateInstanceSuspendedOn3111"/>, the recorded entry point is removed before each resume, like an instance suspended on 3.11.1.
    /// </summary>
    private async Task<WorkflowState> StartAndResumeByBookmarkAsync(Flowchart flowchart, string triggerActivityId, FlowchartExecutionMode executionMode, bool simulateInstanceSuspendedOn3111)
    {
        await _fixture.BuildAsync();
        var runner = _fixture.Services.GetRequiredService<IWorkflowRunner>();
        var serializer = _fixture.Services.GetRequiredService<IWorkflowStateSerializer>();
        var workflow = Workflow.FromActivity(flowchart);

        var startOptions = new RunWorkflowOptions { TriggerActivityId = triggerActivityId }.WithFlowchartExecutionMode(executionMode);
        var state = (await runner.RunAsync(workflow, startOptions)).WorkflowState;
        Assert.Single(state.Bookmarks);

        for (var resumes = 0; state.Status == WorkflowStatus.Running && state.Bookmarks.SingleOrDefault() is { } bookmark; resumes++)
        {
            Assert.True(resumes < 5, "The workflow kept suspending.");

            if (simulateInstanceSuspendedOn3111)
                foreach (var context in state.ActivityExecutionContexts)
                    context.Properties.Remove(Flowchart.StartActivityIdPropertyKey);

            var restored = serializer.Deserialize(serializer.Serialize(state));
            var resumeOptions = new RunWorkflowOptions { BookmarkId = bookmark.Id }.WithFlowchartExecutionMode(executionMode);
            state = (await runner.RunAsync(workflow, restored, resumeOptions)).WorkflowState;
        }

        return state;
    }

    private static void AssertFinishedWithoutBookmarks(WorkflowState state)
    {
        Assert.Equal(WorkflowStatus.Finished, state.Status);
        Assert.Equal(WorkflowSubStatus.Finished, state.SubStatus);
        Assert.Empty(state.Bookmarks);
    }

    private Inline Logger(string id, bool canStartWorkflow = false) => new(() => _log.Add(id)) { Id = id, CanStartWorkflow = canStartWorkflow };

    /// <summary>
    /// Suspends until resumed.
    /// </summary>
    private sealed class WaitForResume : Activity
    {
        protected override void Execute(ActivityExecutionContext context) => context.CreateBookmark();
    }
}
