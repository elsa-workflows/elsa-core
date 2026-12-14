using Elsa.ServiceBus.Rebus.Messages;
using Elsa.ServiceBus.Rebus.Services;
using Elsa.Workflows;
using Elsa.Workflows.Activities;
using Elsa.Workflows.Management;
using Elsa.Workflows.Management.Entities;
using Elsa.Workflows.Management.Options;
using Elsa.Workflows.Models;
using Elsa.Workflows.Runtime;
using Elsa.Workflows.Runtime.Entities;
using Elsa.Workflows.Runtime.Filters;
using Elsa.Workflows.Runtime.Requests;
using Elsa.Workflows.State;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Rebus.Bus;

namespace Elsa.ServiceBus.Rebus.UnitTests.Dispatch;

/// <summary>
/// Mirrors the MassTransit dispatcher tests: a redelivered dispatch with a fixed instance ID must not create or reset a second
/// instance, and a trigger dispatch puts the matched trigger's hash on the instance it creates.
/// </summary>
public class RebusWorkflowDispatcherTests
{
    private const string InstanceId = "child-1";
    private const string DefinitionVersionId = "version-1";
    private const string DeliveryId = "outbox-delivery";

    private readonly IWorkflowInstanceManager _instanceManager = Substitute.For<IWorkflowInstanceManager>();
    private readonly IWorkflowDefinitionService _definitionService = Substitute.For<IWorkflowDefinitionService>();
    private readonly ITriggerStore _triggerStore = Substitute.For<ITriggerStore>();
    private readonly IPayloadSerializer _payloadSerializer = Substitute.For<IPayloadSerializer>();
    private readonly IBus _bus = Substitute.For<IBus>();
    private readonly IBookmarkStore _bookmarkStore = Substitute.For<IBookmarkStore>();

    public RebusWorkflowDispatcherTests()
    {
        var workflow = new Workflow { Id = "definition-1", Identity = new WorkflowIdentity("definition-1", 1, DefinitionVersionId) };
        var node = new ActivityNode(workflow, "root");
        _definitionService.FindWorkflowGraphAsync(DefinitionVersionId, Arg.Any<CancellationToken>()).Returns(new WorkflowGraph(workflow, node, [node]));
        _instanceManager.CreateAndCommitWorkflowInstanceAsync(Arg.Any<Workflow>(), Arg.Any<WorkflowInstanceOptions?>(), Arg.Any<CancellationToken>())
            .Returns(new WorkflowInstance { Id = InstanceId, WorkflowState = new WorkflowState(), SubStatus = WorkflowSubStatus.Pending });
        _instanceManager.FindByIdAsync(InstanceId, Arg.Any<CancellationToken>()).Returns((WorkflowInstance?)null);
        _bookmarkStore.FindManyAsync(Arg.Any<BookmarkFilter>(), Arg.Any<CancellationToken>()).Returns(new ValueTask<IEnumerable<StoredBookmark>>([]));
    }

    [Theory]
    [InlineData(WorkflowSubStatus.Executing)]
    [InlineData(WorkflowSubStatus.Suspended)]
    [InlineData(WorkflowSubStatus.Finished)]
    [InlineData(WorkflowSubStatus.Faulted)]
    public async Task SkipsWhenFlagIsSetAndInstanceHasLeftPending(WorkflowSubStatus subStatus)
    {
        SetupExistingInstance(subStatus);

        var response = await CreateDispatcher().DispatchAsync(CreateRequest(skipIfInstanceExists: true));

        Assert.True(response.Succeeded);
        await _instanceManager.DidNotReceiveWithAnyArgs().CreateAndCommitWorkflowInstanceAsync(default!, default, default);
        await _bus.DidNotReceiveWithAnyArgs().SendLocal(default!, default);
    }

    [Fact]
    public async Task ResendsWithoutRecreatingWhenExistingInstanceIsStillPending()
    {
        SetupExistingInstance(WorkflowSubStatus.Pending);
        var request = CreateRequest(skipIfInstanceExists: true);
        request.TriggerActivityId = "changed-trigger";

        var response = await CreateDispatcher().DispatchAsync(request);

        Assert.True(response.Succeeded);
        await _instanceManager.DidNotReceiveWithAnyArgs().CreateAndCommitWorkflowInstanceAsync(default!, default, default);
        await _bus.Received(1).SendLocal(
            Arg.Is<DispatchPendingWorkflowInstanceMessage>(m => m.InstanceId == InstanceId && m.TriggerActivityId == "original-trigger" && m.StartDeliveryId == DeliveryId),
            Arg.Any<IDictionary<string, string>>());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("another-delivery")]
    public async Task LeavesPendingInstanceOwnedByAnotherDeliveryAlone(string? owner)
    {
        SetupExistingInstance(WorkflowSubStatus.Pending, owner);

        var response = await CreateDispatcher().DispatchAsync(CreateRequest(skipIfInstanceExists: true));

        Assert.True(response.Succeeded);
        await _bus.DidNotReceiveWithAnyArgs().SendLocal(default!, default);
    }

