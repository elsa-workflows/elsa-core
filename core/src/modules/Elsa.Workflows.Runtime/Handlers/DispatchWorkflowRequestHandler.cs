using Elsa.Common.Multitenancy;
using Elsa.Mediator.Contracts;
using Elsa.Mediator.Models;
using Elsa.Workflows.Management.Exceptions;
using Elsa.Workflows.Models;
using Elsa.Workflows.Runtime.Commands;
using Elsa.Workflows.Runtime.Messages;
using Elsa.Workflows.Runtime.Notifications;
using JetBrains.Annotations;

namespace Elsa.Workflows.Runtime.Handlers;

// ReSharper disable once UnusedType.Global
[UsedImplicitly]
internal class DispatchWorkflowCommandHandler(IStimulusSender stimulusSender, IWorkflowRuntime workflowRuntime, INotificationSender notificationSender, ITenantAccessor tenantAccessor, ITenantExecutionTracker tenantExecutionTracker) :
    ICommandHandler<DispatchTriggerWorkflowsCommand>,
    ICommandHandler<DispatchWorkflowDefinitionCommand>,
    ICommandHandler<DispatchWorkflowInstanceCommand>,
    ICommandHandler<DispatchResumeWorkflowsCommand>
{
    public virtual async Task<Unit> HandleAsync(DispatchTriggerWorkflowsCommand command, CancellationToken cancellationToken)
    {
        ReleaseQueueSlot();
        var activityTypeName = command.ActivityTypeName;
        var stimulus = command.Stimulus;
        var metadata = new StimulusMetadata
        {
            CorrelationId = command.CorrelationId,
            ActivityInstanceId = command.ActivityInstanceId,
            WorkflowInstanceId = command.WorkflowInstanceId,
            Input = command.Input,
            Properties = command.Properties,
        };
        await stimulusSender.SendAsync(activityTypeName, stimulus, metadata, cancellationToken);

        return Unit.Instance;
    }

    public virtual async Task<Unit> HandleAsync(DispatchWorkflowDefinitionCommand command, CancellationToken cancellationToken)
    {
        ReleaseQueueSlot();
        var client = await workflowRuntime.CreateClientAsync(command.InstanceId, cancellationToken);

        if (command.SkipIfInstanceExists && !string.IsNullOrWhiteSpace(command.InstanceId) && await client.InstanceExistsAsync(cancellationToken))
            return Unit.Instance;

        var properties = DispatchWorkflowActivationDeniedRoute.SanitizeAndRead(command.Properties, out var denialRoute);

        var createRequest = new CreateAndRunWorkflowInstanceRequest
        {
            WorkflowDefinitionHandle = WorkflowDefinitionHandle.ByDefinitionVersionId(command.DefinitionVersionId),
            CorrelationId = command.CorrelationId,
            Input = command.Input,
            Properties = properties,
            ParentId = command.ParentWorkflowInstanceId,
            TriggerActivityId = command.TriggerActivityId,
            SchedulingActivityExecutionId = command.SchedulingActivityExecutionId,
            SchedulingWorkflowInstanceId = command.SchedulingWorkflowInstanceId,
            SchedulingCallStackDepth = command.SchedulingCallStackDepth
        };
        RunWorkflowInstanceResponse response;
        try
        {
            response = await client.CreateAndRunInstanceAsync(createRequest, cancellationToken);
        }
        catch (WorkflowInstanceAlreadyExistsException) when (command.SkipIfInstanceExists)
        {
            // Another worker may have inserted the same outbox start after the preliminary check.
            return Unit.Instance;
        }
        if (response.CannotStart &&
            denialRoute is { } route &&
            !string.IsNullOrWhiteSpace(command.ParentWorkflowInstanceId) &&
            !string.IsNullOrWhiteSpace(command.InstanceId))
        {
            await notificationSender.SendAsync(new DispatchWorkflowActivationDenied(command.ParentWorkflowInstanceId, command.InstanceId, route.ActivityTypeName, route.StimulusHash, route.ActivityInstanceId), cancellationToken);
        }

        return Unit.Instance;
    }

    public virtual async Task<Unit> HandleAsync(DispatchWorkflowInstanceCommand command, CancellationToken cancellationToken)
    {
        ReleaseQueueSlot();
        var runRequest = new RunWorkflowInstanceRequest
        {
            BookmarkId = command.BookmarkId,
            ActivityHandle = command.ActivityHandle,
            Input = command.Input,
            Properties = command.Properties
        };
        var client = await workflowRuntime.CreateClientAsync(command.InstanceId, cancellationToken);
        await client.RunInstanceAsync(runRequest, cancellationToken);

        return Unit.Instance;
    }

    public virtual async Task<Unit> HandleAsync(DispatchResumeWorkflowsCommand command, CancellationToken cancellationToken)
    {
        ReleaseQueueSlot();
        var activityTypeName = command.ActivityTypeName;
        var stimulus = command.Stimulus;
        var metadata = new StimulusMetadata
        {
            CorrelationId = command.CorrelationId,
            WorkflowInstanceId = command.WorkflowInstanceId,
            ActivityInstanceId = command.ActivityInstanceId,
            Properties = command.Properties,
            Input = command.Input
        };
        await stimulusSender.SendAsync(activityTypeName, stimulus, metadata, cancellationToken);

        return Unit.Instance;
    }

    // The dispatch command has been picked up, so it is no longer queued. Releasing here, rather than when
    // execution starts, also covers commands that end without executing (for example an instance that already
    // exists or a stimulus with no matching bookmark), so queue slots cannot leak. Commands that did not come
    // through the dispatcher simply find nothing to release.
    private void ReleaseQueueSlot() => tenantExecutionTracker.ReleaseQueueSlot(tenantAccessor.TenantId.NormalizeTenantId());
}
