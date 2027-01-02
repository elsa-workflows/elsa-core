using Elsa.Testing.Shared;
using Elsa.Workflows;
using Elsa.Workflows.Activities;
using Elsa.Workflows.Pipelines.WorkflowExecution;
using Elsa.Workflows.Runtime.Middleware.Workflows;
using Elsa.Workflows.Runtime.Options;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace Elsa.Workflows.Runtime.UnitTests.Services;

public class TenantExecutionLimitResolverTests
{
    [Fact]
    public void Resolve_UnsetOptions_AreUnlimited()
    {
        var resolver = CreateResolver(new TenantExecutionLimitOptions());

        var limits = resolver.Resolve("tenant-a");

        Assert.True(limits.IsUnlimited);
        Assert.Null(limits.MaxExecutionTime);
    }

    [Fact]
    public void Resolve_TenantOverride_ReplacesOnlySetLimits()
    {
        var options = new TenantExecutionLimitOptions
        {
            Default = new TenantExecutionLimits { MaxExecutionTime = TimeSpan.FromMinutes(5) },
            Tenants = { ["tenant-a"] = new TenantExecutionLimits { MaxExecutionTime = TimeSpan.FromMinutes(1) } }
        };
        var resolver = CreateResolver(options);

        Assert.Equal(TimeSpan.FromMinutes(1), resolver.Resolve("tenant-a").MaxExecutionTime);
        Assert.Equal(TimeSpan.FromMinutes(5), resolver.Resolve("tenant-b").MaxExecutionTime);
    }

    [Fact]
    public void Resolve_OptionsReload_AppliesToNextResolve()
    {
        var monitor = new TestOptionsMonitor(new TenantExecutionLimitOptions());
        var resolver = new TenantExecutionLimitResolver(monitor);
        Assert.True(resolver.Resolve("tenant-a").IsUnlimited);

        monitor.CurrentValue = new TenantExecutionLimitOptions
        {
            Default = new TenantExecutionLimits { MaxExecutionTime = TimeSpan.FromMinutes(2) }
        };

        Assert.Equal(TimeSpan.FromMinutes(2), resolver.Resolve("tenant-a").MaxExecutionTime);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Resolve_NonPositiveLimit_Throws(int maxSeconds)
    {
        var options = new TenantExecutionLimitOptions
        {
            Default = new TenantExecutionLimits { MaxExecutionTime = TimeSpan.FromSeconds(maxSeconds) }
        };
        var resolver = CreateResolver(options);

        Assert.Throws<InvalidOperationException>(() => resolver.Resolve("tenant-a"));
    }

    private static TenantExecutionLimitResolver CreateResolver(TenantExecutionLimitOptions options) =>
        new(new TestOptionsMonitor(options));

    private sealed class TestOptionsMonitor(TenantExecutionLimitOptions currentValue) : IOptionsMonitor<TenantExecutionLimitOptions>
    {
        public TenantExecutionLimitOptions CurrentValue { get; set; } = currentValue;

        public TenantExecutionLimitOptions Get(string? name) => CurrentValue;

        public IDisposable? OnChange(Action<TenantExecutionLimitOptions, string?> listener) => null;
    }
}

public class TenantExecutionLimitMiddlewareTests
{
    [Fact]
    public async Task Invoke_UnsetLimits_RunsWithoutLimit()
    {
        var context = await CreateContextAsync("tenant-a");
        var ran = false;
        var middleware = CreateMiddleware(new TenantExecutionLimitOptions(), _ =>
        {
            ran = true;
            return ValueTask.CompletedTask;
        });

        await middleware.InvokeAsync(context);

        Assert.True(ran);
        Assert.NotEqual(WorkflowSubStatus.Cancelled, context.SubStatus);
    }

    [Fact]
    public async Task Invoke_ExecutionTimeExceeded_CancelsWorkflow()
    {
        var options = new TenantExecutionLimitOptions
        {
            Default = new TenantExecutionLimits { MaxExecutionTime = TimeSpan.FromMilliseconds(50) }
        };
        var context = await CreateContextAsync("tenant-a");

        var middleware = CreateMiddleware(options, async ctx =>
        {
            // Simulate a long-running execution that only stops when cancelled.
            while (ctx.SubStatus != WorkflowSubStatus.Cancelled)
                await Task.Delay(10);
        });

        await middleware.InvokeAsync(context).AsTask().WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(WorkflowSubStatus.Cancelled, context.SubStatus);
    }

