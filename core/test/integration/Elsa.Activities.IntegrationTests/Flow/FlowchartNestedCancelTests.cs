using Elsa.Testing.Shared;
using Elsa.Workflows;
using Elsa.Workflows.Activities;
using Elsa.Workflows.Activities.Flowchart.Activities;
using Elsa.Workflows.Activities.Flowchart.Extensions;
using Elsa.Workflows.Activities.Flowchart.Models;
using Elsa.Workflows.Models;
using Elsa.Workflows.Options;
using Elsa.Workflows.State;
using Microsoft.Extensions.DependencyInjection;
using Xunit.Abstractions;

namespace Elsa.Activities.IntegrationTests.Flow;

/// <summary>
/// A flowchart node that is itself a structured composite faults the workflow when it cancels one of its own children (#8466):
/// the nested activity's CancelSignal bubbles to the flowchart, which processed the sender as if it were one of its own nodes,
/// and the dangling-activity guard threw. Both execution modes must run the post-join activity and finish without an incident.
/// </summary>
public class FlowchartNestedCancelTests(ITestOutputHelper testOutputHelper)
{
    private readonly WorkflowTestFixture _fixture = new(testOutputHelper);
    private readonly List<string> _log = [];

    [Theory]
    [InlineData(FlowchartExecutionMode.CounterBased, false)]
    [InlineData(FlowchartExecutionMode.TokenBased, false)]
    [InlineData(FlowchartExecutionMode.CounterBased, true)]
    [InlineData(FlowchartExecutionMode.TokenBased, true)]
    public async Task CancellingANestedBranchInsideACompositeNode_DoesNotFaultTheFlowchart(FlowchartExecutionMode executionMode, bool wrapWaitBInSequence)
    {
        // Arrange
        //   Start -> Race -> Done
        //   Race = Fork(WaitAny) { WaitA (bookmark), WaitB (bookmark) }
        //   or, when wrapWaitBInSequence: Fork(WaitAny) { WaitA (bookmark), Sequence { WaitB (bookmark) } }
        // Resuming WaitA completes the Fork, which cancels its other branch: the cancelled
        // activity is nested inside the Fork (its child, or its grandchild), not a node of the flowchart.
        var start = new WriteLine("Start");
        var waitA = new Wait("WaitA");
        var waitB = new Wait("WaitB");
        IActivity branchB = wrapWaitBInSequence ? new Sequence { Activities = { waitB } } : waitB;
        var race = new Fork { JoinMode = ForkJoinMode.WaitAny, Branches = { waitA, branchB } };
        var done = new Inline(() => _log.Add("Done"));
        var flowchart = new Flowchart
        {
            Start = start,
            Activities = { start, race, done },
            Connections = { new(start, race), new(race, done) }
        };

        // Act
        await _fixture.BuildAsync();
        var runner = _fixture.Services.GetRequiredService<IWorkflowRunner>();
        var serializer = _fixture.Services.GetRequiredService<IWorkflowStateSerializer>();
        var workflow = Workflow.FromActivity(flowchart);

        var startOptions = new RunWorkflowOptions().WithFlowchartExecutionMode(executionMode);
        var state = (await runner.RunAsync(workflow, startOptions)).WorkflowState;
        var bookmark = state.Bookmarks.Single(b => b.Name == "WaitA");

        var restored = serializer.Deserialize(serializer.Serialize(state));
        var resumeOptions = new RunWorkflowOptions { BookmarkId = bookmark.Id }.WithFlowchartExecutionMode(executionMode);
        state = (await runner.RunAsync(workflow, restored, resumeOptions)).WorkflowState;

        // Assert: the Fork completed, Done ran, and no dangling-activity incident was raised.
        Assert.Equal(WorkflowStatus.Finished, state.Status);
        Assert.Equal(WorkflowSubStatus.Finished, state.SubStatus);
        Assert.Empty(state.Bookmarks);
        Assert.Empty(state.Incidents);
        Assert.Single(_log, x => x == "Done");
    }

    /// <summary>
    /// Suspends on a named bookmark until resumed, the way an external stimulus would.
    /// </summary>
    private sealed class Wait(string name) : Activity
    {
        protected override void Execute(ActivityExecutionContext context) =>
            context.CreateBookmark(new CreateBookmarkArgs { BookmarkName = name, Callback = OnResumeAsync });

        private ValueTask OnResumeAsync(ActivityExecutionContext context) => context.CompleteActivityAsync();
    }
}
