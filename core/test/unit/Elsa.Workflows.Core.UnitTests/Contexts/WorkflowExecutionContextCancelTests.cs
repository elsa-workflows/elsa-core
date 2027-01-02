using Elsa.Testing.Shared;
using Elsa.Workflows.Activities;

namespace Elsa.Workflows.Core.UnitTests.Contexts;

public class WorkflowExecutionContextCancelTests
{
    [Fact]
    public async Task Cancel_ReentrantFromExecutionTokenCallback_DoesNotThrow()
    {
        var context = (await new ActivityTestFixture(new WriteLine("test")).BuildAsync()).WorkflowExecutionContext;
        using var registration = context.ExecutionCancellationToken.Register(context.Cancel);

        var exception = Record.Exception(context.Cancel);

        Assert.Null(exception);
        Assert.Equal(WorkflowSubStatus.Cancelled, context.SubStatus);
    }
}