    [Fact]
    public async Task Invoke_NestedChild_OuterTimeoutCancelsChild_WithoutPropagating()
    {
        var options = new TenantExecutionLimitOptions
        {
            Default = new TenantExecutionLimits { MaxExecutionTime = TimeSpan.FromMilliseconds(50) }
        };
        var childContext = await CreateContextAsync("tenant-a");
        var outerContext = await CreateContextAsync("tenant-a");
        childContext.ParentWorkflowInstanceId = outerContext.Id;

        var middleware = CreateMiddleware(options, async ctx =>
        {
            // Inline child sharing the outer time budget; it only stops when the outer timeout
            // cancels the outer execution, which cancels the child's token too.
            var nested = CreateMiddleware(options, async _ =>
            {
                while (ctx.SubStatus != WorkflowSubStatus.Cancelled)
                    await Task.Delay(10);
                throw new OperationCanceledException(new CancellationToken(true));
            });
            await nested.InvokeAsync(childContext);
        });

        // Neither the child nor the outer execution surfaces the timeout as an exception, so both runners
        // can commit their cancelled state.
        await middleware.InvokeAsync(outerContext).AsTask().WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task Invoke_NestedChild_CallerCancellation_Propagates()
    {
        // Arrange
        using var cts = new CancellationTokenSource();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var options = new TenantExecutionLimitOptions
        {
            Default = new TenantExecutionLimits { MaxExecutionTime = TimeSpan.FromMinutes(5) }
        };
        var childContext = await CreateContextAsync("tenant-a", cts.Token);
        var outerContext = await CreateContextAsync("tenant-a", cts.Token);
        childContext.ParentWorkflowInstanceId = outerContext.Id;

        var middleware = CreateMiddleware(options, async _ =>
        {
            var nested = CreateMiddleware(options, async ctx =>
            {
                started.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, ctx.CancellationToken);
            });
            await nested.InvokeAsync(childContext);
        });

        // Act
        var invoke = middleware.InvokeAsync(outerContext).AsTask();
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await cts.CancelAsync();

        // Assert
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => invoke.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task Invoke_TopLevelCancel_CancelsWorkflow()
    {
        var options = new TenantExecutionLimitOptions
        {
            Default = new TenantExecutionLimits { MaxExecutionTime = TimeSpan.FromMinutes(5) }
        };
        var context = await CreateContextAsync("tenant-a");
        var middleware = CreateMiddleware(options, ctx =>
        {
            ctx.Cancel();
            return ValueTask.CompletedTask;
        });

        await middleware.InvokeAsync(context);

        Assert.Equal(WorkflowSubStatus.Cancelled, context.SubStatus);
    }

    [Fact]
    public async Task Invoke_UnrelatedRunnerInsideOtherPipeline_KeepsOwnExecutionTimeout()
    {
        var options = new TenantExecutionLimitOptions
        {
            Tenants = { ["tenant-b"] = new TenantExecutionLimits { MaxExecutionTime = TimeSpan.FromMilliseconds(50) } }
        };
        var outerContext = await CreateContextAsync("tenant-a");
        var innerContext = await CreateContextAsync("tenant-b");

        var middleware = CreateMiddleware(options, async _ =>
        {
            // An unrelated tenant-b instance started from inside tenant-a's pipeline has no parent chain
            // to the entered instance, so tenant-b must still get its own timeout instead of sharing
            // tenant-a's unset budget.
            var inner = CreateMiddleware(options, async ctx =>
            {
                while (ctx.SubStatus != WorkflowSubStatus.Cancelled)
                    await Task.Delay(10);
            });
            await inner.InvokeAsync(innerContext);
        });

        await middleware.InvokeAsync(outerContext).AsTask().WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(WorkflowSubStatus.Cancelled, innerContext.SubStatus);
        Assert.NotEqual(WorkflowSubStatus.Cancelled, outerContext.SubStatus);
    }

    private static TenantExecutionLimitMiddleware CreateMiddleware(
        TenantExecutionLimitOptions options, WorkflowMiddlewareDelegate next)
    {
        var monitor = Substitute.For<IOptionsMonitor<TenantExecutionLimitOptions>>();
        monitor.CurrentValue.Returns(options);
        var resolver = new TenantExecutionLimitResolver(monitor);
        return new TenantExecutionLimitMiddleware(next, resolver);
    }

    private static async Task<WorkflowExecutionContext> CreateContextAsync(string tenantId, CancellationToken cancellationToken = default)
    {
        var context = (await new ActivityTestFixture(new WriteLine("test")).BuildAsync(cancellationToken)).WorkflowExecutionContext;
        context.TenantId = tenantId;
        return context;
    }
}

public class ValidateTenantExecutionLimitOptionsTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Validate_InvalidLimit_Fails(int maxSeconds)
    {
        var options = new TenantExecutionLimitOptions
        {
            Tenants = { ["tenant-a"] = new TenantExecutionLimits { MaxExecutionTime = TimeSpan.FromSeconds(maxSeconds) } }
        };
        var result = new Elsa.Extensions.ValidateTenantExecutionLimitOptions().Validate(null, options);
        Assert.True(result.Failed);
    }

    [Fact]
    public void Validate_ValidAndUnset_Succeeds()
    {
        var options = new TenantExecutionLimitOptions { Default = new TenantExecutionLimits { MaxExecutionTime = TimeSpan.FromDays(1) } };
        Assert.True(new Elsa.Extensions.ValidateTenantExecutionLimitOptions().Validate(null, options).Succeeded);
    }
}
