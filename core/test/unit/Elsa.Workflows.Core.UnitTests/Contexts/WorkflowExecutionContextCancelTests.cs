using System.Collections.Generic;
using System.Reflection;
using Elsa.Testing.Shared;
using Elsa.Workflows.Activities;

namespace Elsa.Workflows.Core.UnitTests.Contexts;

public class WorkflowExecutionContextCancelTests
{
    [Fact]
    public async Task Cancel_WhenCalledReEntrantlyFromASourceCallback_DoesNotThrow()
    {
        // Arrange
        var context = await CreateContextAsync();
        using var reentrantSource = new CancellationTokenSource();
        reentrantSource.Token.Register(context.Cancel);
        CancellationTokenSourcesOf(context).Add(reentrantSource);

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
        var context = await CreateContextAsync();
        var ready = new Barrier(2);
        var otherCancelDone = new ManualResetEventSlim(false);
        using var blockingSource = new CancellationTokenSource();
        blockingSource.Token.Register(() =>
        {
            Assert.True(ready.SignalAndWait(TimeSpan.FromSeconds(5)));
            Assert.True(otherCancelDone.Wait(TimeSpan.FromSeconds(5)));
        });
        CancellationTokenSourcesOf(context).Add(blockingSource);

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
            Assert.True(ready.SignalAndWait(TimeSpan.FromSeconds(5)));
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
        Assert.True(thread1.Join(TimeSpan.FromSeconds(10)));
        Assert.True(thread2.Join(TimeSpan.FromSeconds(10)));

        // Assert
        Assert.Null(thread1Exception);
        Assert.Null(thread2Exception);
        Assert.Equal(WorkflowSubStatus.Cancelled, context.SubStatus);
    }

    private static async Task<WorkflowExecutionContext> CreateContextAsync()
    {
        var activityContext = await new ActivityTestFixture(new WriteLine("test")).BuildAsync();
        return activityContext.WorkflowExecutionContext;
    }

    private static ICollection<CancellationTokenSource> CancellationTokenSourcesOf(WorkflowExecutionContext context)
    {
        var field = typeof(WorkflowExecutionContext).GetField("_cancellationTokenSources", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(field);
        var sources = field.GetValue(context) as ICollection<CancellationTokenSource>;
        Assert.NotNull(sources);
        return sources;
    }
}
