using Elsa.ServiceBus.Rebus.Handlers;
using Elsa.ServiceBus.Rebus.Messages;
using Elsa.ServiceBus.Rebus.Services;
using Elsa.Workflows;
using Elsa.Workflows.Runtime;
using Elsa.Workflows.Runtime.Requests;
using Elsa.Workflows.Runtime.Responses;
using Elsa.Workflows.Runtime.Results;
using NSubstitute;
using Rebus.Bus;

namespace Elsa.ServiceBus.Rebus.UnitTests.Dispatch;

/// <summary>
/// Mirrors the MassTransit stimulus dispatcher and consumer: the request travels serialized with the payload serializer, and the
/// handler delivers it by activity type or by stimulus hash.
/// </summary>
public class RebusStimulusDispatcherTests
{
    private readonly IBus _bus = Substitute.For<IBus>();
    private readonly IPayloadSerializer _payloadSerializer = Substitute.For<IPayloadSerializer>();
    private readonly IStimulusSender _sender = Substitute.For<IStimulusSender>();

    [Fact]
    public async Task Dispatching_SendsTheSerializedRequestToTheWorkQueue_AndReturnsEmpty()
    {
        var request = new DispatchStimulusRequest { ActivityTypeName = "Elsa.Event", Stimulus = new object() };
        _payloadSerializer.Serialize(request).Returns("serialized");

        var response = await new RebusStimulusDispatcher(_bus, _payloadSerializer).SendAsync(request);

        Assert.Same(DispatchStimulusResponse.Empty, response);
        await _bus.Received(1).SendLocal(Arg.Is<DispatchStimulusMessage>(m => m.SerializedRequest == "serialized"), Arg.Any<IDictionary<string, string>>());
    }

    [Fact]
    public async Task Handling_AnActivityTypeRequest_SendsTheStimulusByActivityType()
    {
        var stimulus = new object();
        var metadata = new StimulusMetadata { CorrelationId = "correlation-1" };
        _payloadSerializer.Deserialize<DispatchStimulusRequest>("serialized").Returns(new DispatchStimulusRequest { ActivityTypeName = "Elsa.Event", Stimulus = stimulus, Metadata = metadata, StimulusHash = "ignored" });

        await CreateHandler().Handle(new DispatchStimulusMessage("serialized"));

        await _sender.Received(1).SendAsync("Elsa.Event", stimulus, metadata, Arg.Any<CancellationToken>());
        await _sender.DidNotReceive().SendAsync(Arg.Any<string>(), Arg.Any<StimulusMetadata?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Handling_AStimulusHashRequest_SendsTheStimulusByHash()
    {
        var metadata = new StimulusMetadata { CorrelationId = "correlation-1" };
        _payloadSerializer.Deserialize<DispatchStimulusRequest>("serialized").Returns(new DispatchStimulusRequest { StimulusHash = "hash-1", Metadata = metadata });

        await CreateHandler().Handle(new DispatchStimulusMessage("serialized"));

        await _sender.Received(1).SendAsync("hash-1", metadata, Arg.Any<CancellationToken>());
        await _sender.DidNotReceive().SendAsync(Arg.Any<string>(), Arg.Any<object>(), Arg.Any<StimulusMetadata?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Handling_ARequestWithoutAnActivityTypeOrHash_Throws()
    {
        _payloadSerializer.Deserialize<DispatchStimulusRequest>("serialized").Returns(new DispatchStimulusRequest());

        await Assert.ThrowsAsync<InvalidOperationException>(() => CreateHandler().Handle(new DispatchStimulusMessage("serialized")));
    }

    [Fact]
    public async Task Handling_WhenTheSendFails_RethrowsSoRebusRetries()
    {
        _payloadSerializer.Deserialize<DispatchStimulusRequest>("serialized").Returns(new DispatchStimulusRequest { StimulusHash = "hash-1" });
        _sender.SendAsync("hash-1", Arg.Any<StimulusMetadata?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException<SendStimulusResult>(new InvalidOperationException("send failed")));

        await Assert.ThrowsAsync<InvalidOperationException>(() => CreateHandler().Handle(new DispatchStimulusMessage("serialized")));
    }

    private DispatchStimulusRequestHandler CreateHandler() => new(_sender, _payloadSerializer);
}
