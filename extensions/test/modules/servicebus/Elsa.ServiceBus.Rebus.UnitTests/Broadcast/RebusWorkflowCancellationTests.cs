using Elsa.Common;
using Elsa.ServiceBus.Rebus.Handlers;
using Elsa.ServiceBus.Rebus.Services;
using Elsa.ServiceBus.Rebus.ShellFeatures;
using Elsa.Workflows;
using Elsa.Workflows.Management;
using Elsa.Workflows.Runtime;
using Elsa.Workflows.Runtime.Requests;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Rebus.Transport.InMem;

namespace Elsa.ServiceBus.Rebus.UnitTests.Broadcast;

public class RebusWorkflowCancellationTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);
    private static readonly DateTimeOffset CancellingAt = new(2026, 1, 1, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Dispatch_ReachesEveryInstanceOfTheShell()
    {
        var network = new InMemNetwork();
        var firstProbe = new RuntimeProbe();
        var secondProbe = new RuntimeProbe();
        await using var first = await BroadcastInstance.StartAsync(network, configureServices: firstProbe.Configure);
        await using var second = await BroadcastInstance.StartAsync(network, configureServices: secondProbe.Configure);

        await using var scope = first.Provider.CreateAsyncScope();
        var dispatcher = scope.ServiceProvider.GetRequiredService<IWorkflowCancellationDispatcher>();
        await dispatcher.DispatchAsync(new DispatchCancelWorkflowRequest { WorkflowInstanceId = "instance-1" });

        Assert.IsType<RebusWorkflowCancellationDispatcher>(dispatcher);
        Assert.Equal("instance-1", await firstProbe.Cancelled.Task.WaitAsync(Timeout));
        Assert.Equal("instance-1", await secondProbe.Cancelled.Task.WaitAsync(Timeout));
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

        public void Configure(IServiceCollection services)
        {
            services.AddSingleton(Runtime);
            services.AddSingleton(Substitute.For<IWorkflowInstanceStore>());
            services.AddSingleton(Substitute.For<ISystemClock>());
            new RebusWorkflowCancellationFeature().ConfigureServices(services);
        }
    }
}
