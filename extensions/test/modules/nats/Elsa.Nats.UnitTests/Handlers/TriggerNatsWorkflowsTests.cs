using Elsa.Nats.Activities;
using Elsa.Nats.Handlers;
using Elsa.Nats.Models;
using Elsa.Nats.Notifications;
using Elsa.Nats.Services;
using Elsa.Nats.Stimuli;
using Elsa.Workflows.Runtime;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NSubstitute;

namespace Elsa.Nats.UnitTests.Handlers;

public class TriggerNatsWorkflowsTests
{
    private readonly ITriggerInvoker _triggerInvoker = Substitute.For<ITriggerInvoker>();
    private readonly IBookmarkQueue _bookmarkQueue = Substitute.For<IBookmarkQueue>();
    private readonly TriggerNatsWorkflows _handler;

    // A real NatsSubscriber backed by a mock connection so we can
    // pre-populate TriggerBindings / BookmarkBindings without a live server.
    private readonly NatsSubscriber _subscriber;

    public TriggerNatsWorkflowsTests()
    {
        _handler = new TriggerNatsWorkflows(_triggerInvoker, _bookmarkQueue, Substitute.For<IServiceProvider>());

        _subscriber = new NatsSubscriber(
            connectionName: "Default",
            connection: FakeNatsConnection.Create(),
            scopeFactory: Substitute.For<IServiceScopeFactory>(),
            logger: Substitute.For<ILogger<NatsSubscriber>>());
    }

    // ---------- Trigger routing ----------

    [Fact]
    public async Task HandleAsync_InvokesTrigger_WhenSubjectMatchesExactly()
    {
        await _subscriber.BindTriggerAsync(MakeTriggerBinding("t1", ["orders.new"]));
        var notification = MakeNotification("orders.new");

        await _handler.HandleAsync(notification, CancellationToken.None);

        await _triggerInvoker.Received(1).InvokeAsync(Arg.Any<InvokeTriggerRequest>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task HandleAsync_InvokesTrigger_WhenSubjectMatchesSingleTokenWildcard()
    {
        await _subscriber.BindTriggerAsync(MakeTriggerBinding("t1", ["orders.*"]));
        var notification = MakeNotification("orders.cancelled");

        await _handler.HandleAsync(notification, CancellationToken.None);

        await _triggerInvoker.Received(1).InvokeAsync(Arg.Any<InvokeTriggerRequest>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task HandleAsync_InvokesTrigger_WhenSubjectMatchesMultiTokenWildcard()
    {
        await _subscriber.BindTriggerAsync(MakeTriggerBinding("t1", ["orders.>"]));
        var notification = MakeNotification("orders.new.priority");

        await _handler.HandleAsync(notification, CancellationToken.None);

        await _triggerInvoker.Received(1).InvokeAsync(Arg.Any<InvokeTriggerRequest>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task HandleAsync_DoesNotInvokeTrigger_WhenSubjectDoesNotMatch()
    {
        await _subscriber.BindTriggerAsync(MakeTriggerBinding("t1", ["orders.>"]));
        var notification = MakeNotification("orders");

        await _handler.HandleAsync(notification, CancellationToken.None);

        await _triggerInvoker.DidNotReceive().InvokeAsync(Arg.Any<InvokeTriggerRequest>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task HandleAsync_InvokesOnlyMatchingTriggers_WhenMultipleTriggersAreRegistered()
    {
        await _subscriber.BindTriggerAsync(MakeTriggerBinding("t1", ["orders.new"]));
        await _subscriber.BindTriggerAsync(MakeTriggerBinding("t2", ["stock.update"]));
        var notification = MakeNotification("orders.new");

        await _handler.HandleAsync(notification, CancellationToken.None);

        await _triggerInvoker.Received(1).InvokeAsync(Arg.Any<InvokeTriggerRequest>(), Arg.Any<CancellationToken>());
    }

    // ---------- Bookmark routing ----------

    [Fact]
    public async Task HandleAsync_EnqueuesBookmark_WhenSubjectMatches()
    {
        await _subscriber.BindBookmarkAsync(MakeBookmarkBinding("bm1", ["commands.*"]));
        var notification = MakeNotification("commands.start");

        await _handler.HandleAsync(notification, CancellationToken.None);

        await _bookmarkQueue.Received(1).EnqueueAsync(Arg.Any<NewBookmarkQueueItem>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task HandleAsync_DoesNotEnqueueBookmark_WhenSubjectDoesNotMatch()
    {
        await _subscriber.BindBookmarkAsync(MakeBookmarkBinding("bm1", ["commands.*"]));
        var notification = MakeNotification("commands.start.now");

        await _handler.HandleAsync(notification, CancellationToken.None);

        await _bookmarkQueue.DidNotReceive().EnqueueAsync(Arg.Any<NewBookmarkQueueItem>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task HandleAsync_EnqueuesBookmark_WithCorrectWorkflowInstanceId()
    {
        await _subscriber.BindBookmarkAsync(MakeBookmarkBinding("bm1", ["telemetry.>"], workflowInstanceId: "wf-42"));
        var notification = MakeNotification("telemetry.device1.value");

        await _handler.HandleAsync(notification, CancellationToken.None);

        await _bookmarkQueue.Received(1).EnqueueAsync(
            Arg.Is<NewBookmarkQueueItem>(item => item.WorkflowInstanceId == "wf-42"),
            Arg.Any<CancellationToken>());
    }

    // ---------- Input ----------

    [Fact]
    public async Task HandleAsync_TriggerInput_ContainsTransportMessage()
    {
        await _subscriber.BindTriggerAsync(MakeTriggerBinding("t1", ["orders.new"]));
        var notification = MakeNotification("orders.new", payload: "hello");

        await _handler.HandleAsync(notification, CancellationToken.None);

        await _triggerInvoker.Received(1).InvokeAsync(
            Arg.Is<InvokeTriggerRequest>(r =>
                r.Input != null &&
                r.Input.ContainsKey(NatsMessageReceived.InputKey)),
            Arg.Any<CancellationToken>());
    }

    // ---------- Helpers ----------

    private static NatsTriggerBinding MakeTriggerBinding(string triggerId, ICollection<string> subjects) =>
        new(
            Workflow: null!,
            TriggerId: triggerId,
            TriggerActivityId: triggerId + "_act",
            Stimulus: new NatsMessageReceivedStimulus { ConnectionName = "Default", Subjects = subjects });

    private static NatsBookmarkBinding MakeBookmarkBinding(
        string bookmarkId,
        ICollection<string> subjects,
        string workflowInstanceId = "wf1") =>
        new(
            WorkflowInstanceId: workflowInstanceId,
            CorrelationId: null,
            BookmarkId: bookmarkId,
            Stimulus: new NatsMessageReceivedStimulus { ConnectionName = "Default", Subjects = subjects });

    private NatsMessageReceivedNotification MakeNotification(string subject, string payload = "") =>
        new(_subscriber, new NatsMessage(subject, payload, null, new Dictionary<string, string>()));
}
