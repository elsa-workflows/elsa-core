using Elsa.ServiceBus.MassTransit.Consumers;
using Elsa.ServiceBus.MassTransit.Contracts;
using Elsa.ServiceBus.MassTransit.Messages;
using Elsa.ServiceBus.MassTransit.Services;
using Elsa.Workflows;
using Elsa.Workflows.Activities;
using Elsa.Workflows.Management;
using Elsa.Workflows.Management.Entities;
using Elsa.Workflows.Management.Options;
using Elsa.Workflows.Models;
using Elsa.Workflows.Runtime;
using Elsa.Workflows.Runtime.Messages;
using Elsa.Workflows.Runtime.Requests;
using Elsa.Workflows.State;
using MassTransit;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace Elsa.ServiceBus.MassTransit.UnitTests.Services;

/// <summary>
/// Redelivered dispatches with a fixed instance ID (for example an outbox retry) must not create or reset a second instance (#8811).
/// </summary>
public class SkipIfInstanceExistsTests
{
    private const string InstanceId = "child-1";
    private const string DefinitionVersionId = "version-1";
    private const string DeliveryId = "outbox-delivery";

    private readonly Mock<IWorkflowInstanceManager> _instanceManager = new();
    private readonly Mock<IWorkflowDefinitionService> _definitionService = new();
    private readonly Mock<ISendEndpoint> _sendEndpoint = new();
    private readonly Mock<IBus> _bus = new();
    private readonly Mock<IWorkflowRuntime> _runtime = new();
    private readonly Mock<IWorkflowClient> _client = new();

