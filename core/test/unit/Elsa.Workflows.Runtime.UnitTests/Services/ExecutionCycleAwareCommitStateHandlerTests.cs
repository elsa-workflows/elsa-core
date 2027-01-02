using Elsa.Common;
using Elsa.Mediator.Contracts;
using Elsa.Testing.Shared;
using Elsa.Workflows.Activities;
using Elsa.Workflows.CommitStates;
using Elsa.Workflows.Management;
using Elsa.Workflows.Management.Entities;
using Elsa.Workflows.Runtime.Entities;
using Elsa.Workflows.Runtime.Notifications;
using Elsa.Workflows.Runtime.Requests;
using Elsa.Workflows.Runtime.Services;
using Elsa.Workflows.State;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NSubstitute;

namespace Elsa.Workflows.Runtime.UnitTests.Services;

public class ExecutionCycleAwareCommitStateHandlerTests
{
    [Fact(DisplayName = "A dispatched child's commit is kept while its parent cycle is interrupted")]
    public async Task CommitAsync_DispatchedChildWhileParentInterrupted_IsKept()
    {
        // Arrange
        var fixture = await CreateAsync();
        var parentId = "parent-instance";
        fixture.WorkflowExecutionContext.ParentWorkflowInstanceId = parentId;
        using var parentHandle = fixture.Registry.BeginCycle(parentId, ingressSourceName: null, CancellationToken.None);
        Assert.True(parentHandle.TryInterrupt());
        fixture.WorkflowInstanceManager.SaveAsync(fixture.WorkflowState, Arg.Any<CancellationToken>()).Returns(fixture.WorkflowInstance);

        // Act
        await fixture.Handler.CommitAsync(fixture.WorkflowExecutionContext, fixture.WorkflowState);

        // Assert
        await fixture.WorkflowInstanceManager.Received(1).SaveAsync(fixture.WorkflowState, Arg.Any<CancellationToken>());
    }

    [Fact(DisplayName = "An inline child's commit is dropped while its parent cycle is interrupted")]
    public async Task CommitAsync_InlineChildWhileParentInterrupted_IsDropped()
    {
        // Arrange
        var fixture = await CreateAsync();
        var parentId = "parent-instance";
        fixture.WorkflowExecutionContext.ParentWorkflowInstanceId = parentId;
        fixture.WorkflowExecutionContext.TransientProperties[WorkflowExecutionContext.LinkedToParentExecutionKey] = true;
        using var parentHandle = fixture.Registry.BeginCycle(parentId, ingressSourceName: null, CancellationToken.None);
        Assert.True(parentHandle.TryInterrupt());
        fixture.WorkflowInstanceManager.SaveAsync(fixture.WorkflowState, Arg.Any<CancellationToken>()).Returns(fixture.WorkflowInstance);

        // Act
        await fixture.Handler.CommitAsync(fixture.WorkflowExecutionContext, fixture.WorkflowState);

        // Assert
        await fixture.WorkflowInstanceManager.DidNotReceive().SaveAsync(Arg.Any<WorkflowState>(), Arg.Any<CancellationToken>());
    }

    private static async Task<HandlerFixture> CreateAsync()
    {
        var sources = Substitute.For<IIngressSourceRegistry>();
        sources.Snapshot().Returns(Array.Empty<IngressSourceSnapshot>());
        var clock = Substitute.For<ISystemClock>();
        clock.UtcNow.Returns(DateTimeOffset.UtcNow);
        var registry = new ExecutionCycleRegistry(sources, clock);
        var activityFixture = new ActivityTestFixture(new WriteLine("child"));
        activityFixture.Services.AddSingleton<IExecutionCycleRegistry>(registry);
        var activityExecutionContext = await activityFixture.BuildAsync();
        activityExecutionContext.Taint();
        var workflowExecutionContext = activityExecutionContext.WorkflowExecutionContext;
        workflowExecutionContext.AddActivityExecutionContext(activityExecutionContext);

        var workflowInstanceManager = Substitute.For<IWorkflowInstanceManager>();
        var bookmarkPersister = Substitute.For<IBookmarksPersister>();
        var variablePersistenceManager = Substitute.For<IVariablePersistenceManager>();
        var mediator = Substitute.For<IMediator>();
        var notificationBuffer = new WorkflowCommitNotificationBuffer(mediator, Substitute.For<ILogger<WorkflowCommitNotificationBuffer>>());
        var notificationSender = Substitute.For<INotificationSender>();
        var activityExecutionLogSink = Substitute.For<ILogRecordSink<ActivityExecutionRecord>>();
        var workflowExecutionLogSink = Substitute.For<ILogRecordSink<WorkflowExecutionLogRecord>>();
        var inner = new DefaultCommitStateHandler(
            workflowInstanceManager,
            bookmarkPersister,
            variablePersistenceManager,
            new RecordingWorkflowCommitTransaction(),
            notificationBuffer,
            notificationSender,
            activityExecutionLogSink,
            workflowExecutionLogSink);

        return new HandlerFixture
        {
            Registry = registry,
            WorkflowExecutionContext = workflowExecutionContext,
            WorkflowState = new() { Id = workflowExecutionContext.Id },
            WorkflowInstance = new() { Id = workflowExecutionContext.Id },
            WorkflowInstanceManager = workflowInstanceManager,
            Handler = new ExecutionCycleAwareCommitStateHandler(inner)
        };
    }

    private sealed class HandlerFixture
    {
        public required ExecutionCycleRegistry Registry { get; init; }
        public required WorkflowExecutionContext WorkflowExecutionContext { get; init; }
        public required WorkflowState WorkflowState { get; init; }
        public required WorkflowInstance WorkflowInstance { get; init; }
        public required IWorkflowInstanceManager WorkflowInstanceManager { get; init; }
        public required ExecutionCycleAwareCommitStateHandler Handler { get; init; }
    }

    private sealed class RecordingWorkflowCommitTransaction : IWorkflowCommitTransaction
    {
        public Task ExecuteAsync(Func<CancellationToken, Task> operation, CancellationToken cancellationToken = default) =>
            operation(cancellationToken);
    }
}
