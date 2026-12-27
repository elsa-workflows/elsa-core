using Elsa.Extensions;
using Elsa.Workflows;
using Elsa.Workflows.IntegrationTests.Scenarios.DispatchWorkflowCancellation;
using Elsa.Workflows.Management;
using Elsa.Workflows.Runtime;
using Elsa.Workflows.State;
using Microsoft.Extensions.DependencyInjection;
using Xunit.Abstractions;

namespace Elsa.Workflows.IntegrationTests.Scenarios.BulkDispatchWorkflowsCancellation;

/// <summary>
/// What happens when a child of a waiting <c>BulkDispatchWorkflows</c> finishes. Every waiting bulk activity of one parent
/// shares one stimulus hash, so the resume has to name the activity the child was waiting on.
/// </summary>
public class CompletionTests(ITestOutputHelper testOutputHelper) : ChildWorkflowCancellationTests(testOutputHelper, builder => builder
    .AddWorkflow<BlockingChildWorkflow>()
    .AddWorkflow<SecondBulkChildWorkflow>()
    .AddWorkflow<BulkDispatchAndWaitWorkflow>()
    .AddWorkflow<TwoEqualBulkDispatchesWorkflow>())
{
    [Fact(DisplayName = "Completing the children of one of two waiting bulk activities with equal item counts does not complete the other")]
    public async Task CompletingOneBulkActivitysChildren_DoesNotCompleteTheOther()
    {
        const int itemCount = TwoEqualBulkDispatchesWorkflow.ItemCount;

        // Arrange: both activities are waiting, on bookmarks that share a hash and still name their own activity instance.
        var parentId = await StartParentAsync(nameof(TwoEqualBulkDispatchesWorkflow));
        var firstChildren = await WaitForChildrenAsync(parentId, nameof(BlockingChildWorkflow), itemCount, IsSuspended);
        await WaitForChildrenAsync(parentId, nameof(SecondBulkChildWorkflow), itemCount, IsSuspended);
        var suspended = await ExportStateAsync(parentId);
        var bookmarks = suspended.Bookmarks.OrderBy(bookmark => bookmark.ActivityId).ToList();
        Assert.Equal(2, bookmarks.Count);
        Assert.Equal(bookmarks[0].Hash, bookmarks[1].Hash);
        Assert.NotEqual(bookmarks[0].ActivityInstanceId, bookmarks[1].ActivityInstanceId);
        Assert.All(bookmarks, bookmark => Assert.False(string.IsNullOrEmpty(bookmark.ActivityInstanceId)));

        // Act: finish every child of the first activity, then deliver the resumes those completions queued.
        foreach (var child in firstChildren)
        {
            var finished = await ResumeAsync(child.Id, BlockingChildWorkflow.BlockingActivityId);
            Assert.Equal(WorkflowSubStatus.Finished, finished.SubStatus);
        }

        await Services.GetRequiredService<IBookmarkQueueProcessor>().ProcessAsync();

        // Assert: the first activity completed. The second, which shares its hash, is still waiting, and so is the parent.
        var parent = await ExportStateAsync(parentId);
        Assert.Equal(WorkflowSubStatus.Suspended, parent.SubStatus);
        Assert.Empty(parent.Incidents);
        var remaining = Assert.Single(parent.Bookmarks);
        Assert.Equal(TwoEqualBulkDispatchesWorkflow.SecondBulkActivityId, remaining.ActivityId);
        Assert.Equal(ActivityStatus.Running, Activity(parent, TwoEqualBulkDispatchesWorkflow.SecondBulkActivityId).Status);
        Assert.DoesNotContain(parent.ActivityExecutionContexts, context => context.ScheduledActivityNodeId == TwoEqualBulkDispatchesWorkflow.FirstBulkActivityId || context.ScheduledActivityNodeId.EndsWith(":" + TwoEqualBulkDispatchesWorkflow.FirstBulkActivityId));
    }

    [Fact(DisplayName = "A parent suspended before its children recorded a waiting activity instance id still completes")]
    public async Task ChildrenDispatchedBeforeTheWaitingActivityWasRecorded_StillCompleteTheParent()
    {
        const int childCount = BulkDispatchAndWaitWorkflow.ChildCount;

        // Arrange: the parent is waiting. Strip the id its children carry, which is the shape of a child dispatched
        // before that id was stored. The bookmark itself stays the parent-id hash.
        var parentId = await StartParentAsync(nameof(BulkDispatchAndWaitWorkflow));
        var children = await WaitForChildrenAsync(parentId, nameof(BlockingChildWorkflow), childCount, IsSuspended);
        var suspended = await ExportStateAsync(parentId);
        Assert.Equal(WorkflowSubStatus.Suspended, suspended.SubStatus);
        Assert.NotEmpty(suspended.Bookmarks);
        await StripWaitingActivityInstanceIdAsync(children.Select(child => child.Id));

        // Act: finish the children. Their completions carry no waiting activity, so the resume is by hash only.
        foreach (var child in children)
        {
            var stored = await ExportStateAsync(child.Id);
            Assert.False(stored.Properties.ContainsKey("WaitingActivityInstanceId"));
            var finished = await ResumeAsync(child.Id, BlockingChildWorkflow.BlockingActivityId);
            Assert.Equal(WorkflowSubStatus.Finished, finished.SubStatus);
        }

        await Services.GetRequiredService<IBookmarkQueueProcessor>().ProcessAsync();

        // Assert: the hash-only resume still counted every child, and the parent finished.
        var parent = await ExportStateAsync(parentId);
        Assert.Equal(WorkflowStatus.Finished, parent.Status);
        Assert.Equal(WorkflowSubStatus.Finished, parent.SubStatus);
        Assert.Empty(parent.Bookmarks);
        Assert.Empty(parent.Incidents);
    }

    private async Task StripWaitingActivityInstanceIdAsync(IEnumerable<string> childIds)
    {
        var store = Services.GetRequiredService<IWorkflowInstanceStore>();
        foreach (var childId in childIds)
        {
            var child = await store.FindAsync(childId);
            Assert.NotNull(child);
            Assert.True(child.WorkflowState.Properties.Remove("WaitingActivityInstanceId"));
            await store.SaveAsync(child);
        }
    }

    private static ActivityExecutionContextState Activity(WorkflowState state, string activityId) =>
        Assert.Single(state.ActivityExecutionContexts, context => context.ScheduledActivityNodeId == activityId || context.ScheduledActivityNodeId.EndsWith(":" + activityId));
}
