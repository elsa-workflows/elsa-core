using Elsa.Testing.Shared;
using Elsa.Workflows.Activities;
using Elsa.Workflows.Models;

namespace Elsa.Workflows.Runtime.UnitTests.Extensions;

public class BookmarkExtensionsTests
{
    [Theory]
    [InlineData("tenant-a")]
    [InlineData("tenant-b")]
    public async Task MapBookmark_UsesTheWorkflowInstanceTenant(string tenantId)
    {
        var fixture = new ActivityTestFixture(new WriteLine("test"));
        var activityContext = await fixture.BuildAsync();
        var workflowContext = activityContext.WorkflowExecutionContext;
        workflowContext.Workflow.Identity = workflowContext.Workflow.Identity with { TenantId = tenantId };

        var bookmark = new Bookmark
        {
            Id = "bookmark-1",
            Name = "TestBookmark",
            Hash = "bookmark-hash",
            ActivityId = "activity-1",
            ActivityNodeId = "node-1",
            ActivityInstanceId = "activity-instance-1",
            CreatedAt = DateTimeOffset.UtcNow
        };

        var storedBookmark = workflowContext.MapBookmark(bookmark);

        Assert.Equal(tenantId, storedBookmark.TenantId);
    }
}
