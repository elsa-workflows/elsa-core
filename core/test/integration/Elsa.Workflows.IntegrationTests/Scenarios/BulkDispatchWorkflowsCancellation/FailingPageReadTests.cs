using Elsa.Extensions;
using Elsa.Testing.Shared;
using Elsa.Workflows.IntegrationTests.Scenarios.DispatchWorkflowCancellation;
using Xunit.Abstractions;

namespace Elsa.Workflows.IntegrationTests.Scenarios.BulkDispatchWorkflowsCancellation;

/// <summary>
/// What happens when the cancel cascade cannot read a page of children on the first try, or at all.
/// </summary>
public class FailingPageReadTests(ITestOutputHelper testOutputHelper) : ChildWorkflowCancellationTests(testOutputHelper, builder => Configure(builder))
{
    internal static TestApplicationBuilder Configure(
        TestApplicationBuilder builder,
        int failureCount = 1,
        RejectedCascadeReadCounter? rejectedReads = null,
        bool throwCanceled = false) => builder
        .AddWorkflow<BlockingChildWorkflow>()
        .AddWorkflow<BulkDispatchAndWaitInForkWorkflow>()
        .ConfigureElsa(elsa => elsa.UseWorkflowManagement(management => management.UseWorkflowInstances(instances =>
        {
            var inner = instances.WorkflowInstanceStore;
            instances.WorkflowInstanceStore = sp => new FailingOncePagedReadWorkflowInstanceStore(inner(sp), failureCount, rejectedReads, throwCanceled);
        })));

    [Fact(DisplayName = "A one-time page-read failure is retried and no page is skipped")]
    public async Task CancellingTheWaitingBulkDispatchActivity_WhenTheFirstPageReadFailsOnce_RetriesAndCancelsEveryPage()
    {
        const int childCount = BulkDispatchAndWaitInForkWorkflow.ChildCount;

        // Arrange: more than one page of children, ordered the same way the cancel cascade reads them.
        var parentId = await StartParentAsync(nameof(BulkDispatchAndWaitInForkWorkflow));
        var childIds = (await WaitForChildrenAsync(parentId, nameof(BlockingChildWorkflow), childCount, IsSuspended)).Select(x => x.Id).Order().ToList();

        // Act: the first page read throws once, then succeeds on retry. No page is skipped.
        var resumed = await ResumeAsync(parentId, BulkDispatchAndWaitInForkWorkflow.ProceedActivityId);
        Assert.Equal(WorkflowStatus.Finished, resumed.Status);
        Assert.Equal(WorkflowSubStatus.Finished, resumed.SubStatus);
        Assert.Empty((await ExportStateAsync(parentId)).Incidents);

        Assert.Equal(childIds, CancellationTargets.Order());
    }
}

/// <summary>
/// What happens when the first page's first two reads fail and the third, last in-place attempt succeeds.
/// </summary>
public class TwoFailingPageReadsTests : ChildWorkflowCancellationTests
{
    private readonly RejectedCascadeReadCounter _rejectedReads;

    public TwoFailingPageReadsTests(ITestOutputHelper testOutputHelper) : this(testOutputHelper, new RejectedCascadeReadCounter())
    {
    }

    private TwoFailingPageReadsTests(ITestOutputHelper testOutputHelper, RejectedCascadeReadCounter rejectedReads) : base(
        testOutputHelper,
        builder => FailingPageReadTests.Configure(builder, failureCount: 2, rejectedReads))
    {
        _rejectedReads = rejectedReads;
    }

    [Fact(DisplayName = "Transient page-read failures within the retry budget still cancel every page")]
    public async Task CancellingTheWaitingBulkDispatchActivity_WhenTheFirstPageReadFailsTwice_RetriesInPlaceAndCancelsEveryPage()
    {
        const int childCount = BulkDispatchAndWaitInForkWorkflow.ChildCount;

        // Arrange: more than one page of children, ordered the same way the cancel cascade reads them.
        var parentId = await StartParentAsync(nameof(BulkDispatchAndWaitInForkWorkflow));
        var childIds = (await WaitForChildrenAsync(parentId, nameof(BlockingChildWorkflow), childCount, IsSuspended)).Select(x => x.Id).Order().ToList();

        // Act: the first page's first two reads throw; the page is retried in place and its third read succeeds.
        var resumed = await ResumeAsync(parentId, BulkDispatchAndWaitInForkWorkflow.ProceedActivityId);
        Assert.Equal(WorkflowStatus.Finished, resumed.Status);
        Assert.Equal(WorkflowSubStatus.Finished, resumed.SubStatus);
        Assert.Empty((await ExportStateAsync(parentId)).Incidents);

        Assert.Equal(childIds, CancellationTargets.Order());
        // Both configured failures were hit, so the page only succeeded on its third read.
        Assert.Equal(2, _rejectedReads.Count);
    }
}