    public SkipIfInstanceExistsTests()
    {
        var workflow = new Workflow { Id = "definition-1", Identity = new WorkflowIdentity("definition-1", 1, DefinitionVersionId) };
        var node = new ActivityNode(workflow, "root");
        var graph = new WorkflowGraph(workflow, node, [node]);
        _definitionService.Setup(x => x.FindWorkflowGraphAsync(DefinitionVersionId, It.IsAny<CancellationToken>())).ReturnsAsync(graph);
        _instanceManager.Setup(x => x.CreateAndCommitWorkflowInstanceAsync(It.IsAny<Workflow>(), It.IsAny<WorkflowInstanceOptions?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new WorkflowInstance { Id = InstanceId, WorkflowState = new WorkflowState(), SubStatus = WorkflowSubStatus.Pending });
        _bus.Setup(x => x.GetSendEndpoint(It.IsAny<Uri>())).ReturnsAsync(_sendEndpoint.Object);
        _runtime.Setup(x => x.CreateClientAsync(InstanceId, It.IsAny<CancellationToken>())).ReturnsAsync(_client.Object);
    }

    [Theory]
    [InlineData(WorkflowSubStatus.Executing)]
    [InlineData(WorkflowSubStatus.Suspended)]
    [InlineData(WorkflowSubStatus.Finished)]
    [InlineData(WorkflowSubStatus.Faulted)]
    public async Task DispatcherSkipsWhenFlagIsSetAndInstanceHasLeftPending(WorkflowSubStatus subStatus)
    {
        SetupExistingInstance(subStatus);

        var response = await CreateDispatcher().DispatchAsync(CreateRequest(skipIfInstanceExists: true));

        Assert.True(response.Succeeded);
        _instanceManager.Verify(x => x.CreateAndCommitWorkflowInstanceAsync(It.IsAny<Workflow>(), It.IsAny<WorkflowInstanceOptions?>(), It.IsAny<CancellationToken>()), Times.Never);
        _sendEndpoint.Verify(x => x.Send(It.IsAny<DispatchWorkflowDefinition>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task DispatcherResendsWithoutRecreatingWhenExistingInstanceIsStillPending()
    {
        SetupExistingInstance(WorkflowSubStatus.Pending);

        var request = CreateRequest(skipIfInstanceExists: true);
        request.TriggerActivityId = "changed-trigger";
        var response = await CreateDispatcher().DispatchAsync(request);

        Assert.True(response.Succeeded);
        _instanceManager.Verify(x => x.CreateAndCommitWorkflowInstanceAsync(It.IsAny<Workflow>(), It.IsAny<WorkflowInstanceOptions?>(), It.IsAny<CancellationToken>()), Times.Never);
        _sendEndpoint.Verify(x => x.Send(It.Is<DispatchWorkflowDefinition>(m => m.InstanceId == InstanceId && m.IsExistingInstance &&
            m.TriggerActivityId == "original-trigger" && m.StartDeliveryId == DeliveryId), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("another-delivery")]
    public async Task DispatcherLeavesPendingInstanceOwnedByAnotherDeliveryAlone(string? owner)
    {
        SetupExistingInstance(WorkflowSubStatus.Pending, owner);

        var response = await CreateDispatcher().DispatchAsync(CreateRequest(skipIfInstanceExists: true));

        Assert.True(response.Succeeded);
        _sendEndpoint.Verify(x => x.Send(It.IsAny<DispatchWorkflowDefinition>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task DispatcherResendsOnceOnRetryAfterCreateSucceedsAndSendFails()
    {
        _instanceManager.Setup(x => x.FindByIdAsync(InstanceId, It.IsAny<CancellationToken>())).ReturnsAsync((WorkflowInstance?)null);
        _sendEndpoint.SetupSequence(x => x.Send(It.IsAny<DispatchWorkflowDefinition>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("send failed"))
            .Returns(Task.CompletedTask);

        var dispatcher = CreateDispatcher();
        var request = CreateRequest(skipIfInstanceExists: true);

        await Assert.ThrowsAsync<InvalidOperationException>(() => dispatcher.DispatchAsync(request));

        SetupExistingInstance(WorkflowSubStatus.Pending);

        var response = await dispatcher.DispatchAsync(request);

        Assert.True(response.Succeeded);
        _instanceManager.Verify(x => x.CreateAndCommitWorkflowInstanceAsync(It.IsAny<Workflow>(), It.IsAny<WorkflowInstanceOptions?>(), It.IsAny<CancellationToken>()), Times.Once);
        _sendEndpoint.Verify(x => x.Send(It.Is<DispatchWorkflowDefinition>(m => m.InstanceId == InstanceId && m.IsExistingInstance), It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task DispatcherCreatesAndSendsOtherwise(bool skipIfInstanceExists, bool instanceExists)
    {
        if (instanceExists)
        {
            SetupExistingInstance(WorkflowSubStatus.Pending);
        }
        else
        {
            _instanceManager.Setup(x => x.FindByIdAsync(InstanceId, It.IsAny<CancellationToken>())).ReturnsAsync((WorkflowInstance?)null);
        }

        await CreateDispatcher().DispatchAsync(CreateRequest(skipIfInstanceExists));

        _instanceManager.Verify(x => x.CreateAndCommitWorkflowInstanceAsync(It.IsAny<Workflow>(), It.Is<WorkflowInstanceOptions?>(o => o!.WorkflowInstanceId == InstanceId), It.IsAny<CancellationToken>()), Times.Once);
        _sendEndpoint.Verify(x => x.Send(It.Is<DispatchWorkflowDefinition>(m => m.InstanceId == InstanceId && m.IsExistingInstance), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ConsumerRunsExistingInstanceWhenPending()
    {
        _client.Setup(x => x.RunInstanceIfPendingAsync(It.IsAny<RunWorkflowInstanceRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new RunWorkflowInstanceResponse());

        await CreateConsumer().Consume(CreateExistingInstanceContext());

        _client.Verify(x => x.RunInstanceIfPendingAsync(It.IsAny<RunWorkflowInstanceRequest>(), It.IsAny<CancellationToken>()), Times.Once);
        _client.Verify(x => x.RunInstanceAsync(It.IsAny<RunWorkflowInstanceRequest>(), It.IsAny<CancellationToken>()), Times.Never);
        _client.Verify(x => x.ExportStateAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ConsumerLeavesThePendingDecisionToTheClient()
    {
        // The guard must live inside the instance lock the run takes (#8869), so the consumer
        // neither reads the state nor runs the instance itself; a null response means the
        // instance had already left Pending.
        _client.Setup(x => x.RunInstanceIfPendingAsync(It.IsAny<RunWorkflowInstanceRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((RunWorkflowInstanceResponse?)null);

        await CreateConsumer().Consume(CreateExistingInstanceContext());

        _client.Verify(x => x.RunInstanceIfPendingAsync(It.IsAny<RunWorkflowInstanceRequest>(), It.IsAny<CancellationToken>()), Times.Once);
        _client.Verify(x => x.RunInstanceAsync(It.IsAny<RunWorkflowInstanceRequest>(), It.IsAny<CancellationToken>()), Times.Never);
        _client.Verify(x => x.ExportStateAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ObsoleteTwoArgConstructor_StillConsumesNewInstanceMessages()
    {
        _client.Setup(x => x.InstanceExistsAsync(It.IsAny<CancellationToken>())).ReturnsAsync(false);
#pragma warning disable CS0618 // Exercise the public two-argument constructor that remains for 3.x compatibility.
        var consumer = new DispatchWorkflowRequestConsumer(_definitionService.Object, _runtime.Object);
#pragma warning restore CS0618

        await consumer.Consume(CreateContext(skipIfInstanceExists: true));

        _client.Verify(x => x.CreateAndRunInstanceAsync(It.IsAny<CreateAndRunWorkflowInstanceRequest>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ConsumerSkipsNewInstanceWhenFlagIsSetAndInstanceExists()
    {
        _client.Setup(x => x.InstanceExistsAsync(It.IsAny<CancellationToken>())).ReturnsAsync(true);

        await CreateConsumer().Consume(CreateContext(skipIfInstanceExists: true));

        _client.Verify(x => x.CreateAndRunInstanceAsync(It.IsAny<CreateAndRunWorkflowInstanceRequest>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task ConsumerCreatesNewInstanceOtherwise(bool skipIfInstanceExists, bool instanceExists)
    {
        _client.Setup(x => x.InstanceExistsAsync(It.IsAny<CancellationToken>())).ReturnsAsync(instanceExists);

        await CreateConsumer().Consume(CreateContext(skipIfInstanceExists));

        _client.Verify(x => x.CreateAndRunInstanceAsync(It.IsAny<CreateAndRunWorkflowInstanceRequest>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    private MassTransitWorkflowDispatcher CreateDispatcher()
    {
        var formatter = new Mock<IEndpointChannelFormatter>();
        formatter.Setup(x => x.FormatEndpointName(It.IsAny<string?>())).Returns("dispatch");
        return new(_bus.Object, formatter.Object, _definitionService.Object, _instanceManager.Object, Mock.Of<IStimulusHasher>(), Mock.Of<ITriggerStore>(), Mock.Of<IBookmarkStore>(), new FakeNotificationSender(), NullLogger<MassTransitWorkflowDispatcher>.Instance);
    }

    private DispatchWorkflowRequestConsumer CreateConsumer() => new(_definitionService.Object, _runtime.Object, NullLogger<DispatchWorkflowRequestConsumer>.Instance);

    private void SetupExistingInstance(WorkflowSubStatus subStatus, string? deliveryId = DeliveryId)
    {
        var state = new WorkflowState();
        if (deliveryId != null)
            state.Properties[WorkflowStartDelivery.IdProperty] = deliveryId;

        state.Properties[WorkflowStartDelivery.TriggerActivityProperty] = "original-trigger";
        _instanceManager.Setup(x => x.FindByIdAsync(InstanceId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new WorkflowInstance { Id = InstanceId, DefinitionVersionId = DefinitionVersionId, WorkflowState = state, SubStatus = subStatus });
    }

    private static DispatchWorkflowDefinitionRequest CreateRequest(bool skipIfInstanceExists) =>
        new(DefinitionVersionId) { InstanceId = InstanceId, StartDeliveryId = DeliveryId, SkipIfInstanceExists = skipIfInstanceExists };

    private static ConsumeContext<DispatchWorkflowDefinition> CreateContext(bool skipIfInstanceExists)
    {
        var context = new Mock<ConsumeContext<DispatchWorkflowDefinition>>();
        context.Setup(x => x.Message).Returns(new DispatchWorkflowDefinition { DefinitionVersionId = DefinitionVersionId, InstanceId = InstanceId, SkipIfInstanceExists = skipIfInstanceExists });
        context.Setup(x => x.CancellationToken).Returns(CancellationToken.None);
        return context.Object;
    }

    private static ConsumeContext<DispatchWorkflowDefinition> CreateExistingInstanceContext()
    {
        var context = new Mock<ConsumeContext<DispatchWorkflowDefinition>>();
        context.Setup(x => x.Message).Returns(DispatchWorkflowDefinition.DispatchExistingWorkflowInstance(InstanceId, triggerActivityId: null));
        context.Setup(x => x.CancellationToken).Returns(CancellationToken.None);
        return context.Object;
    }
}
