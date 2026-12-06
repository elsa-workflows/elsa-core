using System.Collections.Concurrent;
using Elsa.Alterations.Core.Contracts;
using Elsa.Alterations.Core.Entities;
using Elsa.Alterations.Rebus.Handlers;
using Elsa.Alterations.Rebus.Messages;
using Elsa.Alterations.Rebus.Services;
using Elsa.Alterations.Rebus.ShellFeatures;
using Elsa.ServiceBus.Rebus.Options;
using Elsa.ServiceBus.Rebus.ShellFeatures.IngressSources;
using Elsa.ServiceBus.Rebus.UnitTests.Broadcast;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using NSubstitute;
using Rebus.Bus;
using Rebus.Transport.InMem;

namespace Elsa.ServiceBus.Rebus.UnitTests.Alterations;

/// <summary>
/// Mirrors the MassTransit alteration job dispatcher and consumer: a job is sent to one shared queue and run by one consumer.
/// Two instances of a shell share an in-memory network, like two hosts that share a broker. The in-memory transport serializes
/// every message with the real Rebus serializer.
/// </summary>
public class RebusAlterationJobTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task Feature_ReplacesTheAlterationsDefaultDispatcher()
    {
        var cluster = new AlterationCluster();
        await using var instance = await BroadcastInstance.StartAsync(new InMemNetwork(), configureServices: cluster.Configure);
        await using var scope = instance.Provider.CreateAsyncScope();

        Assert.IsType<RebusAlterationJobDispatcher>(scope.ServiceProvider.GetRequiredService<IAlterationJobDispatcher>());
    }

    [Fact]
    public async Task DispatchedJob_ReachesTheWorkBusHandler_NotTheDefaultInProcessDispatcher()
    {
        var cluster = new AlterationCluster();
        await using var instance = await BroadcastInstance.StartAsync(new InMemNetwork(), configureServices: cluster.Configure);

        await Dispatch(instance, "job-1");

        await cluster.Ran("job-1").Task.WaitAsync(Timeout);
        Assert.Equal(1, cluster.Runs("job-1"));
        Assert.Equal(0, cluster.InProcess.Calls);
    }

    [Fact]
    public async Task DispatchedJob_IsRunByExactlyOneInstance_AndNothingGoesToTheErrorQueue()
    {
        var network = new InMemNetwork();
        var cluster = new AlterationCluster();
        await using var first = await BroadcastInstance.StartAsync(network, configureServices: cluster.Configure);
        await using var second = await BroadcastInstance.StartAsync(network, configureServices: cluster.Configure);

        await Dispatch(first, "job-1");
        await Dispatch(second, "job-2");

        await cluster.Ran("job-1").Task.WaitAsync(Timeout);
        await cluster.Ran("job-2").Task.WaitAsync(Timeout);
        Assert.Equal(1, cluster.Runs("job-1"));
        Assert.Equal(1, cluster.Runs("job-2"));
        var options = first.Provider.GetRequiredService<IOptions<RebusOptions>>().Value;
        Assert.Equal(0, network.Count(options.ResolveQueueName(options.ErrorQueueName, "shell-a")));
        Assert.Equal(0, network.Count(options.ResolveQueueName(options.InputQueueName, "shell-a")));
    }

    [Fact]
    public async Task DispatchedJob_IsRunByAnotherInstance_WhileTheSendingInstanceIsPaused()
    {
        var network = new InMemNetwork();
        var cluster = new AlterationCluster();
        await using var sender = await BroadcastInstance.StartAsync(network, configureServices: cluster.Configure);
        await using var other = await BroadcastInstance.StartAsync(network, configureServices: cluster.Configure);
        await sender.Provider.GetRequiredService<RebusWorkBusIngressSource>().PauseAsync(CancellationToken.None);

        await Dispatch(sender, "job-1");

        await cluster.Ran("job-1").Task.WaitAsync(Timeout);
        Assert.Equal(1, cluster.Runs("job-1"));
    }

    [Fact]
    public async Task DispatchedJob_ArrivesWithItsIdUnchanged_ThroughTheRealSerializer()
    {
        const string jobId = "job/ü \"quoted\" \\ 1";
        var cluster = new AlterationCluster();
        await using var instance = await BroadcastInstance.StartAsync(new InMemNetwork(), configureServices: cluster.Configure);

        await Dispatch(instance, jobId);

        await cluster.Ran(jobId).Task.WaitAsync(Timeout);
        Assert.Equal(1, cluster.Runs(jobId));
    }

    [Fact]
    public async Task Dispatching_SendsTheJobMessageToTheWorkQueue()
    {
        var bus = Substitute.For<IBus>();

        await new RebusAlterationJobDispatcher(bus).DispatchAsync("job-1");

        await bus.Received(1).SendLocal(Arg.Is<RunAlterationJobMessage>(m => m.JobId == "job-1"), Arg.Any<IDictionary<string, string>>());
    }

    [Fact]
    public async Task Handling_RunsTheJob()
    {
        var runner = Substitute.For<IAlterationJobRunner>();

        await new RunAlterationJobHandler(runner).Handle(new RunAlterationJobMessage("job-1"));

        await runner.Received(1).RunAsync("job-1", Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Handling_AFailedRun_IsRethrown_SoRebusRetriesIt()
    {
        var runner = Substitute.For<IAlterationJobRunner>();
        runner.RunAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(Task.FromException<AlterationJob>(new InvalidOperationException("run failed")));

        var exception = await Record.ExceptionAsync(() => new RunAlterationJobHandler(runner).Handle(new RunAlterationJobMessage("job-1")));

        Assert.IsType<InvalidOperationException>(exception);
    }

    private static async Task Dispatch(BroadcastInstance instance, string jobId)
    {
        await using var scope = instance.Provider.CreateAsyncScope();
        var dispatcher = scope.ServiceProvider.GetRequiredService<IAlterationJobDispatcher>();
        await dispatcher.DispatchAsync(jobId);
    }

    private sealed class AlterationCluster
    {
        private readonly ConcurrentDictionary<string, int> _runs = new();
        private readonly ConcurrentDictionary<string, TaskCompletionSource> _ran = new();
        private readonly IAlterationJobRunner _runner = Substitute.For<IAlterationJobRunner>();

        public AlterationCluster()
        {
            _runner.RunAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(call =>
            {
                var jobId = call.Arg<string>();
                _runs.AddOrUpdate(jobId, 1, (_, count) => count + 1);
                Ran(jobId).TrySetResult();
                return Task.FromResult(new AlterationJob());
            });
        }

        public RecordingInProcessDispatcher InProcess { get; } = new();

        public int Runs(string jobId) => _runs.GetValueOrDefault(jobId);

        public TaskCompletionSource Ran(string jobId) => _ran.GetOrAdd(jobId, _ => new(TaskCreationOptions.RunContinuationsAsynchronously));

        public void Configure(IServiceCollection services)
        {
            // Stands in for the alterations feature's BackgroundAlterationJobDispatcher, which the feature replaces.
            services.AddScoped<IAlterationJobDispatcher>(_ => InProcess);
            services.AddSingleton(_runner);
            new RebusAlterationsFeature().ConfigureServices(services);
        }
    }

    /// <summary>Stands in for the default in-process dispatcher, so a dispatch that skipped the work bus can be counted.</summary>
    private sealed class RecordingInProcessDispatcher : IAlterationJobDispatcher
    {
        public int Calls;

        public ValueTask DispatchAsync(string jobId, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref Calls);
            return default;
        }
    }
}