/// <summary>
/// What happens when a page's reads fail until the retry budget is spent: the page is skipped, the next one is not.
/// </summary>
public class SkippedPageAfterRetryBudgetTests(ITestOutputHelper testOutputHelper) : ChildWorkflowCancellationTests(testOutputHelper, builder =>
    FailingPageReadTests.Configure(builder, failureCount: 3))
{
    [Fact(DisplayName = "A page skipped after the retry budget leaves its children uncancelled but the next page is still cancelled")]
    public async Task CancellingTheWaitingBulkDispatchActivity_WhenTheFirstPageExhaustsTheRetryBudget_SkipsOnlyThatPage()
    {
        const int childCount = BulkDispatchAndWaitInForkWorkflow.ChildCount;

        // Arrange: more than one page of children, ordered the same way the cancel cascade reads them.
        var parentId = await StartParentAsync(nameof(BulkDispatchAndWaitInForkWorkflow));
        var childIds = (await WaitForChildrenAsync(parentId, nameof(BlockingChildWorkflow), childCount, IsSuspended)).Select(x => x.Id).Order().ToList();

        // Act: the first page's three in-place attempts all throw, so that page is skipped. Those attempts use up the
        // store-wide failure budget of 3, so the second page reads fine.
        var resumed = await ResumeAsync(parentId, BulkDispatchAndWaitInForkWorkflow.ProceedActivityId);
        Assert.Equal(WorkflowStatus.Finished, resumed.Status);
        Assert.Equal(WorkflowSubStatus.Finished, resumed.SubStatus);
        Assert.Empty((await ExportStateAsync(parentId)).Incidents);

        // Only the short second page was cancelled; the skipped first page's children keep running.
        Assert.Equal(childIds.Skip(100), CancellationTargets.Order());
    }
}

/// <summary>
/// What happens when every cancel-cascade page read fails, through every in-place retry, until the consecutive-skip cap.
/// </summary>
public class GivingUpPageReadTests : ChildWorkflowCancellationTests
{
    private readonly RejectedCascadeReadCounter _rejectedReads;

    public GivingUpPageReadTests(ITestOutputHelper testOutputHelper) : this(testOutputHelper, new RejectedCascadeReadCounter())
    {
    }

    private GivingUpPageReadTests(ITestOutputHelper testOutputHelper, RejectedCascadeReadCounter rejectedReads) : base(
        testOutputHelper,
        builder => FailingPageReadTests.Configure(builder, failureCount: int.MaxValue, rejectedReads))
    {
        _rejectedReads = rejectedReads;
    }

    [Fact(DisplayName = "Paging gives up after three consecutive failed page reads")]
    public async Task CancellingTheWaitingBulkDispatchActivity_WhenEveryPageReadFails_GivesUpAfterTheCap()
    {
        const int childCount = BulkDispatchAndWaitInForkWorkflow.ChildCount;

        // Arrange: children exist so the waiting activity has something to look for. Every cascade read will throw.
        var parentId = await StartParentAsync(nameof(BulkDispatchAndWaitInForkWorkflow));
        await WaitForChildrenAsync(parentId, nameof(BlockingChildWorkflow), childCount, IsSuspended);

        // Act: each page fails, is retried, then skipped, until the cap. The parent must still finish.
        var resumed = await ResumeAsync(parentId, BulkDispatchAndWaitInForkWorkflow.ProceedActivityId);
        Assert.Equal(WorkflowStatus.Finished, resumed.Status);
        Assert.Equal(WorkflowSubStatus.Finished, resumed.SubStatus);
        Assert.Empty((await ExportStateAsync(parentId)).Incidents);

        Assert.Empty(CancellationTargets);
        // Three unreadable pages, each tried until the in-place retry budget is spent. A cap of 1 or 2, or the
        // #8837 no-retry loop, cannot reach 9.
        Assert.Equal(9, _rejectedReads.Count);
    }
}

/// <summary>
/// What happens when a page read throws an <see cref="OperationCanceledException"/> that is not from the caller's token.
/// </summary>
public class UnrelatedCanceledPageReadTests(ITestOutputHelper testOutputHelper) : ChildWorkflowCancellationTests(testOutputHelper, builder =>
    FailingPageReadTests.Configure(builder, throwCanceled: true))
{
    [Fact(DisplayName = "An unrelated OperationCanceledException on a page read is retried and no page is skipped")]
    public async Task CancellingTheWaitingBulkDispatchActivity_WhenAPageReadThrowsUnrelatedOCE_RetriesAndCancelsEveryPage()
    {
        const int childCount = BulkDispatchAndWaitInForkWorkflow.ChildCount;

        // Arrange: more than one page of children. The first cascade read throws OCE while the caller's token stays live.
        var parentId = await StartParentAsync(nameof(BulkDispatchAndWaitInForkWorkflow));
        var childIds = (await WaitForChildrenAsync(parentId, nameof(BlockingChildWorkflow), childCount, IsSuspended)).Select(x => x.Id).Order().ToList();

        // Act: the unrelated OCE is retried like any other failure. The parent must still finish, and every child is cancelled.
        var resumed = await ResumeAsync(parentId, BulkDispatchAndWaitInForkWorkflow.ProceedActivityId);
        Assert.Equal(WorkflowStatus.Finished, resumed.Status);
        Assert.Equal(WorkflowSubStatus.Finished, resumed.SubStatus);
        Assert.Empty((await ExportStateAsync(parentId)).Incidents);

        Assert.Equal(childIds, CancellationTargets.Order());
    }
}
