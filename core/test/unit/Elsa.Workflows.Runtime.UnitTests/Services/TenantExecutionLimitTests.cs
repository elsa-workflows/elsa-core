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
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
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
    public void TryAcquireExecutionSlot_AtConcurrencyLimit_RejectsImmediately_OtherTenantUnaffected()
    {
        var tracker = new InMemoryTenantExecutionTracker();
        Assert.True(tracker.TryAcquireExecutionSlot("tenant-a", 1, out var first));
        using (first)
        {
            Assert.False(tracker.TryAcquireExecutionSlot("tenant-a", 1, out var rejected));
            Assert.Null(rejected);
            Assert.True(tracker.TryAcquireExecutionSlot("tenant-b", 1, out var otherTenant));
            otherTenant!.Dispose();
            Assert.Equal(new TenantExecutionCounts(0, 1), tracker.GetCounts("tenant-a"));
        }
        Assert.True(tracker.TryAcquireExecutionSlot("tenant-a", 1, out var next));
        next!.Dispose();
    }

    [Fact]
    public void TryAcquireExecutionSlot_Unlimited_AlwaysSucceedsAndCounts()
    {
        var tracker = new InMemoryTenantExecutionTracker();
        var leases = new List<IDisposable>();
        for (var i = 0; i < 50; i++)
        {
            Assert.True(tracker.TryAcquireExecutionSlot("tenant-a", null, out var lease));
            leases.Add(lease!);
        }
        Assert.Equal(50, tracker.GetCounts("tenant-a").Running);
        // Enabling a limit at runtime accounts for work already in flight.
        Assert.False(tracker.TryAcquireExecutionSlot("tenant-a", 50, out _));
        foreach (var lease in leases)
            lease.Dispose();
        Assert.Equal(0, tracker.GetCounts("tenant-a").Running);
    }

    [Fact]
    public void ExecutionLease_DisposedTwice_ReleasesOnce()
    {
        var tracker = new InMemoryTenantExecutionTracker();
        Assert.True(tracker.TryAcquireExecutionSlot("tenant-a", 1, out var lease));
        lease!.Dispose();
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
        Assert.Equal(new TenantExecutionCounts(0, 0), tracker.GetCounts("tenant-a"));
    }

    [Fact]
    public async Task Invoke_ConcurrencyLimitReached_RejectsImmediately_OtherTenantRuns_InstanceNotCancelled()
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

        // Same tenant at its limit: rejected straight away, never queued behind the running execution,
        // and the instance is left untouched so the execution can be retried.
        var secondContext = await CreateContextAsync("tenant-a");
        var secondRan = false;
        var fault = await Assert.ThrowsAsync<Elsa.Workflows.Exceptions.FaultException>(() =>
            CreateMiddleware(options, tracker, _ =>
            {
                secondRan = true;
                return ValueTask.CompletedTask;
            }).InvokeAsync(secondContext).AsTask().WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(RuntimeFaultCodes.TenantExecutionLimitExceeded, fault.Code);
        Assert.False(secondRan);
        Assert.NotEqual(WorkflowSubStatus.Cancelled, secondContext.SubStatus);

        var otherTenantRan = false;
        await CreateMiddleware(options, tracker, _ =>
        {
            otherTenantRan = true;
            return ValueTask.CompletedTask;
        }).InvokeAsync(await CreateContextAsync("tenant-b"));
        Assert.True(otherTenantRan);

        releaseFirst.SetResult();
        await first.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(new TenantExecutionCounts(0, 0), tracker.GetCounts("tenant-a"));
    }

    [Fact]
    public async Task Invoke_NestedSameTenant_DoesNotRejectAgainstOwnSlot()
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
        Assert.Equal(new TenantExecutionCounts(0, 0), tracker.GetCounts("tenant-a"));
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
        Assert.Equal(new TenantExecutionCounts(0, 0), tracker.GetCounts("tenant-a"));
    }

    [Fact]
    public async Task Invoke_NestedChild_OuterTimeoutCancelsChild_WithoutPropagating()
    {
        var options = new TenantExecutionLimitOptions
        {
            Default = new TenantExecutionLimits { MaxConcurrentInstances = 1, MaxExecutionTime = TimeSpan.FromMilliseconds(50) }
        };
        var tracker = new InMemoryTenantExecutionTracker();
        var childContext = await CreateContextAsync("tenant-a");

        var middleware = CreateMiddleware(options, tracker, async ctx =>
        {
            // Inline child sharing the outer slot and time budget; it only stops when the outer timeout
            // cancels the outer execution, which cancels the child's token too.
            var nested = CreateMiddleware(options, tracker, async _ =>
            {
                while (ctx.SubStatus != WorkflowSubStatus.Cancelled)
                    await Task.Delay(10);
                throw new OperationCanceledException(new CancellationToken(true));
            });
            await nested.InvokeAsync(childContext);
        });

        // Neither the child nor the outer execution surfaces the timeout as an exception, so both runners
        // can commit their cancelled state.
        await middleware.InvokeAsync(await CreateContextAsync("tenant-a")).AsTask().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(new TenantExecutionCounts(0, 0), tracker.GetCounts("tenant-a"));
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

public class ValidateTenantExecutionLimitOptionsTests
{
    [Theory]
    [InlineData(0, null, null)]
    [InlineData(null, -1, null)]
    [InlineData(null, null, 0)]
    public void Validate_InvalidLimit_Fails(int? maxConcurrent, int? maxQueue, int? maxSeconds)
    {
        var options = new TenantExecutionLimitOptions
        {
            Tenants = { ["tenant-a"] = new TenantExecutionLimits { MaxConcurrentInstances = maxConcurrent, MaxQueueDepth = maxQueue, MaxExecutionTime = maxSeconds == null ? null : TimeSpan.FromSeconds(maxSeconds.Value) } }
        };
        var result = new Elsa.Extensions.ValidateTenantExecutionLimitOptions().Validate(null, options);
        Assert.True(result.Failed);
    }

    [Fact]
    public void Validate_ValidAndUnset_Succeeds()
    {
        var options = new TenantExecutionLimitOptions { Default = new TenantExecutionLimits { MaxConcurrentInstances = 2, MaxExecutionTime = TimeSpan.FromDays(1) } };
        Assert.True(new Elsa.Extensions.ValidateTenantExecutionLimitOptions().Validate(null, options).Succeeded);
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
            tracker,
            Substitute.For<IServiceScopeFactory>(),
            NullLogger<DispatchWorkflowCommandHandler>.Instance,
            TimeProvider.System);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            handler.HandleAsync(new DispatchTriggerWorkflowsCommand("TestActivity", new object()), CancellationToken.None));

        Assert.Equal(0, tracker.GetCounts("tenant-a").Queued);
    }
}

