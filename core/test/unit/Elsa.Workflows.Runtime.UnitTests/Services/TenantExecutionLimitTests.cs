using Elsa.Common.Multitenancy;
using Elsa.Testing.Shared;
using Elsa.Workflows;
using Elsa.Workflows.Activities;
using Elsa.Workflows.Pipelines.WorkflowExecution;
using Elsa.Mediator.Contracts;
using Elsa.Workflows.Runtime.Commands;
using Elsa.Workflows.Runtime.Handlers;
using Elsa.Workflows.Runtime.Middleware.Workflows;
using Elsa.Workflows.Runtime.Results;
using Elsa.Workflows.Runtime.Options;
using Elsa.Workflows.Runtime.Requests;
using Elsa.Workflows.Runtime.Responses;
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
        Assert.Null(limits.MaxConcurrentInstances);
        Assert.Null(limits.MaxQueueDepth);
        Assert.Null(limits.MaxExecutionTime);
    }

    [Fact]
    public void Resolve_TenantOverride_ReplacesOnlySetLimits()
    {
        var options = new TenantExecutionLimitOptions
        {
            Default = new TenantExecutionLimits { MaxConcurrentInstances = 4, MaxQueueDepth = 10, MaxExecutionTime = TimeSpan.FromMinutes(5) },
            Tenants = { ["tenant-a"] = new TenantExecutionLimits { MaxConcurrentInstances = 1 } }
        };
        var resolver = CreateResolver(options);

        var tenantA = resolver.Resolve("tenant-a");
        var tenantB = resolver.Resolve("tenant-b");

        Assert.Equal(1, tenantA.MaxConcurrentInstances);
        Assert.Equal(10, tenantA.MaxQueueDepth);
        Assert.Equal(TimeSpan.FromMinutes(5), tenantA.MaxExecutionTime);
        Assert.Equal(4, tenantB.MaxConcurrentInstances);
    }

    [Fact]
    public void Resolve_OptionsReload_AppliesToNextResolve()
    {
        var monitor = new TestOptionsMonitor(new TenantExecutionLimitOptions());
        var resolver = new TenantExecutionLimitResolver(monitor);
        Assert.True(resolver.Resolve("tenant-a").IsUnlimited);

        monitor.CurrentValue = new TenantExecutionLimitOptions
        {
            Default = new TenantExecutionLimits { MaxQueueDepth = 2 }
        };

        Assert.Equal(2, resolver.Resolve("tenant-a").MaxQueueDepth);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Resolve_NonPositiveLimit_Throws(int maxQueueDepth)
    {
        var options = new TenantExecutionLimitOptions
        {
            Default = new TenantExecutionLimits { MaxQueueDepth = maxQueueDepth }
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

public class InMemoryTenantExecutionTrackerTests
{
    [Fact]
    public void TryAcquireQueueSlot_Unlimited_AlwaysSucceedsAndCounts()
    {
        var tracker = new InMemoryTenantExecutionTracker();

        for (var i = 0; i < 100; i++)
            Assert.True(tracker.TryAcquireQueueSlot("tenant-a", null));

        Assert.Equal(100, tracker.GetCounts("tenant-a").Queued);
    }

    [Fact]
    public void TryAcquireQueueSlot_AtLimit_RejectsOnlyThatTenant()
    {
        var tracker = new InMemoryTenantExecutionTracker();

        Assert.True(tracker.TryAcquireQueueSlot("tenant-a", 1));
        Assert.False(tracker.TryAcquireQueueSlot("tenant-a", 1));
        Assert.True(tracker.TryAcquireQueueSlot("tenant-b", 1));

        tracker.ReleaseQueueSlot("tenant-a");
        Assert.True(tracker.TryAcquireQueueSlot("tenant-a", 1));
    }

    [Fact]
    public void ReleaseQueueSlot_NothingQueued_DoesNotGoNegative()
    {
        var tracker = new InMemoryTenantExecutionTracker();

        tracker.ReleaseQueueSlot("tenant-a");
        tracker.ReleaseQueueSlot("tenant-a");

        Assert.Equal(0, tracker.GetCounts("tenant-a").Queued);
    }

    [Fact]
    public async Task AcquireExecutionSlot_AtConcurrencyLimit_WaitsUntilRelease_OtherTenantUnaffected()
    {
        var tracker = new InMemoryTenantExecutionTracker();
        using var first = await tracker.AcquireExecutionSlotAsync("tenant-a", 1);

        var second = tracker.AcquireExecutionSlotAsync("tenant-a", 1).AsTask();
        using var otherTenant = await tracker.AcquireExecutionSlotAsync("tenant-b", 1);

        Assert.False(second.IsCompleted);
        Assert.Equal(new TenantExecutionCounts(0, 1, 1), tracker.GetCounts("tenant-a"));

        first.Dispose();
        using var secondLease = await second.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(new TenantExecutionCounts(0, 1, 0), tracker.GetCounts("tenant-a"));
    }

    [Fact]
    public async Task AcquireExecutionSlot_Unlimited_NeverWaits()
    {
        var tracker = new InMemoryTenantExecutionTracker();
        var leases = new List<IDisposable>();

        for (var i = 0; i < 50; i++)
            leases.Add(await tracker.AcquireExecutionSlotAsync("tenant-a", null));

        Assert.Equal(50, tracker.GetCounts("tenant-a").Running);

        foreach (var lease in leases)
            lease.Dispose();

        Assert.Equal(0, tracker.GetCounts("tenant-a").Running);
    }

    [Fact]
    public async Task AcquireExecutionSlot_WaiterCancelled_DoesNotConsumeSlot()
    {
        var tracker = new InMemoryTenantExecutionTracker();
        using var first = await tracker.AcquireExecutionSlotAsync("tenant-a", 1);
        using var cancellationSource = new CancellationTokenSource();

        var waiting = tracker.AcquireExecutionSlotAsync("tenant-a", 1, cancellationSource.Token).AsTask();
        await cancellationSource.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
        Assert.Equal(new TenantExecutionCounts(0, 1, 0), tracker.GetCounts("tenant-a"));

        first.Dispose();
        using var next = await tracker.AcquireExecutionSlotAsync("tenant-a", 1).AsTask().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(1, tracker.GetCounts("tenant-a").Running);
    }

    [Fact]
    public async Task ExecutionLease_DisposedTwice_ReleasesOnce()
    {
        var tracker = new InMemoryTenantExecutionTracker();
        var lease = await tracker.AcquireExecutionSlotAsync("tenant-a", 1);

        lease.Dispose();
        lease.Dispose();

        Assert.Equal(0, tracker.GetCounts("tenant-a").Running);
    }
}

public class TenantExecutionLimitingWorkflowDispatcherTests
{
    [Fact]
    public async Task Dispatch_UnsetLimits_AlwaysDelegates()
    {
        var (dispatcher, inner, tracker) = CreateDispatcher(new TenantExecutionLimitOptions(), "tenant-a");

        for (var i = 0; i < 20; i++)
        {
            var response = await dispatcher.DispatchAsync(new DispatchWorkflowDefinitionRequest(), null);
            Assert.True(response.Succeeded);
        }

        await inner.Received(20).DispatchAsync(Arg.Any<DispatchWorkflowDefinitionRequest>(), Arg.Any<DispatchWorkflowOptions?>(), Arg.Any<CancellationToken>());
        Assert.Equal(20, tracker.GetCounts("tenant-a").Queued);
    }

    [Fact]
    public async Task Dispatch_QueueDepthReached_RejectsWithFault_OtherTenantStillDispatches()
    {
        var options = new TenantExecutionLimitOptions
        {
            Tenants = { ["tenant-a"] = new TenantExecutionLimits { MaxQueueDepth = 1 } }
        };
        var tracker = new InMemoryTenantExecutionTracker();
        var inner = Substitute.For<IWorkflowDispatcher>();
        inner.DispatchAsync(Arg.Any<DispatchWorkflowDefinitionRequest>(), Arg.Any<DispatchWorkflowOptions?>(), Arg.Any<CancellationToken>())
            .Returns(DispatchWorkflowResponse.Success());
        var resolver = new TenantExecutionLimitResolver(new TestOptionsMonitor(options));

        var tenantA = CreateDispatcher(inner, tracker, resolver, "tenant-a");
        var tenantB = CreateDispatcher(inner, tracker, resolver, "tenant-b");

        Assert.True((await tenantA.DispatchAsync(new DispatchWorkflowDefinitionRequest(), null)).Succeeded);

        var rejected = await tenantA.DispatchAsync(new DispatchWorkflowDefinitionRequest(), null);
        Assert.False(rejected.Succeeded);
        Assert.Equal(RuntimeFaultCodes.TenantExecutionLimitExceeded, rejected.Fault!.Code);

        Assert.True((await tenantB.DispatchAsync(new DispatchWorkflowDefinitionRequest(), null)).Succeeded);

        // Execution of tenant-a starting frees its queue slot.
        tracker.ReleaseQueueSlot("tenant-a");
        Assert.True((await tenantA.DispatchAsync(new DispatchWorkflowDefinitionRequest(), null)).Succeeded);
    }

    [Fact]
    public async Task Dispatch_InnerFaults_ReleasesQueueSlot()
    {
        var options = new TenantExecutionLimitOptions
        {
            Default = new TenantExecutionLimits { MaxQueueDepth = 1 }
        };
        var (dispatcher, inner, tracker) = CreateDispatcher(options, "tenant-a");
        inner.DispatchAsync(Arg.Any<DispatchWorkflowDefinitionRequest>(), Arg.Any<DispatchWorkflowOptions?>(), Arg.Any<CancellationToken>())
            .Returns(DispatchWorkflowResponse.UnknownChannel());

        var response = await dispatcher.DispatchAsync(new DispatchWorkflowDefinitionRequest(), null);

        Assert.False(response.Succeeded);
        Assert.Equal(0, tracker.GetCounts("tenant-a").Queued);
    }

    [Fact]
    public async Task Dispatch_InnerThrows_ReleasesQueueSlot()
    {
        var options = new TenantExecutionLimitOptions
        {
            Default = new TenantExecutionLimits { MaxQueueDepth = 1 }
        };
        var (dispatcher, inner, tracker) = CreateDispatcher(options, "tenant-a");
        inner.DispatchAsync(Arg.Any<DispatchWorkflowDefinitionRequest>(), Arg.Any<DispatchWorkflowOptions?>(), Arg.Any<CancellationToken>())
            .Returns<Task<DispatchWorkflowResponse>>(_ => throw new InvalidOperationException("boom"));

        await Assert.ThrowsAsync<InvalidOperationException>(() => dispatcher.DispatchAsync(new DispatchWorkflowDefinitionRequest(), null));
        Assert.Equal(0, tracker.GetCounts("tenant-a").Queued);
    }

    private static (TenantExecutionLimitingWorkflowDispatcher Dispatcher, IWorkflowDispatcher Inner, InMemoryTenantExecutionTracker Tracker) CreateDispatcher(
        TenantExecutionLimitOptions options, string tenantId)
    {
        var inner = Substitute.For<IWorkflowDispatcher>();
        inner.DispatchAsync(Arg.Any<DispatchWorkflowDefinitionRequest>(), Arg.Any<DispatchWorkflowOptions?>(), Arg.Any<CancellationToken>())
            .Returns(DispatchWorkflowResponse.Success());
        var tracker = new InMemoryTenantExecutionTracker();
        var resolver = new TenantExecutionLimitResolver(new TestOptionsMonitor(options));
        return (CreateDispatcher(inner, tracker, resolver, tenantId), inner, tracker);
    }

    private static TenantExecutionLimitingWorkflowDispatcher CreateDispatcher(
        IWorkflowDispatcher inner, InMemoryTenantExecutionTracker tracker, TenantExecutionLimitResolver resolver, string tenantId)
    {
        var tenantAccessor = Substitute.For<ITenantAccessor>();
        tenantAccessor.TenantId.Returns(tenantId);
        return new TenantExecutionLimitingWorkflowDispatcher(inner, tenantAccessor, resolver, tracker);
    }

    private sealed class TestOptionsMonitor(TenantExecutionLimitOptions currentValue) : IOptionsMonitor<TenantExecutionLimitOptions>
    {
        public TenantExecutionLimitOptions CurrentValue { get; } = currentValue;

        public TenantExecutionLimitOptions Get(string? name) => CurrentValue;

        public IDisposable? OnChange(Action<TenantExecutionLimitOptions, string?> listener) => null;
    }
}

public class TenantExecutionLimitMiddlewareTests
{
    [Fact]
    public async Task Invoke_UnsetLimits_RunsWithoutLimit()
    {
        var tracker = new InMemoryTenantExecutionTracker();
        var context = await CreateContextAsync("tenant-a");
        var ran = false;
        var middleware = CreateMiddleware(new TenantExecutionLimitOptions(), tracker, _ =>
        {
            ran = true;
            return ValueTask.CompletedTask;
        });

        await middleware.InvokeAsync(context);

        Assert.True(ran);
        Assert.Equal(new TenantExecutionCounts(0, 0, 0), tracker.GetCounts("tenant-a"));
    }

    [Fact]
    public async Task Invoke_ConcurrencyLimitReached_WaitsForSlot_OtherTenantRuns()
    {
        var options = new TenantExecutionLimitOptions
        {
            Default = new TenantExecutionLimits { MaxConcurrentInstances = 1 }
        };
        var tracker = new InMemoryTenantExecutionTracker();
        var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var first = CreateMiddleware(options, tracker, async _ =>
        {
            firstStarted.SetResult();
            await releaseFirst.Task;
        }).InvokeAsync(await CreateContextAsync("tenant-a")).AsTask();
        await firstStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var secondRan = false;
        var second = CreateMiddleware(options, tracker, _ =>
        {
            secondRan = true;
            return ValueTask.CompletedTask;
        }).InvokeAsync(await CreateContextAsync("tenant-a")).AsTask();

        var otherTenantRan = false;
        await CreateMiddleware(options, tracker, _ =>
        {
            otherTenantRan = true;
            return ValueTask.CompletedTask;
        }).InvokeAsync(await CreateContextAsync("tenant-b"));

        Assert.True(otherTenantRan);
        Assert.False(secondRan);
        Assert.False(second.IsCompleted);

        releaseFirst.SetResult();
        await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(secondRan);
        Assert.Equal(new TenantExecutionCounts(0, 0, 0), tracker.GetCounts("tenant-a"));
    }

    [Fact]
    public async Task Invoke_NestedSameTenant_DoesNotWaitForOwnSlot()
    {
        var options = new TenantExecutionLimitOptions
        {
            Default = new TenantExecutionLimits { MaxConcurrentInstances = 1 }
        };
        var tracker = new InMemoryTenantExecutionTracker();
        var nestedRan = false;

        var middleware = CreateMiddleware(options, tracker, async _ =>
        {
            var nested = CreateMiddleware(options, tracker, _ =>
            {
                nestedRan = true;
                return ValueTask.CompletedTask;
            });
            await nested.InvokeAsync(await CreateContextAsync("tenant-a"));
        });

        await middleware.InvokeAsync(await CreateContextAsync("tenant-a")).AsTask().WaitAsync(TimeSpan.FromSeconds(5));

        Assert.True(nestedRan);
        Assert.Equal(new TenantExecutionCounts(0, 0, 0), tracker.GetCounts("tenant-a"));
    }

    [Fact]
    public async Task Invoke_ExecutionTimeExceeded_CancelsWorkflow()
    {
        var options = new TenantExecutionLimitOptions
        {
            Default = new TenantExecutionLimits { MaxExecutionTime = TimeSpan.FromMilliseconds(50) }
        };
        var tracker = new InMemoryTenantExecutionTracker();
        var context = await CreateContextAsync("tenant-a");

        var middleware = CreateMiddleware(options, tracker, async ctx =>
        {
            // Simulate a long-running execution that only stops when cancelled.
            while (ctx.SubStatus != WorkflowSubStatus.Cancelled)
                await Task.Delay(10);
        });

        await middleware.InvokeAsync(context).AsTask().WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(WorkflowSubStatus.Cancelled, context.SubStatus);
        Assert.Equal(new TenantExecutionCounts(0, 0, 0), tracker.GetCounts("tenant-a"));
    }

    private static TenantExecutionLimitMiddleware CreateMiddleware(
        TenantExecutionLimitOptions options, InMemoryTenantExecutionTracker tracker, WorkflowMiddlewareDelegate next)
    {
        var monitor = Substitute.For<IOptionsMonitor<TenantExecutionLimitOptions>>();
        monitor.CurrentValue.Returns(options);
        return new TenantExecutionLimitMiddleware(next, new TenantExecutionLimitResolver(monitor), tracker);
    }

    private static async Task<WorkflowExecutionContext> CreateContextAsync(string tenantId)
    {
        var context = (await new ActivityTestFixture(new WriteLine("test")).BuildAsync()).WorkflowExecutionContext;
        context.TenantId = tenantId;
        return context;
    }
}

public class DispatchWorkflowCommandHandlerQueueSlotTests
{
    [Fact]
    public async Task Handle_Pickup_ReleasesQueueSlot_EvenWhenHandlingFails()
    {
        var tracker = new InMemoryTenantExecutionTracker();
        Assert.True(tracker.TryAcquireQueueSlot("tenant-a", 1));

        var stimulusSender = Substitute.For<IStimulusSender>();
        stimulusSender.SendAsync(Arg.Any<string>(), Arg.Any<object>(), Arg.Any<StimulusMetadata>(), Arg.Any<CancellationToken>())
            .Returns<Task<SendStimulusResult>>(_ => throw new InvalidOperationException("boom"));
        var tenantAccessor = Substitute.For<ITenantAccessor>();
        tenantAccessor.TenantId.Returns("tenant-a");
        var handler = new DispatchWorkflowCommandHandler(
            stimulusSender,
            Substitute.For<IWorkflowRuntime>(),
            Substitute.For<INotificationSender>(),
            tenantAccessor,
            tracker);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            handler.HandleAsync(new DispatchTriggerWorkflowsCommand("TestActivity", new object()), CancellationToken.None));

        Assert.Equal(0, tracker.GetCounts("tenant-a").Queued);
    }
}
