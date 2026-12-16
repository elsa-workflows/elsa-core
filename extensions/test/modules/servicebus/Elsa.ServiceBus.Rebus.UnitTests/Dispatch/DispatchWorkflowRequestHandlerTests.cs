using Elsa.ServiceBus.Rebus.Handlers;
using Elsa.ServiceBus.Rebus.Messages;
using Elsa.Workflows;
using Elsa.Workflows.Runtime;
using Elsa.Workflows.Runtime.Messages;
using Elsa.Workflows.Runtime.Requests;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace Elsa.ServiceBus.Rebus.UnitTests.Dispatch;

/// <summary>
/// Mirrors the MassTransit dispatch consumer tests: the handler leaves the pending decision to the workflow client, which makes
/// it under the instance lock, and runs a resumed instance with the request's own values.
/// </summary>
public class DispatchWorkflowRequestHandlerTests
{
    private readonly IWorkflowRuntime _runtime = Substitute.For<IWorkflowRuntime>();
    private readonly IWorkflowClient _client = Substitute.For<IWorkflowClient>();
    private readonly IPayloadSerializer _payloadSerializer = Substitute.For<IPayloadSerializer>();

    public DispatchWorkflowRequestHandlerTests()
    {
        _runtime.CreateClientAsync(Arg.Any<string?>(), Arg.Any<CancellationToken>()).Returns(new ValueTask<IWorkflowClient>(_client));
    }

    [Fact]
    public async Task PendingInstance_IsRunThroughTheClientsPendingCheck()
    {
        RunWorkflowInstanceRequest? sent = null;
        _client.RunInstanceIfPendingAsync(Arg.Do<RunWorkflowInstanceRequest>(r => sent = r), Arg.Any<CancellationToken>())
            .Returns(new RunWorkflowInstanceResponse());

        await CreateHandler().Handle(new DispatchPendingWorkflowInstanceMessage("instance-1", "start", "delivery-1"));

        await _runtime.Received(1).CreateClientAsync("instance-1", Arg.Any<CancellationToken>());
        Assert.Equal("start", sent?.TriggerActivityId);
        Assert.Equal("delivery-1", sent?.StartDeliveryId);
        await _client.DidNotReceiveWithAnyArgs().RunInstanceAsync(default!, default);
        await _client.DidNotReceiveWithAnyArgs().ExportStateAsync(default);
    }

    [Fact]
    public async Task PendingInstance_ThatHasAlreadyLeftPending_IsSkippedWithoutThrowing()
    {
        _client.RunInstanceIfPendingAsync(Arg.Any<RunWorkflowInstanceRequest>(), Arg.Any<CancellationToken>())
            .Returns((RunWorkflowInstanceResponse?)null);

        var exception = await Record.ExceptionAsync(() => CreateHandler().Handle(new DispatchPendingWorkflowInstanceMessage("instance-1", null, "delivery-1")));

        Assert.Null(exception);
        await _client.ReceivedWithAnyArgs(1).RunInstanceIfPendingAsync(default!, default);
        await _client.DidNotReceiveWithAnyArgs().RunInstanceAsync(default!, default);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public async Task PendingInstance_WithoutAnInstanceId_Throws(string instanceId)
    {
        await Assert.ThrowsAsync<ArgumentException>(() => CreateHandler().Handle(new DispatchPendingWorkflowInstanceMessage(instanceId, null, "delivery-1")));
        await _runtime.DidNotReceiveWithAnyArgs().CreateClientAsync(default(string), default);
    }

    [Fact]
    public async Task ExistingInstance_IsRunWithTheDeserializedRequest()
    {
        var input = new Dictionary<string, object> { ["Amount"] = 42 };
        var properties = new Dictionary<string, object> { ["Key"] = "value" };
        _payloadSerializer.Deserialize<DispatchWorkflowInstanceRequest>("serialized").Returns(new DispatchWorkflowInstanceRequest("instance-1")
        {
            BookmarkId = "bookmark-1",
            Input = input,
            Properties = properties
        });
        RunWorkflowInstanceRequest? sent = null;
        _client.RunInstanceAsync(Arg.Do<RunWorkflowInstanceRequest>(r => sent = r), Arg.Any<CancellationToken>()).Returns(new RunWorkflowInstanceResponse());

        await CreateHandler().Handle(new DispatchWorkflowInstanceMessage("serialized"));

        await _runtime.Received(1).CreateClientAsync("instance-1", Arg.Any<CancellationToken>());
        Assert.Equal("bookmark-1", sent?.BookmarkId);
        Assert.Same(input, sent?.Input);
        Assert.Same(properties, sent?.Properties);
    }

    [Fact]
    public async Task ExistingInstance_WhenTheRunFails_RethrowsSoRebusRetries()
    {
        _payloadSerializer.Deserialize<DispatchWorkflowInstanceRequest>("serialized").Returns(new DispatchWorkflowInstanceRequest("instance-1"));
        _client.RunInstanceAsync(Arg.Any<RunWorkflowInstanceRequest>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException<RunWorkflowInstanceResponse>(new InvalidOperationException("run failed")));

        await Assert.ThrowsAsync<InvalidOperationException>(() => CreateHandler().Handle(new DispatchWorkflowInstanceMessage("serialized")));
    }

    private DispatchWorkflowRequestHandler CreateHandler() => new(_runtime, _payloadSerializer, NullLogger<DispatchWorkflowRequestHandler>.Instance);
}