public class DispatchWorkflowCommandHandlerRequeueTests
{
    [Fact]
    public async Task Handle_ConcurrencyLimitFault_RequeuesAcceptedCommand()
    {
        var tracker = new InMemoryTenantExecutionTracker();
        var stimulusSender = Substitute.For<IStimulusSender>();
        stimulusSender.SendAsync(Arg.Any<string>(), Arg.Any<object>(), Arg.Any<StimulusMetadata>(), Arg.Any<CancellationToken>())
            .Returns<Task<SendStimulusResult>>(_ => throw new Elsa.Workflows.Exceptions.FaultException(
                RuntimeFaultCodes.TenantExecutionLimitExceeded, RuntimeFaultCategories.Dispatch, DefaultFaultTypes.System, "at limit"));
        var tenantAccessor = Substitute.For<ITenantAccessor>();
        tenantAccessor.TenantId.Returns("tenant-a");

        var commandSender = Substitute.For<ICommandSender>();
        var resent = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        commandSender.SendAsync(Arg.Any<DispatchTriggerWorkflowsCommand>(), Arg.Any<ICommandStrategy>(), Arg.Any<IDictionary<object, object>>(), Arg.Any<CancellationToken>())
            .Returns(_ => { resent.TrySetResult(); return Task.CompletedTask; });
        var services = new ServiceCollection();
        services.AddSingleton(commandSender);
        await using var provider = services.BuildServiceProvider();

        var handler = new DispatchWorkflowCommandHandler(
            stimulusSender,
            Substitute.For<IWorkflowRuntime>(),
            Substitute.For<INotificationSender>(),
            tenantAccessor,
            tracker,
            provider.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<DispatchWorkflowCommandHandler>.Instance,
            new ImmediateTimeProvider());

        var command = new DispatchTriggerWorkflowsCommand("TestActivity", new object());
        await handler.HandleAsync(command, CancellationToken.None);

        // The accepted command is preserved and re-queued in the background instead of being dropped.
        await resent.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await commandSender.Received(1).SendAsync(command, Arg.Any<ICommandStrategy>(), Arg.Any<IDictionary<object, object>>(), Arg.Any<CancellationToken>());
    }

    /// <summary>Time provider whose timers fire immediately, so the requeue delay does not slow the test.</summary>
    private sealed class ImmediateTimeProvider : TimeProvider
    {
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            callback(state);
            return Substitute.For<ITimer>();
        }
    }
}
