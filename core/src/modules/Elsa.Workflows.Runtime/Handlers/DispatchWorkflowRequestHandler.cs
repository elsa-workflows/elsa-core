using Elsa.Common.Multitenancy;
using Elsa.Mediator;
using Elsa.Mediator.Contracts;
using Elsa.Mediator.Models;
using Elsa.Workflows.Management.Exceptions;
using Elsa.Workflows.Models;
using Elsa.Workflows.Runtime.Commands;
using Elsa.Workflows.Runtime.Messages;
using Elsa.Workflows.Exceptions;
using Elsa.Workflows.Runtime.Notifications;
using Elsa.Tenants.Mediator;
using JetBrains.Annotations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Elsa.Workflows.Runtime.Handlers;

// ReSharper disable once UnusedType.Global
[UsedImplicitly]
internal class DispatchWorkflowCommandHandler(IStimulusSender stimulusSender, IWorkflowRuntime workflowRuntime, INotificationSender notificationSender, ITenantAccessor tenantAccessor, ITenantExecutionTracker tenantExecutionTracker, IServiceScopeFactory serviceScopeFactory, ILogger<DispatchWorkflowCommandHandler> logger, TimeProvider timeProvider) :
    ICommandHandler<DispatchTriggerWorkflowsCommand>,
    ICommandHandler<DispatchWorkflowDefinitionCommand>,
    ICommandHandler<DispatchWorkflowInstanceCommand>,
    ICommandHandler<DispatchResumeWorkflowsCommand>
{
    public virtual Task<Unit> HandleAsync(DispatchTriggerWorkflowsCommand command, CancellationToken cancellationToken) =>
        ExecuteAsync(command, () => HandleCoreAsync(command, cancellationToken));

    private async Task<Unit> HandleCoreAsync(DispatchTriggerWorkflowsCommand command, CancellationToken cancellationToken)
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

    public virtual Task<Unit> HandleAsync(DispatchWorkflowDefinitionCommand command, CancellationToken cancellationToken) =>
        ExecuteAsync(command, () => HandleCoreAsync(command, cancellationToken));

    private async Task<Unit> HandleCoreAsync(DispatchWorkflowDefinitionCommand command, CancellationToken cancellationToken)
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

    public virtual Task<Unit> HandleAsync(DispatchWorkflowInstanceCommand command, CancellationToken cancellationToken) =>
        ExecuteAsync(command, () => HandleCoreAsync(command, cancellationToken));

    private async Task<Unit> HandleCoreAsync(DispatchWorkflowInstanceCommand command, CancellationToken cancellationToken)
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

    public virtual Task<Unit> HandleAsync(DispatchResumeWorkflowsCommand command, CancellationToken cancellationToken) =>
        ExecuteAsync(command, () => HandleCoreAsync(command, cancellationToken));

    private async Task<Unit> HandleCoreAsync(DispatchResumeWorkflowsCommand command, CancellationToken cancellationToken)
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

    /// <summary>
    /// Runs a dispatch command, preserving it when execution is rejected at the tenant concurrency limit: the
    /// request was already accepted (the caller got success), so discarding it would silently drop the event,
    /// resume or start. The command is re-queued in the background after a short delay instead of holding this
    /// worker (or an instance lock) waiting, and retries until a slot frees up. Other faults propagate.
    /// </summary>
    private async Task<Unit> ExecuteAsync<TCommand>(TCommand command, Func<Task<Unit>> handle) where TCommand : ICommand<Unit>
    {
        try
        {
            return await handle();
        }
        catch (FaultException e) when (e.Code == RuntimeFaultCodes.TenantExecutionLimitExceeded)
        {
            var tenantId = tenantAccessor.TenantId.NormalizeTenantId();
            logger.LogDebug(e, "Tenant {TenantId} is at its concurrency limit; re-queuing the accepted dispatch command for a later attempt", tenantId);
            // The re-queued command counts as queued again (bypassing the queue-depth cap: it was already
            // accepted) so its next pickup releases a slot it actually owns.
            tenantExecutionTracker.TryAcquireQueueSlot(tenantId, null);
            _ = RequeueAsync(command, tenantId);
            return Unit.Instance;
        }
    }

    private async Task RequeueAsync<TCommand>(TCommand command, string tenantId) where TCommand : ICommand<Unit>
    {
        try
        {
            await Task.Delay(RequeueDelay, timeProvider);
            using var scope = serviceScopeFactory.CreateScope();
            var commandSender = scope.ServiceProvider.GetRequiredService<ICommandSender>();
            await commandSender.SendAsync(command, CommandStrategy.Background, TenantHeaders.CreateHeaders(tenantId), CancellationToken.None);
        }
        catch (Exception e)
        {
            tenantExecutionTracker.ReleaseQueueSlot(tenantId);
            logger.LogError(e, "Failed to re-queue a dispatch command deferred by the tenant concurrency limit for tenant {TenantId}", tenantId);
        }
    }

    private static readonly TimeSpan RequeueDelay = TimeSpan.FromSeconds(5);

    // The dispatch command has been picked up, so it is no longer queued. Releasing here, rather than when
    // execution starts, also covers commands that end without executing (for example an instance that already
    // exists or a stimulus with no matching bookmark), so queue slots cannot leak. Commands that did not come
    // through the dispatcher simply find nothing to release.
    private void ReleaseQueueSlot() => tenantExecutionTracker.ReleaseQueueSlot(tenantAccessor.TenantId.NormalizeTenantId());
}
