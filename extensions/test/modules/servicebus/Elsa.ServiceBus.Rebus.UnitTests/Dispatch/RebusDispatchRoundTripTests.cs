using Elsa.Common.Serialization;
using Elsa.ServiceBus.Rebus.ShellFeatures;
using Elsa.ServiceBus.Rebus.UnitTests.Broadcast;
using Elsa.Workflows;
using Elsa.Workflows.Runtime;
using Elsa.Workflows.Runtime.Requests;
using Elsa.Workflows.Runtime.Results;
using Elsa.Workflows.Serialization.Serializers;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using Rebus.Transport.InMem;

namespace Elsa.ServiceBus.Rebus.UnitTests.Dispatch;

/// <summary>
/// Sends the dispatch messages through the real workflow payload serializer and the real Rebus serializer. The bus serializer
/// would turn the <c>object</c> values of a request into JSON elements, so the types of those values must survive the trip.
/// </summary>
public class RebusDispatchRoundTripTests : IDisposable
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    private readonly ServiceProvider _serializerServices = new ServiceCollection().AddLogging().AddSingleton(SerializationTypeRegistry.CreateDefault()).BuildServiceProvider();
    private readonly IPayloadSerializer _payloadSerializer;

    public RebusDispatchRoundTripTests()
    {
        _payloadSerializer = new JsonPayloadSerializer(_serializerServices);
    }

    [Fact]
    public async Task DispatchedWorkflowInstance_ArrivesWithTheTypesOfItsInputAndProperties()
    {
        var cluster = new DispatchCluster(_payloadSerializer);
        await using var instance = await BroadcastInstance.StartAsync(new InMemNetwork(), configureServices: cluster.Configure);
        await using var scope = instance.Provider.CreateAsyncScope();
        var dispatcher = scope.ServiceProvider.GetRequiredKeyedService<IWorkflowDispatcher>(WorkflowDispatcherServiceKeys.Inner);

        await dispatcher.DispatchAsync(
            new DispatchWorkflowInstanceRequest("instance-1")
            {
                BookmarkId = "bookmark-1",
                Input = new Dictionary<string, object> { ["Name"] = "Alice", ["Approved"] = true },
                Properties = new Dictionary<string, object> { ["Reason"] = "because" }
            },
            options: null);

        await cluster.Ran("instance-1").Task.WaitAsync(Timeout);
        var request = cluster.Request("instance-1")!;
        Assert.Equal("bookmark-1", request.BookmarkId);
        Assert.IsType<string>(request.Input!["Name"]);
        Assert.Equal("Alice", request.Input["Name"]);
        Assert.IsType<bool>(request.Input["Approved"]);
        Assert.Equal(true, request.Input["Approved"]);
        Assert.IsType<string>(request.Properties!["Reason"]);
        Assert.Equal("because", request.Properties["Reason"]);
    }

    [Fact]
    public async Task DispatchedStimulus_ArrivesWithItsTypeAndMetadata()
    {
        var delivered = new TaskCompletionSource<(string ActivityTypeName, object Stimulus, StimulusMetadata? Metadata)>(TaskCreationOptions.RunContinuationsAsynchronously);
        var sender = Substitute.For<IStimulusSender>();
        sender.SendAsync(Arg.Any<string>(), Arg.Any<object>(), Arg.Any<StimulusMetadata?>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            delivered.TrySetResult((call.Arg<string>(), call.Arg<object>(), call.Arg<StimulusMetadata?>()));
            return Task.FromResult(new SendStimulusResult([]));
        });
        await using var instance = await BroadcastInstance.StartAsync(new InMemNetwork(), configureServices: services =>
        {
            services.AddSingleton(sender);
            services.AddSingleton(_payloadSerializer);
            new RebusStimulusDispatcherFeature().ConfigureServices(services);
        });
        await using var scope = instance.Provider.CreateAsyncScope();

        await scope.ServiceProvider.GetRequiredService<IStimulusDispatcher>().SendAsync(new DispatchStimulusRequest
        {
            ActivityTypeName = "Elsa.Event",
            Stimulus = "ping",
            Metadata = new StimulusMetadata { CorrelationId = "correlation-1" }
        });

        var (activityTypeName, stimulus, metadata) = await delivered.Task.WaitAsync(Timeout);
        Assert.Equal("Elsa.Event", activityTypeName);
        Assert.IsType<string>(stimulus);
        Assert.Equal("ping", stimulus);
        Assert.Equal("correlation-1", metadata?.CorrelationId);
    }

    public void Dispose() => _serializerServices.Dispose();
}
