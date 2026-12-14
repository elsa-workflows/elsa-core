using System.Collections.Concurrent;
using Elsa.Common;
using Elsa.Common.DistributedHosting;
using Elsa.ServiceBus.Rebus.Handlers;
using Elsa.ServiceBus.Rebus.Messages;
using Elsa.ServiceBus.Rebus.Options;
using Elsa.ServiceBus.Rebus.Services;
using Elsa.ServiceBus.Rebus.ShellFeatures;
using Elsa.ServiceBus.Rebus.ShellFeatures.IngressSources;
using Elsa.ServiceBus.Rebus.UnitTests.ShellFeatures;
using Elsa.Workflows;
using Elsa.Workflows.Management;
using Elsa.Workflows.Management.Entities;
using Elsa.Workflows.Management.Filters;
using Elsa.Workflows.Runtime;
using Elsa.Workflows.Runtime.Requests;
using Elsa.Workflows.Runtime.Services;
using Medallion.Threading;
using Medallion.Threading.FileSystem;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using Rebus.Transport.InMem;

namespace Elsa.ServiceBus.Rebus.UnitTests.Broadcast;

public class RebusWorkflowCancellationTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);
    private static readonly IDistributedLockProvider SharedLocks = NewLockProvider(Directory.CreateTempSubdirectory("rebus-cancel-locks-"));
    private static readonly DateTimeOffset CancellingAt = new(2026, 1, 1, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Dispatch_IsHandledByExactlyOneInstance_AndNothingGoesToTheErrorQueue()
    {
        var network = new InMemNetwork();
        using var cluster = new Cluster();
        await using var first = await BroadcastInstance.StartAsync(network, configureServices: cluster.Configure);
        await using var second = await BroadcastInstance.StartAsync(network, configureServices: cluster.Configure);

        await Dispatch(first, "instance-1");
        await Dispatch(second, "instance-2");

        await cluster.Signal("instance-1").Task.WaitAsync(Timeout);
        await cluster.Signal("instance-2").Task.WaitAsync(Timeout);
        var options = first.Provider.GetRequiredService<IOptions<RebusOptions>>().Value;
        Assert.Equal(1, cluster.Attempts("instance-1"));
        Assert.Equal(1, cluster.Attempts("instance-2"));
        Assert.Equal(0, network.Count(options.ResolveQueueName(options.ErrorQueueName, "shell-a")));
        Assert.Equal(0, network.Count(options.ResolveQueueName(options.InputQueueName, "shell-a")));
    }

    [Fact]
    public async Task Dispatch_UsesTheWorkQueue_SoItIsHandledWhileTheSendingInstanceIsPaused()
    {
        var network = new InMemNetwork();
        using var cluster = new Cluster();
        await using var sender = await BroadcastInstance.StartAsync(network, configureServices: cluster.Configure);
        await using var other = await BroadcastInstance.StartAsync(network, configureServices: cluster.Configure);
        await sender.Provider.GetRequiredService<RebusWorkBusIngressSource>().PauseAsync(CancellationToken.None);

        await Dispatch(sender, "instance-1");

        await cluster.Signal("instance-1").Task.WaitAsync(Timeout);
        Assert.Equal(1, cluster.Attempts("instance-1"));
    }

    [Fact]
    public async Task Handle_WhenTwoInstancesHandleTheSameRequest_TheWorkflowEndsCancelledOnceAndNeitherThrows()
    {
        using var cluster = new Cluster();
        var first = CreateHandler(cluster.Runtime);
        var second = CreateHandler(cluster.Runtime);
        var request = new DispatchCancelWorkflowRequest { WorkflowInstanceId = "instance-1" };

        var firstException = await Record.ExceptionAsync(() => first.Handle(request));
        var secondException = await Record.ExceptionAsync(() => second.Handle(request));

        Assert.Null(firstException);
        Assert.Null(secondException);
        Assert.Equal(2, cluster.Attempts("instance-1"));
        Assert.Equal(1, cluster.Cancellations("instance-1"));
    }

    [Fact]
    public async Task Cancel_WhileAnotherInstanceRunsTheWorkflow_StopsThatRun_AndTheWorkflowStaysCancelledAfterItCommits()
    {
        var network = new InMemNetwork();
        using var cluster = new Cluster();
        var hostCycles = NewExecutionCycleRegistry();
        await using var host = await BroadcastInstance.StartAsync(network, configureServices: services => cluster.Configure(services, hostCycles));
        await using var receiver = await BroadcastInstance.StartAsync(network, configureServices: cluster.Configure);

        // The host takes no work, so the receiver handles the cancel while the host runs the workflow. Like the distributed
        // runtime, the host holds the workflow instance lock for the whole run, through its final commit.
        await host.Provider.GetRequiredService<RebusWorkBusIngressSource>().PauseAsync(CancellationToken.None);
        var run = new RunningWorkflow(cluster, "instance-1");
        await using var runLock = await cluster.Locks.AcquireLockAsync(RunLockKey("instance-1"), Timeout);
        using var cycle = hostCycles.BeginCycle("instance-1", null, CancellationToken.None, run.Cancel);

        await Dispatch(host, "instance-1");

        await run.Cancelled.Task.WaitAsync(Timeout);
        await run.CommitAsync();
        await runLock.DisposeAsync();
        await cluster.Signal("instance-1").Task.WaitAsync(Timeout);

        var options = host.Provider.GetRequiredService<IOptions<RebusOptions>>().Value;
        Assert.True(cycle.CancellationToken.IsCancellationRequested);
        Assert.Equal(WorkflowSubStatus.Cancelled, cluster.PersistedSubStatus("instance-1"));
        Assert.Equal(1, cluster.Attempts("instance-1"));
        Assert.Equal(0, network.Count(options.ResolveQueueName(options.ErrorQueueName, "shell-a")));
        Assert.Equal(0, network.Count(options.ResolveQueueName(options.InputQueueName, "shell-a")));
    }

    [Fact]
    public async Task Handle_WhenTheRunSignalIsDropped_WaitsForTheRunToCommit_AndTheWorkflowStillEndsCancelled()
    {
        using var cluster = new Cluster();
        var handler = CreateHandler(cluster.Runtime, locks: cluster.Locks);
        var run = new RunningWorkflow(cluster, "instance-1");

        // The run holds the workflow instance lock until after its last commit. The broadcast bus of the handler is not
        // started, so the run never hears about the cancellation.
        var runLock = await cluster.Locks.AcquireLockAsync(RunLockKey("instance-1"), Timeout);
        var handled = handler.Handle(new DispatchCancelWorkflowRequest { WorkflowInstanceId = "instance-1" });

        await Task.Delay(TimeSpan.FromMilliseconds(250));
        Assert.False(handled.IsCompleted);
        Assert.Equal(0, cluster.Attempts("instance-1"));

        await run.CommitAsync();
        await runLock.DisposeAsync();
        await handled.WaitAsync(Timeout);

        Assert.Equal(1, cluster.Attempts("instance-1"));
        Assert.Equal(new[] { WorkflowSubStatus.Executing, WorkflowSubStatus.Cancelled }, cluster.History("instance-1"));
    }

    [Fact]
    public async Task RunSignal_CancelsOnlyTheRunOfThatWorkflowInstance()
    {
        var cycles = NewExecutionCycleRegistry();
        using var target = cycles.BeginCycle("instance-1", null, CancellationToken.None);
        using var other = cycles.BeginCycle("instance-2", null, CancellationToken.None);
        var handler = new CancelRunningWorkflowHandler(cycles, NullLogger<CancelRunningWorkflowHandler>.Instance);

        await handler.Handle(new CancelRunningWorkflowMessage("instance-1"));

        Assert.True(target.CancellationToken.IsCancellationRequested);
        Assert.False(other.CancellationToken.IsCancellationRequested);
    }

    [Fact]
    public async Task RunSignal_WhenTheWorkflowInstanceIsNotRunningHere_DoesNothingAndDoesNotThrow()
    {
        var cycles = NewExecutionCycleRegistry();
        using var other = cycles.BeginCycle("instance-2", null, CancellationToken.None);
        var handler = new CancelRunningWorkflowHandler(cycles, NullLogger<CancelRunningWorkflowHandler>.Instance);

        var exception = await Record.ExceptionAsync(() => handler.Handle(new CancelRunningWorkflowMessage("instance-1")));

        Assert.Null(exception);
        Assert.False(other.CancellationToken.IsCancellationRequested);
    }

    private static string RunLockKey(string workflowInstanceId) => WorkflowInstanceLock.GetKey(workflowInstanceId);

    private static async Task Dispatch(BroadcastInstance instance, string workflowInstanceId)
    {
        await using var scope = instance.Provider.CreateAsyncScope();
        var dispatcher = scope.ServiceProvider.GetRequiredService<IWorkflowCancellationDispatcher>();
        Assert.IsType<RebusWorkflowCancellationDispatcher>(dispatcher);
        await dispatcher.DispatchAsync(new DispatchCancelWorkflowRequest { WorkflowInstanceId = workflowInstanceId });
    }

    [Fact]
    public async Task Handle_CancelsTheWorkflowInstanceThroughTheClient()
    {
        var probe = new RuntimeProbe();
        var handler = CreateHandler(probe.Runtime);

        await handler.Handle(new DispatchCancelWorkflowRequest { WorkflowInstanceId = "instance-1" });

        Assert.Equal("instance-1", await probe.Cancelled.Task.WaitAsync(Timeout));
    }

    [Fact]
    public async Task Handle_WhenCancellingFails_RestoresTheMarkAndRethrows()
    {
        var probe = new RuntimeProbe(failure: new InvalidOperationException("cancel failed"));
        var store = Substitute.For<IWorkflowInstanceStore>();
        var handler = CreateHandler(probe.Runtime, store);
        var request = new DispatchCancelWorkflowRequest
        {
            WorkflowInstanceId = "instance-1",
            PreviousSubStatus = WorkflowSubStatus.Suspended,
            CancellingAt = CancellingAt
        };

        var exception = await Record.ExceptionAsync(() => handler.Handle(request));

        Assert.Equal("cancel failed", exception?.Message);
        await store.Received(1).TryTransitionSubStatusAsync(
            "instance-1",
            WorkflowSubStatus.Cancelling,
            CancellingAt,
            WorkflowSubStatus.Suspended,
            Arg.Any<DateTimeOffset>(),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Handle_WhenCancellingFailsAndTheRestoreFails_RethrowsTheCancellationFailure()
    {
        var probe = new RuntimeProbe(failure: new InvalidOperationException("cancel failed"));
        var store = Substitute.For<IWorkflowInstanceStore>();
        store.TryTransitionSubStatusAsync(default!, default, default, default, default, default)
            .ReturnsForAnyArgs<bool>(_ => throw new InvalidOperationException("restore failed"));
        var handler = CreateHandler(probe.Runtime, store);
        var request = new DispatchCancelWorkflowRequest
        {
            WorkflowInstanceId = "instance-1",
            PreviousSubStatus = WorkflowSubStatus.Suspended,
            CancellingAt = CancellingAt
        };

        var exception = await Record.ExceptionAsync(() => handler.Handle(request));

        Assert.Equal("cancel failed", exception?.Message);
    }

    [Fact]
    public async Task Handle_WhenTheWorkflowInstanceIsAlreadyFinished_SkipsTheLockAndTheCancel()
    {
        var probe = new RuntimeProbe();
        var store = Substitute.For<IWorkflowInstanceStore>();
        store.FindAsync(Arg.Any<WorkflowInstanceFilter>(), Arg.Any<CancellationToken>())
            .Returns(new ValueTask<WorkflowInstance?>(new WorkflowInstance
            {
                Id = "instance-1",
                Status = WorkflowStatus.Finished,
                SubStatus = WorkflowSubStatus.Cancelled
            }));
        var locks = Substitute.For<IDistributedLockProvider>();
        var handler = CreateHandler(probe.Runtime, store, locks);

        await handler.Handle(new DispatchCancelWorkflowRequest { WorkflowInstanceId = "instance-1" });

        locks.DidNotReceiveWithAnyArgs().CreateLock(default!);
        await probe.Runtime.DidNotReceive().CreateClientAsync(Arg.Any<string?>(), Arg.Any<CancellationToken>());
        Assert.False(probe.Cancelled.Task.IsCompleted);
    }

    [Fact]
    public async Task Handle_WhenCancellingFailsWithoutAMark_LeavesTheStoreAlone()
    {
        var probe = new RuntimeProbe(failure: new InvalidOperationException("cancel failed"));
        var store = Substitute.For<IWorkflowInstanceStore>();
        var handler = CreateHandler(probe.Runtime, store);

        var exception = await Record.ExceptionAsync(() => handler.Handle(new DispatchCancelWorkflowRequest { WorkflowInstanceId = "instance-1" }));

        Assert.Equal("cancel failed", exception?.Message);
        await store.DidNotReceiveWithAnyArgs().TryTransitionSubStatusAsync(default!, default, default, default, default, default);
    }

    private static CancelWorkflowHandler CreateHandler(IWorkflowRuntime runtime, IWorkflowInstanceStore? store = null, IDistributedLockProvider? locks = null)
    {
        var clock = Substitute.For<ISystemClock>();
        clock.UtcNow.Returns(CancellingAt.AddSeconds(5));
        // The broadcast bus is not started, so the run signal cannot be published and the handler goes on without it.
        return new CancelWorkflowHandler(runtime, store ?? Substitute.For<IWorkflowInstanceStore>(), clock, TestBroadcast.Create(), locks ?? SharedLocks, Microsoft.Extensions.Options.Options.Create(new DistributedLockingOptions()), NullLogger<CancelWorkflowHandler>.Instance);
    }

    private static IDistributedLockProvider NewLockProvider(DirectoryInfo directory) => new FileDistributedSynchronizationProvider(directory);

    private static ExecutionCycleRegistry NewExecutionCycleRegistry() =>
        new(Substitute.For<IIngressSourceRegistry>(), Substitute.For<ISystemClock>(), null);

    /// <summary>
    /// A workflow run held in memory by one instance. Cancelling it cancels its execution context, like the execution-cycle
    /// handle does in the runtime, so its next commit records the workflow instance as cancelled.
    /// </summary>
    private sealed class RunningWorkflow(Cluster cluster, string workflowInstanceId)
    {
        private volatile bool _cancelled;

        public TaskCompletionSource Cancelled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Cancel()
        {
            _cancelled = true;
            Cancelled.TrySetResult();
        }

        public Task CommitAsync()
        {
            cluster.Persist(workflowInstanceId, _cancelled ? WorkflowSubStatus.Cancelled : WorkflowSubStatus.Executing);
            return Task.CompletedTask;
        }
    }

    /// <summary>A workflow runtime whose client records the cancellation, or fails it.</summary>
    private sealed class RuntimeProbe
    {
        public RuntimeProbe(Exception? failure = null)
        {
            var client = Substitute.For<IWorkflowClient>();
            client.CancelAsync(Arg.Any<CancellationToken>()).Returns(_ => failure is null ? Task.CompletedTask : Task.FromException(failure));

            Runtime = Substitute.For<IWorkflowRuntime>();
            Runtime.CreateClientAsync(Arg.Any<string?>(), Arg.Any<CancellationToken>()).Returns(call =>
            {
                if (failure is null)
                    Cancelled.TrySetResult(call.Arg<string?>()!);
                return new ValueTask<IWorkflowClient>(client);
            });
        }

        public IWorkflowRuntime Runtime { get; }
        public TaskCompletionSource<string> Cancelled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    /// <summary>
    /// The workflow runtime of a cluster of instances: one shared set of workflow instances, where cancelling a workflow instance
    /// that is already cancelled does nothing, like cancelling a finished one.
    /// </summary>
    private sealed class Cluster : IDisposable
    {
        private readonly DirectoryInfo _lockDirectory = Directory.CreateTempSubdirectory("rebus-cancel-locks-");
        private readonly ConcurrentDictionary<string, int> _attempts = new();
        private readonly ConcurrentDictionary<string, bool> _cancelled = new();
        private readonly ConcurrentDictionary<string, TaskCompletionSource> _signals = new();
        private readonly ConcurrentQueue<(string Id, WorkflowSubStatus SubStatus)> _persisted = new();

        public Cluster()
        {
            Locks = NewLockProvider(_lockDirectory);
            Runtime = Substitute.For<IWorkflowRuntime>();
            Runtime.CreateClientAsync(Arg.Any<string?>(), Arg.Any<CancellationToken>()).Returns(call =>
            {
                var id = call.Arg<string?>()!;
                var client = Substitute.For<IWorkflowClient>();
                client.CancelAsync(Arg.Any<CancellationToken>()).Returns(_ =>
                {
                    _attempts.AddOrUpdate(id, 1, (key, count) => count + 1);
                    if (_cancelled.TryAdd(id, true))
                    {
                        Persist(id, WorkflowSubStatus.Cancelled);
                        Signal(id).TrySetResult();
                    }
                    return Task.CompletedTask;
                });
                return new ValueTask<IWorkflowClient>(client);
            });
        }

        public IWorkflowRuntime Runtime { get; }

        public int Attempts(string id) => _attempts.GetValueOrDefault(id);

        public int Cancellations(string id) => _cancelled.ContainsKey(id) ? 1 : 0;

        /// <summary>The lock provider that every instance of the cluster shares, like instances that share a lock backend.</summary>
        public IDistributedLockProvider Locks { get; private set; } = null!;

        /// <summary>The sub-statuses persisted for a workflow instance, in the order they were written.</summary>
        public IReadOnlyList<WorkflowSubStatus> History(string id) => _persisted.Where(x => x.Id == id).Select(x => x.SubStatus).ToList();

        public WorkflowSubStatus? PersistedSubStatus(string id) => History(id) is { Count: > 0 } history ? history[^1] : null;

        public void Persist(string id, WorkflowSubStatus subStatus) => _persisted.Enqueue((id, subStatus));

        public void Dispose()
        {
            try { _lockDirectory.Delete(true); }
            catch (IOException) { }
        }

        public TaskCompletionSource Signal(string id) => _signals.GetOrAdd(id, key => new(TaskCreationOptions.RunContinuationsAsynchronously));

        public void Configure(IServiceCollection services) => Configure(services, NewExecutionCycleRegistry());

        public void Configure(IServiceCollection services, IExecutionCycleRegistry executionCycles)
        {
            services.AddSingleton(executionCycles);
            services.AddSingleton(Locks);
            services.Configure<DistributedLockingOptions>(_ => { });
            services.AddSingleton(Runtime);
            services.AddSingleton(Substitute.For<IWorkflowInstanceStore>());
            services.AddSingleton(Substitute.For<ISystemClock>());
            new RebusWorkflowCancellationFeature().ConfigureServices(services);
        }
    }
}
