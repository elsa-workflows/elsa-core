using Elsa.Mediator.Contracts;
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
using Elsa.Workflows.Runtime.Notifications;
using Elsa.Workflows.Runtime.Requests;
using Elsa.Workflows.Runtime.Responses;
using Elsa.Workflows.State;
using MassTransit;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace Elsa.ServiceBus.MassTransit.UnitTests.Services;

/// <summary>
/// Definition and instance dispatch emit the same notifications as the background dispatcher.
/// </summary>
public class MassTransitWorkflowDispatcherNotificationTests
{
    private const string DefinitionVersionId = "version-1";
    private const string InstanceId = "instance-1";

    private readonly FakeNotificationSender _notifications = new();
    private readonly List<Type> _notificationTypesAtSend = [];
    private readonly Mock<ISendEndpoint> _sendEndpoint = new();
    private readonly Mock<IWorkflowDefinitionService> _definitionService = new();
    private readonly Mock<IWorkflowInstanceManager> _instanceManager = new();

    public MassTransitWorkflowDispatcherNotificationTests()
    {
        var workflow = new Workflow { Id = "definition-1", Identity = new WorkflowIdentity("definition-1", 1, DefinitionVersionId) };
        var node = new ActivityNode(workflow, "root");
        _definitionService.Setup(x => x.FindWorkflowGraphAsync(DefinitionVersionId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new WorkflowGraph(workflow, node, [node]));
        _instanceManager.Setup(x => x.CreateAndCommitWorkflowInstanceAsync(It.IsAny<Workflow>(), It.IsAny<WorkflowInstanceOptions?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new WorkflowInstance { Id = InstanceId, WorkflowState = new WorkflowState(), SubStatus = WorkflowSubStatus.Pending });
        _sendEndpoint.Setup(x => x.Send(It.IsAny<DispatchWorkflowDefinition>(), It.IsAny<CancellationToken>()))
            .Callback(() => RecordNotificationsAtSend())
            .Returns(Task.CompletedTask);
        _sendEndpoint.Setup(x => x.Send(It.IsAny<DispatchWorkflowInstance>(), It.IsAny<CancellationToken>()))
            .Callback(() => RecordNotificationsAtSend())
            .Returns(Task.CompletedTask);
    }

    [Fact]
    public async Task DispatchingADefinition_SendsDispatchingThenDispatchedAroundTheBusSend()
    {
        var request = new DispatchWorkflowDefinitionRequest(DefinitionVersionId)
        {
            InstanceId = InstanceId,
            CorrelationId = "corr-1"
        };
        using var cancellation = new CancellationTokenSource();

        var response = await CreateDispatcher().DispatchAsync(request, cancellationToken: cancellation.Token);

        Assert.Equal([typeof(WorkflowDefinitionDispatching)], _notificationTypesAtSend);
        AssertDefinitionNotifications(request, response);
        Assert.All(_notifications.CancellationTokens, token => Assert.Equal(cancellation.Token, token));
    }

    [Fact]
    public async Task DispatchingADefinition_StillNotifiesWhenAnExistingInstanceIsSkipped()
    {
        _instanceManager.Setup(x => x.FindByIdAsync(InstanceId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new WorkflowInstance
            {
                Id = InstanceId,
                DefinitionVersionId = DefinitionVersionId,
                WorkflowState = new WorkflowState(),
                SubStatus = WorkflowSubStatus.Executing
            });
        var request = new DispatchWorkflowDefinitionRequest(DefinitionVersionId)
        {
            InstanceId = InstanceId,
            SkipIfInstanceExists = true
        };

        var response = await CreateDispatcher().DispatchAsync(request);

        Assert.Empty(_notificationTypesAtSend);
        _sendEndpoint.Verify(x => x.Send(It.IsAny<DispatchWorkflowDefinition>(), It.IsAny<CancellationToken>()), Times.Never);
        _instanceManager.Verify(x => x.CreateAndCommitWorkflowInstanceAsync(It.IsAny<Workflow>(), It.IsAny<WorkflowInstanceOptions?>(), It.IsAny<CancellationToken>()), Times.Never);
        AssertDefinitionNotifications(request, response);
    }

    [Fact]
    public async Task DispatchingAMissingDefinition_ThrowsWithoutNotifying()
    {
        var exception = await Assert.ThrowsAsync<Exception>(() => CreateDispatcher().DispatchAsync(new DispatchWorkflowDefinitionRequest("missing")));

        Assert.Contains("missing", exception.Message);
        Assert.Empty(_notifications.Notifications);
    }

    [Fact]
    public async Task DispatchingAnInstance_SendsDispatchingThenDispatchedAroundTheBusSend()
    {
        var request = new DispatchWorkflowInstanceRequest(InstanceId)
        {
            BookmarkId = "bookmark-1",
            CorrelationId = "corr-1"
        };
        using var cancellation = new CancellationTokenSource();

        var response = await CreateDispatcher().DispatchAsync(request, cancellationToken: cancellation.Token);

        Assert.Equal([typeof(WorkflowInstanceDispatching)], _notificationTypesAtSend);
        Assert.Equal(2, _notifications.Notifications.Count);
        var dispatching = Assert.IsType<WorkflowInstanceDispatching>(_notifications.Notifications[0]);
        var dispatched = Assert.IsType<WorkflowInstanceDispatched>(_notifications.Notifications[1]);
        Assert.Same(request, dispatching.Request);
        Assert.Same(request, dispatched.Request);
        Assert.Same(response, dispatched.Response);
        Assert.True(response.Succeeded);
        Assert.All(_notifications.CancellationTokens, token => Assert.Equal(cancellation.Token, token));
    }

    private void RecordNotificationsAtSend()
    {
        _notificationTypesAtSend.AddRange(_notifications.Notifications.Select(notification => notification.GetType()));
    }

    private void AssertDefinitionNotifications(DispatchWorkflowDefinitionRequest request, DispatchWorkflowResponse response)
    {
        Assert.Equal(2, _notifications.Notifications.Count);
        var dispatching = Assert.IsType<WorkflowDefinitionDispatching>(_notifications.Notifications[0]);
        var dispatched = Assert.IsType<WorkflowDefinitionDispatched>(_notifications.Notifications[1]);
        Assert.Same(request, dispatching.Request);
        Assert.Same(request, dispatched.Request);
        Assert.Same(response, dispatched.Response);
        Assert.True(response.Succeeded);
    }

    private MassTransitWorkflowDispatcher CreateDispatcher()
    {
        var bus = new Mock<IBus>();
        bus.Setup(x => x.GetSendEndpoint(It.IsAny<Uri>())).ReturnsAsync(_sendEndpoint.Object);
        var formatter = new Mock<IEndpointChannelFormatter>();
        formatter.Setup(x => x.FormatEndpointName(It.IsAny<string?>())).Returns("dispatch");
        return new(
            bus.Object,
            formatter.Object,
            _definitionService.Object,
            _instanceManager.Object,
            Mock.Of<IStimulusHasher>(),
            Mock.Of<ITriggerStore>(),
            Mock.Of<IBookmarkStore>(),
            _notifications,
            NullLogger<MassTransitWorkflowDispatcher>.Instance);
    }
}

/// <summary>
/// Records notifications published by <see cref="MassTransitWorkflowDispatcher"/>.
/// </summary>
internal sealed class FakeNotificationSender : INotificationSender
{
    public List<INotification> Notifications { get; } = [];

    public List<CancellationToken> CancellationTokens { get; } = [];

    public Task SendAsync(INotification notification, CancellationToken cancellationToken = default)
    {
        Notifications.Add(notification);
        CancellationTokens.Add(cancellationToken);
        return Task.CompletedTask;
    }

    public Task SendAsync(INotification notification, IEventPublishingStrategy? strategy, CancellationToken cancellationToken = default)
    {
        return SendAsync(notification, cancellationToken);
    }
}