    [Fact]
    public async Task ResendsOnceOnRetryAfterCreateSucceedsAndSendFails()
    {
        _bus.SendLocal(Arg.Any<object>(), Arg.Any<IDictionary<string, string>>())
            .Returns(Task.FromException(new InvalidOperationException("send failed")), Task.CompletedTask);
        var dispatcher = CreateDispatcher();
        var request = CreateRequest(skipIfInstanceExists: true);

        await Assert.ThrowsAsync<InvalidOperationException>(() => dispatcher.DispatchAsync(request));

        SetupExistingInstance(WorkflowSubStatus.Pending);
        var response = await dispatcher.DispatchAsync(request);

        Assert.True(response.Succeeded);
        await _instanceManager.ReceivedWithAnyArgs(1).CreateAndCommitWorkflowInstanceAsync(default!, default, default);
        await _bus.Received(2).SendLocal(Arg.Is<DispatchPendingWorkflowInstanceMessage>(m => m.InstanceId == InstanceId), Arg.Any<IDictionary<string, string>>());
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task CreatesAndSendsOtherwise(bool skipIfInstanceExists, bool instanceExists)
    {
        if (instanceExists)
            SetupExistingInstance(WorkflowSubStatus.Pending);

        await CreateDispatcher().DispatchAsync(CreateRequest(skipIfInstanceExists));

        await _instanceManager.Received(1).CreateAndCommitWorkflowInstanceAsync(
            Arg.Any<Workflow>(),
            Arg.Is<WorkflowInstanceOptions?>(o => o!.WorkflowInstanceId == InstanceId),
            Arg.Any<CancellationToken>());
        await _bus.Received(1).SendLocal(
            Arg.Is<DispatchPendingWorkflowInstanceMessage>(m => m.InstanceId == InstanceId && m.StartDeliveryId == DeliveryId),
            Arg.Any<IDictionary<string, string>>());
    }

    [Fact]
    public async Task DispatchingTriggers_CreatesTheInstanceWithTheMatchedTriggersHashInACopyOfTheProperties()
    {
        const string triggerHash = "trigger-hash";
        _triggerStore.FindManyAsync(Arg.Any<TriggerFilter>(), Arg.Any<CancellationToken>())
            .Returns(new ValueTask<IEnumerable<StoredTrigger>>([new StoredTrigger { Id = "trigger-1", WorkflowDefinitionVersionId = DefinitionVersionId, ActivityId = "start", Hash = triggerHash }]));
        WorkflowInstanceOptions? createdWith = null;
        _instanceManager.CreateAndCommitWorkflowInstanceAsync(Arg.Any<Workflow>(), Arg.Do<WorkflowInstanceOptions?>(o => createdWith = o), Arg.Any<CancellationToken>())
            .Returns(new WorkflowInstance { Id = "instance-1", WorkflowState = new WorkflowState() });
        var callerProperties = new Dictionary<string, object> { ["Caller"] = "value" };

        await CreateDispatcher().DispatchAsync(new DispatchTriggerWorkflowsRequest("Elsa.Event", new object()) { Properties = callerProperties });

        Assert.NotNull(createdWith?.Properties);
        Assert.Equal(triggerHash, createdWith.Properties[TriggerWorkflowProperties.StimulusHash]);
        Assert.Equal("value", createdWith.Properties["Caller"]);
        Assert.False(callerProperties.ContainsKey(TriggerWorkflowProperties.StimulusHash));
        await _bus.Received(1).SendLocal(
            Arg.Is<DispatchPendingWorkflowInstanceMessage>(m => m.InstanceId == "instance-1" && m.TriggerActivityId == "start"),
            Arg.Any<IDictionary<string, string>>());
    }

    [Fact]
    public async Task DispatchingAnInstance_SendsTheRequestSerializedWithThePayloadSerializer()
    {
        var input = new Dictionary<string, object> { ["Amount"] = 42 };
        DispatchWorkflowInstanceRequest? serialized = null;
        _payloadSerializer.Serialize(Arg.Do<object>(x => serialized = x as DispatchWorkflowInstanceRequest)).Returns("serialized");

        await CreateDispatcher().DispatchAsync(new DispatchWorkflowInstanceRequest("instance-1") { BookmarkId = "bookmark-1", CorrelationId = "correlation-1", Input = input });

        Assert.Equal("instance-1", serialized?.InstanceId);
        Assert.Equal("bookmark-1", serialized?.BookmarkId);
        Assert.Equal("correlation-1", serialized?.CorrelationId);
        Assert.Same(input, serialized?.Input);
        await _bus.Received(1).SendLocal(Arg.Is<DispatchWorkflowInstanceMessage>(m => m.SerializedRequest == "serialized"), Arg.Any<IDictionary<string, string>>());
    }

    private RebusWorkflowDispatcher CreateDispatcher() =>
        new(_bus, _payloadSerializer, _definitionService, _instanceManager, Substitute.For<IStimulusHasher>(), _triggerStore, _bookmarkStore, NullLogger<RebusWorkflowDispatcher>.Instance);

    private void SetupExistingInstance(WorkflowSubStatus subStatus, string? deliveryId = DeliveryId)
    {
        var state = new WorkflowState();
        if (deliveryId != null)
            state.Properties[WorkflowStartDelivery.IdProperty] = deliveryId;

        state.Properties[WorkflowStartDelivery.TriggerActivityProperty] = "original-trigger";
        _instanceManager.FindByIdAsync(InstanceId, Arg.Any<CancellationToken>())
            .Returns(new WorkflowInstance { Id = InstanceId, DefinitionVersionId = DefinitionVersionId, WorkflowState = state, SubStatus = subStatus });
    }

    private static DispatchWorkflowDefinitionRequest CreateRequest(bool skipIfInstanceExists) =>
        new(DefinitionVersionId) { InstanceId = InstanceId, StartDeliveryId = DeliveryId, SkipIfInstanceExists = skipIfInstanceExists };
}
