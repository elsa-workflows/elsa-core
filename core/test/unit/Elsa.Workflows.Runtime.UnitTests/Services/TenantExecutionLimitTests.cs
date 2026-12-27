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
using Medallion.Threading;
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

        var outerContext = await CreateContextAsync("tenant-a");
        var middleware = CreateMiddleware(options, tracker, async _ =>
        {
            var nested = CreateMiddleware(options, tracker, _ =>
            {
                nestedRan = true;
                return ValueTask.CompletedTask;
            });
            var childContext = await CreateContextAsync("tenant-a");
            childContext.ParentWorkflowInstanceId = outerContext.Id;
            await nested.InvokeAsync(childContext);
        });

        await middleware.InvokeAsync(outerContext).AsTask().WaitAsync(TimeSpan.FromSeconds(5));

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
        var outerContext = await CreateContextAsync("tenant-a");
        childContext.ParentWorkflowInstanceId = outerContext.Id;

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
        await middleware.InvokeAsync(outerContext).AsTask().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(new TenantExecutionCounts(0, 0), tracker.GetCounts("tenant-a"));
    }

    [Fact]
    public async Task Invoke_UnrelatedRunnerInsideOtherPipeline_KeepsOwnExecutionTimeout()
    {
        var options = new TenantExecutionLimitOptions
        {
            Tenants = { ["tenant-b"] = new TenantExecutionLimits { MaxExecutionTime = TimeSpan.FromMilliseconds(50) } }
        };
        var tracker = new InMemoryTenantExecutionTracker();
        var outerContext = await CreateContextAsync("tenant-a");
        var innerContext = await CreateContextAsync("tenant-b");

        var middleware = CreateMiddleware(options, tracker, async _ =>
        {
            // Simulate the runner acquiring admission for an unrelated tenant-b instance from inside
            // tenant-a's pipeline. Admission looks nested by instance id, but there is no parent chain,
            // so tenant-b must still get its own timeout instead of sharing tenant-a's unset budget.
            var monitor = Substitute.For<IOptionsMonitor<TenantExecutionLimitOptions>>();
            monitor.CurrentValue.Returns(options);
            var admission = new TenantExecutionAdmission(new TenantExecutionLimitResolver(monitor), tracker);
            using var runnerLease = admission.Acquire(innerContext);
            var inner = CreateMiddleware(options, tracker, async ctx =>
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
        TenantExecutionLimitOptions options, InMemoryTenantExecutionTracker tracker, WorkflowMiddlewareDelegate next)
    {
        var monitor = Substitute.For<IOptionsMonitor<TenantExecutionLimitOptions>>();
        monitor.CurrentValue.Returns(options);
        var resolver = new TenantExecutionLimitResolver(monitor);
        return new TenantExecutionLimitMiddleware(next, resolver, new TenantExecutionAdmission(resolver, tracker));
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

public class TenantExecutionAdmissionTests
{
    [Fact]
    public async Task Acquire_InlineChildOfAdmittedInstance_HoldsNoSecondSlot_UnrelatedWorkRejected()
    {
        var options = new TenantExecutionLimitOptions
        {
            Default = new TenantExecutionLimits { MaxConcurrentInstances = 1 }
        };
        var tracker = new InMemoryTenantExecutionTracker();
        var monitor = Substitute.For<IOptionsMonitor<TenantExecutionLimitOptions>>();
        monitor.CurrentValue.Returns(options);
        var admission = new TenantExecutionAdmission(new TenantExecutionLimitResolver(monitor), tracker);

        var parent = await CreateContextAsync("tenant-a");
        using var parentLease = admission.Acquire(parent);
        Assert.Equal(1, tracker.GetCounts("tenant-a").Running);

        // Inline child of the admitted instance: no second slot, no rejection against its own parent.
        var child = await CreateContextAsync("tenant-a");
        child.ParentWorkflowInstanceId = parent.Id;
        using var childLease = admission.Acquire(child);
        Assert.Equal(1, tracker.GetCounts("tenant-a").Running);

        // Unrelated work started from inside the parent (e.g. Task.Run) still needs its own slot.
        var unrelated = await CreateContextAsync("tenant-a");
        var fault = Assert.Throws<Elsa.Workflows.Exceptions.FaultException>(() => admission.Acquire(unrelated));
        Assert.Equal(RuntimeFaultCodes.TenantExecutionLimitExceeded, fault.Code);
    }

    private static async Task<WorkflowExecutionContext> CreateContextAsync(string tenantId)
    {
        var context = (await new ActivityTestFixture(new WriteLine("test")).BuildAsync()).WorkflowExecutionContext;
        context.TenantId = tenantId;
        return context;
    }
}

public class BulkDispatchChildInstanceIdTests
{
    [Fact]
    public void ComputeChildInstanceId_StableWithinGeneration_DiffersAcrossGenerationsAndItems()
    {
        // An operator retry schedules a fresh activity execution, but the generation has not advanced
        // (the first attempt faulted partway), so the same child IDs are derived and accepted children
        // are skipped instead of duplicated.
        var first = Elsa.Workflows.Runtime.Activities.BulkDispatchWorkflows.ComputeChildInstanceId("parent-1", "node-1", 0, 0);
        var retry = Elsa.Workflows.Runtime.Activities.BulkDispatchWorkflows.ComputeChildInstanceId("parent-1", "node-1", 0, 0);
        var nextItem = Elsa.Workflows.Runtime.Activities.BulkDispatchWorkflows.ComputeChildInstanceId("parent-1", "node-1", 0, 1);
        var nextLoopIteration = Elsa.Workflows.Runtime.Activities.BulkDispatchWorkflows.ComputeChildInstanceId("parent-1", "node-1", 1, 0);

        Assert.Equal(first, retry);
        Assert.NotEqual(first, nextItem);
        Assert.NotEqual(first, nextLoopIteration);

        // The waiting bookmark identity is stable for the same generation too, so a reused child
        // completes the retried activity execution instead of targeting the faulted one.
        var waiting = Elsa.Workflows.Runtime.Activities.BulkDispatchWorkflows.ComputeWaitingBookmarkId("parent-1", "node-1", 0);
        Assert.Equal(waiting, Elsa.Workflows.Runtime.Activities.BulkDispatchWorkflows.ComputeWaitingBookmarkId("parent-1", "node-1", 0));
        Assert.NotEqual(waiting, Elsa.Workflows.Runtime.Activities.BulkDispatchWorkflows.ComputeWaitingBookmarkId("parent-1", "node-1", 1));
    }
}

public class WorkflowResumerTenantLimitTests
{
    [Fact]
    public async Task Resume_FanOutLaterMatchRejected_DefersOnlyThatBookmark_EarlierMatchNotReplayed()
    {
        var tracker = new InMemoryTenantExecutionTracker();
        var bookmarkStore = Substitute.For<IBookmarkStore>();
        bookmarkStore.FindManyAsync(Arg.Any<Elsa.Workflows.Runtime.Filters.BookmarkFilter>(), Arg.Any<CancellationToken>())
            .Returns(new ValueTask<IEnumerable<Elsa.Workflows.Runtime.Entities.StoredBookmark>>(
            [
                new() { Id = "bookmark-1", WorkflowInstanceId = "instance-1", Hash = "hash" },
                new() { Id = "bookmark-2", WorkflowInstanceId = "instance-2", Hash = "hash" }
            ]));

        var client1 = Substitute.For<IWorkflowClient>();
        client1.RunInstanceAsync(Arg.Any<Elsa.Workflows.Runtime.Messages.RunWorkflowInstanceRequest>(), Arg.Any<CancellationToken>())
            .Returns(new Elsa.Workflows.Runtime.Messages.RunWorkflowInstanceResponse { WorkflowInstanceId = "instance-1", Status = WorkflowStatus.Running });
        var client2 = Substitute.For<IWorkflowClient>();
        client2.RunInstanceAsync(Arg.Any<Elsa.Workflows.Runtime.Messages.RunWorkflowInstanceRequest>(), Arg.Any<CancellationToken>())
            .Returns<Task<Elsa.Workflows.Runtime.Messages.RunWorkflowInstanceResponse>>(_ => throw new Elsa.Workflows.Exceptions.FaultException(
                RuntimeFaultCodes.TenantExecutionLimitExceeded, RuntimeFaultCategories.Dispatch, DefaultFaultTypes.System, "at limit"));

        var workflowRuntime = Substitute.For<IWorkflowRuntime>();
        workflowRuntime.CreateClientAsync("instance-1", Arg.Any<CancellationToken>()).Returns(new ValueTask<IWorkflowClient>(client1));
        workflowRuntime.CreateClientAsync("instance-2", Arg.Any<CancellationToken>()).Returns(new ValueTask<IWorkflowClient>(client2));

        // AcquireLockAsync is an extension method, so mock the lock it creates instead.
        var distributedLock = Substitute.For<Medallion.Threading.IDistributedLock>();
        distributedLock.AcquireAsync(Arg.Any<TimeSpan?>(), Arg.Any<CancellationToken>())
            .Returns(new ValueTask<Medallion.Threading.IDistributedSynchronizationHandle>(Substitute.For<Medallion.Threading.IDistributedSynchronizationHandle>()));
        var lockProvider = Substitute.For<Medallion.Threading.IDistributedLockProvider>();
        lockProvider.CreateLock(Arg.Any<string>()).Returns(distributedLock);

        var tenantAccessor = Substitute.For<ITenantAccessor>();
        tenantAccessor.TenantId.Returns("tenant-a");

        var bookmarkQueue = Substitute.For<IBookmarkQueue>();
        NewBookmarkQueueItem? enqueuedItem = null;
        await bookmarkQueue.EnqueueAsync(Arg.Do<NewBookmarkQueueItem>(item => enqueuedItem = item), Arg.Any<CancellationToken>());
        var services = new ServiceCollection();
        await using var provider = services.BuildServiceProvider();

        var resumer = new WorkflowResumer(
            workflowRuntime,
            bookmarkStore,
            Substitute.For<IStimulusHasher>(),
            lockProvider,
            Microsoft.Extensions.Options.Options.Create(new Elsa.Common.DistributedHosting.DistributedLockingOptions()),
            NullLogger<WorkflowResumer>.Instance,
            tenantAccessor,
            tracker,
            provider.GetRequiredService<IServiceScopeFactory>(),
            new ImmediateTimeProvider(),
            bookmarkQueue);

        var responses = (await resumer.ResumeAsync(new Elsa.Workflows.Runtime.Filters.BookmarkFilter { Hash = "hash" })).ToList();

        // Both matches are accounted for: the first resumed, the second persisted as an exact-bookmark
        // queue item before success is reported, instead of replaying the whole stimulus or being lost
        // with an in-memory deferred task if the process stops.
        Assert.Equal(2, responses.Count);
        Assert.False(responses[0].DeferredByTenantLimit);
        Assert.True(responses[1].DeferredByTenantLimit);
        Assert.NotNull(enqueuedItem);
        Assert.Equal("instance-2", enqueuedItem.WorkflowInstanceId);
        Assert.Equal("bookmark-2", enqueuedItem.BookmarkId);
        Assert.Equal("bookmark-2", enqueuedItem.Options!.Properties![WorkflowResumer.TenantLimitDeferredBookmarkProperty]);
        await client1.Received(1).RunInstanceAsync(Arg.Any<Elsa.Workflows.Runtime.Messages.RunWorkflowInstanceRequest>(), Arg.Any<CancellationToken>());

        // Processing that exact queued item while still at the limit rethrows, so the queue processor
        // retains the same durable item rather than enqueueing a replacement on every pass.
        var fault = await Assert.ThrowsAsync<Elsa.Workflows.Exceptions.FaultException>(() =>
            resumer.ResumeAsync(
                new Elsa.Workflows.Runtime.Filters.BookmarkFilter { BookmarkId = "bookmark-2" },
                enqueuedItem.Options));
        Assert.Equal(RuntimeFaultCodes.TenantExecutionLimitExceeded, fault.Code);
        await bookmarkQueue.Received(1).EnqueueAsync(Arg.Any<NewBookmarkQueueItem>(), Arg.Any<CancellationToken>());
    }

    private sealed class ImmediateTimeProvider : TimeProvider
    {
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            callback(state);
            return Substitute.For<ITimer>();
        }
    }
}

public class PublicConstructorCompatibilityTests
{
    [Fact]
    public void OriginalSixArgumentConstructors_ArePreserved()
    {
        Assert.NotNull(typeof(StimulusSender).GetConstructor(
        [
            typeof(IStimulusHasher), typeof(ITriggerBoundWorkflowService), typeof(IWorkflowResumer),
            typeof(IBookmarkQueue), typeof(ITriggerInvoker), typeof(Microsoft.Extensions.Logging.ILogger<StimulusSender>)
        ]));
        Assert.NotNull(typeof(WorkflowResumer).GetConstructor(
        [
            typeof(IWorkflowRuntime), typeof(IBookmarkStore), typeof(IStimulusHasher),
            typeof(Medallion.Threading.IDistributedLockProvider),
            typeof(Microsoft.Extensions.Options.IOptions<Elsa.Common.DistributedHosting.DistributedLockingOptions>),
            typeof(Microsoft.Extensions.Logging.ILogger<WorkflowResumer>)
        ]));
    }
}

public class BookmarkQueueProcessorTenantLimitTests
{
    [Fact]
    public async Task Process_TenantLimitFault_RetainsItemWithoutConsumingDeliveryAttempt()
    {
        var item = new Elsa.Workflows.Runtime.Entities.BookmarkQueueItem
        {
            Id = "item-1",
            WorkflowInstanceId = "instance-1",
            StimulusHash = "hash",
            DeliveryAttempts = 2
        };
        var store = Substitute.For<IBookmarkQueueStore>();
        store.FindManyAsync(
                Arg.Any<Elsa.Workflows.Runtime.Filters.BookmarkQueueFilter>(),
                Arg.Any<Elsa.Workflows.Runtime.OrderDefinitions.BookmarkQueueItemOrder<DateTimeOffset>>(),
                Arg.Any<Elsa.Common.Models.PageArgs>(),
                Arg.Any<CancellationToken>())
            .Returns([item]);

        var workflowResumer = Substitute.For<IWorkflowResumer>();
        workflowResumer.ResumeAsync(
                Arg.Any<Elsa.Workflows.Runtime.Filters.BookmarkFilter>(),
                Arg.Any<ResumeBookmarkOptions>(),
                Arg.Any<CancellationToken>())
            .Returns<Task<IEnumerable<Elsa.Workflows.Runtime.Messages.RunWorkflowInstanceResponse>>>(_ =>
                throw new Elsa.Workflows.Exceptions.FaultException(
                    RuntimeFaultCodes.TenantExecutionLimitExceeded, RuntimeFaultCategories.Dispatch, DefaultFaultTypes.System, "at limit"));

        var now = DateTimeOffset.UtcNow;
        var clock = Substitute.For<Elsa.Common.ISystemClock>();
        clock.UtcNow.Returns(now);
        var processor = new BookmarkQueueProcessor(
            store,
            Substitute.For<IBookmarkQueueDeadLetterManager>(),
            workflowResumer,
            clock,
            Microsoft.Extensions.Options.Options.Create(new Elsa.Workflows.Runtime.Options.BookmarkQueuePurgeOptions { MaxDeliveryAttempts = 3 }),
            NullLogger<BookmarkQueueProcessor>.Instance);

        await processor.ProcessAsync();

        // Congestion is not a failed delivery: the item stays queued with its attempts untouched and
        // is not dead-lettered. CreatedAt is refreshed so the purge TTL cannot expire it while held.
        Assert.Equal(2, item.DeliveryAttempts);
        Assert.Equal(now, item.CreatedAt);
        await store.Received(1).SaveAsync(item, Arg.Any<CancellationToken>());
        await store.DidNotReceiveWithAnyArgs().DeleteAsync(default(Elsa.Workflows.Runtime.Filters.BookmarkQueueFilter)!, default);
    }
}
