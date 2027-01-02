using Elsa.Testing.Shared;
using Elsa.Workflows.Activities;

namespace Elsa.Workflows.Core.UnitTests.Contexts;

public class WorkflowExecutionContextCancelTests
{
    [Fact]
    public async Task Cancel_WhenCalledReEntrantlyFromASourceCallback_DoesNotThrow()
    {
        // Arrange
        var activityContext = await new ActivityTestFixture(new WriteLine("test")).BuildAsync();
        var context = activityContext.WorkflowExecutionContext;
        activityContext.CancellationToken.Register(context.Cancel);

        // Act
        var exception = Record.Exception(context.Cancel);

        // Assert
        Assert.Null(exception);
        Assert.Equal(WorkflowSubStatus.Cancelled, context.SubStatus);
    }

    [Fact]
    public async Task Cancel_WhenCalledConcurrently_DoesNotThrow()
    {
        // Arrange
        var activityContext = await new ActivityTestFixture(new WriteLine("test")).BuildAsync();
        var context = activityContext.WorkflowExecutionContext;
        var ready = new Barrier(2);
        var otherCancelDone = new ManualResetEventSlim(false);
        var callbackBarrierSignaled = false;
        var otherCancelWaited = false;
        var thread2BarrierSignaled = false;
        activityContext.CancellationToken.Register(() =>
        {
            callbackBarrierSignaled = ready.SignalAndWait(TimeSpan.FromSeconds(5));
            otherCancelWaited = otherCancelDone.Wait(TimeSpan.FromSeconds(5));
        });

        Exception? thread1Exception = null;
        Exception? thread2Exception = null;

        var thread1 = new Thread(() =>
        {
            try
            {
                context.Cancel();
            }
            catch (Exception ex)
            {
                thread1Exception = ex;
            }
        });
        var thread2 = new Thread(() =>
        {
            thread2BarrierSignaled = ready.SignalAndWait(TimeSpan.FromSeconds(5));
            try
            {
                context.Cancel();
            }
            catch (Exception ex)
            {
                thread2Exception = ex;
            }

            otherCancelDone.Set();
        });

        // Act
        thread1.Start();
        thread2.Start();
        var thread1Joined = thread1.Join(TimeSpan.FromSeconds(10));
        var thread2Joined = thread2.Join(TimeSpan.FromSeconds(10));

        // Assert
        Assert.True(thread1Joined);
        Assert.True(thread2Joined);
        Assert.True(callbackBarrierSignaled);
        Assert.True(thread2BarrierSignaled);
        Assert.True(otherCancelWaited);
        Assert.Null(thread1Exception);
        Assert.Null(thread2Exception);
        Assert.Equal(WorkflowSubStatus.Cancelled, context.SubStatus);
    }
}
