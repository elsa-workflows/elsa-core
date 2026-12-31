using System.Collections.Concurrent;
using Elsa.ServiceBus.Rebus.Options;
using Elsa.ServiceBus.Rebus.Services;
using Elsa.ServiceBus.Rebus.ShellFeatures;
using Elsa.ServiceBus.Rebus.ShellFeatures.IngressSources;
using Elsa.ServiceBus.Rebus.UnitTests.Broadcast;
using Elsa.Workflows;
using Elsa.Workflows.Runtime;
using Elsa.Workflows.Runtime.Requests;
using Elsa.Workflows.Runtime.Responses;
using Elsa.Workflows.Runtime.Results;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using NSubstitute;
using Rebus.Transport.InMem;

namespace Elsa.ServiceBus.Rebus.UnitTests.Dispatch;

/// <summary>
/// Two instances of a shell share an in-memory network, like two hosts that share a broker: a dispatched stimulus goes to the
/// competing work queue, so exactly one of them delivers it, also when the sending instance is paused.
/// </summary>
public class RebusStimulusBusTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task Feature_ReplacesTheRuntimesStimulusDispatcher()
    {
        var cluster = new StimulusCluster();
        await using var instance = await BroadcastInstance.StartAsync(new InMemNetwork(), configureServices: cluster.Configure);
        await using var scope = instance.Provider.CreateAsyncScope();

        Assert.IsType<RebusStimulusDispatcher>(scope.ServiceProvider.GetRequiredService<IStimulusDispatcher>());
    }

    [Fact]
    public async Task DispatchedStimulus_ReachesTheWorkBusHandler_NotTheDefaultInProcessDispatcher()
    {
        var cluster = new StimulusCluster();
        await using var instance = await BroadcastInstance.StartAsync(new InMemNetwork(), configureServices: cluster.Configure);

        await Dispatch(instance, "hash-1");

        await cluster.Delivered("hash-1").Task.WaitAsync(Timeout);
        Assert.Equal(1, cluster.Deliveries("hash-1"));
        Assert.Equal(0, cluster.InProcessDispatches);
    }

    [Fact]
    public async Task DispatchedStimulus_IsDeliveredByExactlyOneInstance_AndNothingGoesToTheErrorQueue()
    {
        var network = new InMemNetwork();
        var cluster = new StimulusCluster();
        await using var first = await BroadcastInstance.StartAsync(network, configureServices: cluster.Configure);
        await using var second = await BroadcastInstance.StartAsync(network, configureServices: cluster.Configure);

        await Dispatch(first, "hash-1");
        await Dispatch(second, "hash-2");

        await cluster.Delivered("hash-1").Task.WaitAsync(Timeout);
        await cluster.Delivered("hash-2").Task.WaitAsync(Timeout);
        Assert.Equal(1, cluster.Deliveries("hash-1"));
        Assert.Equal(1, cluster.Deliveries("hash-2"));
        var options = first.Provider.GetRequiredService<IOptions<RebusOptions>>().Value;
        Assert.Equal(0, network.Count(options.ResolveQueueName(options.ErrorQueueName, "shell-a")));
        Assert.Equal(0, network.Count(options.ResolveQueueName(options.InputQueueName, "shell-a")));
    }

    [Fact]
    public async Task DispatchedStimulus_IsDeliveredByAnotherInstance_WhileTheSendingInstanceIsPaused()
    {
        var network = new InMemNetwork();
        var cluster = new StimulusCluster();
        await using var sender = await BroadcastInstance.StartAsync(network, configureServices: cluster.Configure);
        await using var other = await BroadcastInstance.StartAsync(network, configureServices: cluster.Configure);
        await sender.Provider.GetRequiredService<RebusWorkBusIngressSource>().PauseAsync(CancellationToken.None);

        await Dispatch(sender, "hash-1");

        await cluster.Delivered("hash-1").Task.WaitAsync(Timeout);
        Assert.Equal(1, cluster.Deliveries("hash-1"));
    }

    private static async Task Dispatch(BroadcastInstance instance, string stimulusHash)
    {
        await using var scope = instance.Provider.CreateAsyncScope();
        var dispatcher = scope.ServiceProvider.GetRequiredService<IStimulusDispatcher>();
        await dispatcher.SendAsync(new DispatchStimulusRequest { StimulusHash = stimulusHash });
    }

    private sealed class StimulusCluster
    {
        private readonly ConcurrentDictionary<string, int> _deliveries = new();
        private readonly ConcurrentDictionary<string, TaskCompletionSource> _delivered = new();
        private readonly IStimulusSender _sender = Substitute.For<IStimulusSender>();
        private readonly IPayloadSerializer _payloadSerializer = Substitute.For<IPayloadSerializer>();

        public StimulusCluster()
        {
            // The request travels as its stimulus hash, which is all these tests need to tell the deliveries apart.
            _payloadSerializer.Serialize(Arg.Any<object>()).Returns(call => ((DispatchStimulusRequest)call.Arg<object>()).StimulusHash!);
            _payloadSerializer.Deserialize<DispatchStimulusRequest>(Arg.Any<string>()).Returns(call => new DispatchStimulusRequest { StimulusHash = call.Arg<string>() });
            _sender.SendAsync(Arg.Any<string>(), Arg.Any<StimulusMetadata?>(), Arg.Any<CancellationToken>()).Returns(call =>
            {
                var hash = call.Arg<string>();
                _deliveries.AddOrUpdate(hash, 1, (key, count) => count + 1);
                Delivered(hash).TrySetResult();
                return Task.FromResult(new SendStimulusResult([]));
            });
        }

        public RecordingInProcessDispatcher InProcess { get; } = new();

        public int InProcessDispatches => InProcess.Calls;

        public int Deliveries(string hash) => _deliveries.GetValueOrDefault(hash);

        public TaskCompletionSource Delivered(string hash) => _delivered.GetOrAdd(hash, _ => new(TaskCreationOptions.RunContinuationsAsynchronously));

        public void Configure(IServiceCollection services)
        {
            // Stands in for the runtime's BackgroundStimulusDispatcher, which the feature replaces.
            services.AddScoped<IStimulusDispatcher>(_ => InProcess);
            services.AddSingleton(_sender);
            services.AddSingleton(_payloadSerializer);
            new RebusStimulusDispatcherFeature().ConfigureServices(services);
        }
    }

    /// <summary>
    /// Stands in for the runtime's default in-process dispatcher, so a dispatch that skipped the work bus can be counted.
    /// </summary>
    private sealed class RecordingInProcessDispatcher : IStimulusDispatcher
    {
        public int Calls;

        public Task<DispatchStimulusResponse> SendAsync(DispatchStimulusRequest request, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref Calls);
            return Task.FromResult(DispatchStimulusResponse.Empty);
        }
    }
}
