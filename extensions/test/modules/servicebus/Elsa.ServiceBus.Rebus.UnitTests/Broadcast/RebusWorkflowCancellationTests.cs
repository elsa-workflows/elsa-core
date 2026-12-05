using System.Collections.Concurrent;
using Elsa.Common;
using Elsa.ServiceBus.Rebus.Handlers;
using Elsa.ServiceBus.Rebus.Options;
using Elsa.ServiceBus.Rebus.Services;
using Elsa.ServiceBus.Rebus.ShellFeatures;
using Elsa.ServiceBus.Rebus.ShellFeatures.IngressSources;
using Elsa.Workflows;
using Elsa.Workflows.Management;
using Elsa.Workflows.Runtime;
using Elsa.Workflows.Runtime.Requests;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using Rebus.Transport.InMem;

namespace Elsa.ServiceBus.Rebus.UnitTests.Broadcast;

public class RebusWorkflowCancellationTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);
    private static readonly DateTimeOffset CancellingAt = new(2026, 1, 1, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Dispatch_IsHandledByExactlyOneInstance_AndNothingGoesToTheErrorQueue()
    {
        var network = new InMemNetwork();
        var cluster = new Cluster();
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
        var cluster = new Cluster();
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
        var cluster = new Cluster();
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
    public async Task Handle_WhenCancellingFailsWithoutAMark_LeavesTheStoreAlone()
    {
        var probe = new RuntimeProbe(failure: new InvalidOperationException("cancel failed"));
        var store = Substitute.For<IWorkflowInstanceStore>();
        var handler = CreateHandler(probe.Runtime, store);

        var exception = await Record.ExceptionAsync(() => handler.Handle(new DispatchCancelWorkflowRequest { WorkflowInstanceId = "instance-1" }));

        Assert.Equal("cancel failed", exception?.Message);
        await store.DidNotReceiveWithAnyArgs().TryTransitionSubStatusAsync(default!, default, default, default, default, default);
    }

    private static CancelWorkflowHandler CreateHandler(IWorkflowRuntime runtime, IWorkflowInstanceStore? store = null)
    {
        var clock = Substitute.For<ISystemClock>();
        clock.UtcNow.Returns(CancellingAt.AddSeconds(5));
        return new CancelWorkflowHandler(runtime, store ?? Substitute.For<IWorkflowInstanceStore>(), clock, NullLogger<CancelWorkflowHandler>.Instance);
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
    private sealed class Cluster
    {
        private readonly ConcurrentDictionary<string, int> _attempts = new();
        private readonly ConcurrentDictionary<string, bool> _cancelled = new();
        private readonly ConcurrentDictionary<string, TaskCompletionSource> _signals = new();

        public Cluster()
        {
            Runtime = Substitute.For<IWorkflowRuntime>();
            Runtime.CreateClientAsync(Arg.Any<string?>(), Arg.Any<CancellationToken>()).Returns(call =>
            {
                var id = call.Arg<string?>()!;
                var client = Substitute.For<IWorkflowClient>();
                client.CancelAsync(Arg.Any<CancellationToken>()).Returns(_ =>
                {
                    _attempts.AddOrUpdate(id, 1, (key, count) => count + 1);
                    if (_cancelled.TryAdd(id, true))
                        Signal(id).TrySetResult();
                    return Task.CompletedTask;
                });
                return new ValueTask<IWorkflowClient>(client);
            });
        }

        public IWorkflowRuntime Runtime { get; }

        public int Attempts(string id) => _attempts.GetValueOrDefault(id);

        public int Cancellations(string id) => _cancelled.ContainsKey(id) ? 1 : 0;

        public TaskCompletionSource Signal(string id) => _signals.GetOrAdd(id, key => new(TaskCreationOptions.RunContinuationsAsynchronously));

        public void Configure(IServiceCollection services)
        {
            services.AddSingleton(Runtime);
            services.AddSingleton(Substitute.For<IWorkflowInstanceStore>());
            services.AddSingleton(Substitute.For<ISystemClock>());
            new RebusWorkflowCancellationFeature().ConfigureServices(services);
        }
    }
}
