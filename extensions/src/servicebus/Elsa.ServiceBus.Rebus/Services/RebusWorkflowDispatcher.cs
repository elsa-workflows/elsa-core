using Elsa.ServiceBus.Rebus.Messages;
using Elsa.Workflows;
using Elsa.Workflows.Activities;
using Elsa.Workflows.Management;
using Elsa.Workflows.Management.Options;
using Elsa.Workflows.Runtime;
using Elsa.Workflows.Runtime.Entities;
using Elsa.Workflows.Runtime.Filters;
using Elsa.Workflows.Runtime.Requests;
using Elsa.Workflows.Runtime.Responses;
using Microsoft.Extensions.Logging;
using Rebus.Bus;

namespace Elsa.ServiceBus.Rebus.Services;

/// <summary>
/// Implements <see cref="IWorkflowDispatcher"/> on the shell's Rebus work bus, so exactly one instance of the shell runs each
/// dispatched workflow.
/// </summary>
/// <remarks>
/// A port of the MassTransit workflow dispatcher. The workflow instance of a definition or trigger dispatch is created and
/// committed here, before the message is sent, and the handler runs it only while it is still pending. Every dispatch goes to
/// the work queue: <see cref="DispatchWorkflowOptions.Channel"/> does not select a separate queue.
/// </remarks>
public class RebusWorkflowDispatcher(
    IBus workBus,
    IPayloadSerializer payloadSerializer,
    IWorkflowDefinitionService workflowDefinitionService,
    IWorkflowInstanceManager workflowInstanceManager,
    IStimulusHasher stimulusHasher,
    ITriggerStore triggerStore,
    IBookmarkStore bookmarkStore,
    ILogger<RebusWorkflowDispatcher> logger)
    : IWorkflowDispatcher
{
    /// <inheritdoc />
    public async Task<DispatchWorkflowResponse> DispatchAsync(DispatchWorkflowDefinitionRequest request, DispatchWorkflowOptions? options = null, CancellationToken cancellationToken = default)
    {
        var workflowGraph = await workflowDefinitionService.FindWorkflowGraphAsync(request.DefinitionVersionId, cancellationToken);

        if (workflowGraph == null)
            throw new($"Workflow definition version with ID '{request.DefinitionVersionId}' not found");

        // Each durable outbox row owns exactly one pending start. A transient send failure
        // can retry that start, but an unrelated instance at the same key cannot be used.
        var deliveryId = request.StartDeliveryId ?? Guid.NewGuid().ToString("N");

        if (request.SkipIfInstanceExists && !string.IsNullOrWhiteSpace(request.InstanceId))
        {
            var existing = await workflowInstanceManager.FindByIdAsync(request.InstanceId, cancellationToken);
            if (existing != null)
            {
                if (existing.SubStatus == WorkflowSubStatus.Pending &&
                    existing.DefinitionVersionId == request.DefinitionVersionId &&
                    WorkflowStartDelivery.Matches(existing.WorkflowState, deliveryId))
                {
                    existing.WorkflowState.Properties.TryGetValue(WorkflowStartDelivery.TriggerActivityProperty, out var trigger);
                    await SendDispatchExistingInstanceAsync(existing.Id, trigger as string, deliveryId, cancellationToken);
                }

                return DispatchWorkflowResponse.Success();
            }
        }

        var workflowInstanceOptions = new WorkflowInstanceOptions
        {
            WorkflowInstanceId = request.InstanceId,
            ParentWorkflowInstanceId = request.ParentWorkflowInstanceId,
            Input = request.Input,
            Properties = request.Properties,
            CorrelationId = request.CorrelationId
        };

        await DispatchWorkflowAsync(workflowGraph.Workflow, workflowInstanceOptions, request.TriggerActivityId, options, cancellationToken, deliveryId);
        return DispatchWorkflowResponse.Success();
    }

    /// <inheritdoc />
    public async Task<DispatchWorkflowResponse> DispatchAsync(DispatchWorkflowInstanceRequest request, DispatchWorkflowOptions? options = null, CancellationToken cancellationToken = default)
    {
        var forwarded = new DispatchWorkflowInstanceRequest(request.InstanceId)
        {
            BookmarkId = request.BookmarkId,
            ActivityHandle = request.ActivityHandle,
            CorrelationId = request.CorrelationId,
            Input = request.Input,
            Properties = request.Properties
        };

        // The payload serializer keeps the types of the input and property values, which the bus serializer does not.
        await workBus.SendLocal(new DispatchWorkflowInstanceMessage(payloadSerializer.Serialize(forwarded))).WaitAsync(cancellationToken);
        return DispatchWorkflowResponse.Success();
    }

    /// <inheritdoc />
    public async Task<DispatchWorkflowResponse> DispatchAsync(DispatchTriggerWorkflowsRequest request, DispatchWorkflowOptions? options = null, CancellationToken cancellationToken = default)
    {
        await DispatchTriggersAsync(request, options, cancellationToken);
        await DispatchBookmarksAsync(request, options, cancellationToken);
        return DispatchWorkflowResponse.Success();
    }

    /// <inheritdoc />
    public async Task<DispatchWorkflowResponse> DispatchAsync(DispatchResumeWorkflowsRequest request, DispatchWorkflowOptions? options = null, CancellationToken cancellationToken = default)
    {
        var hash = stimulusHasher.Hash(request.ActivityTypeName, request.BookmarkPayload, request.ActivityInstanceId);
        var correlationId = request.CorrelationId;
        var workflowInstanceId = request.WorkflowInstanceId;
        var activityInstanceId = request.ActivityInstanceId;
        var filter = new BookmarkFilter
        {
            Hash = hash,
            CorrelationId = correlationId,
            WorkflowInstanceId = workflowInstanceId,
            ActivityInstanceId = activityInstanceId
        };
        var bookmarks = await bookmarkStore.FindManyAsync(filter, cancellationToken);
        await DispatchBookmarksAsync(bookmarks, request.Input, null, options, cancellationToken);
        return DispatchWorkflowResponse.Success();
    }

    private async Task DispatchTriggersAsync(DispatchTriggerWorkflowsRequest request, DispatchWorkflowOptions? options = null, CancellationToken cancellationToken = default)
    {
        var triggerHash = stimulusHasher.Hash(request.ActivityTypeName, request.BookmarkPayload);
        var triggerFilter = new TriggerFilter
        {
            Hash = triggerHash
        };
        var triggers = (await triggerStore.FindManyAsync(triggerFilter, cancellationToken)).ToList();

        foreach (var trigger in triggers)
        {
            var workflowGraph = await workflowDefinitionService.FindWorkflowGraphAsync(trigger.WorkflowDefinitionVersionId, cancellationToken);

            if (workflowGraph == null)
            {
                logger.LogWarning("Workflow definition with ID '{WorkflowDefinitionId}' not found", trigger.WorkflowDefinitionVersionId);
                continue;
            }

            var workflowInstanceOptions = new WorkflowInstanceOptions
            {
                WorkflowInstanceId = request.WorkflowInstanceId,
                Input = request.Input,
                Properties = TriggerWorkflowProperties.WithStimulusHash(request.Properties, trigger.Hash),
                CorrelationId = request.CorrelationId
            };

            await DispatchWorkflowAsync(workflowGraph.Workflow, workflowInstanceOptions, trigger.ActivityId, options, cancellationToken);
        }
    }

    private async Task DispatchWorkflowAsync(Workflow workflow, WorkflowInstanceOptions workflowInstanceOptions, string? triggerActivityId,
        DispatchWorkflowOptions? options, CancellationToken cancellationToken, string? deliveryId = null)
    {
        deliveryId ??= Guid.NewGuid().ToString("N");
        var properties = workflowInstanceOptions.Properties != null
            ? new Dictionary<string, object>(workflowInstanceOptions.Properties)
            : new Dictionary<string, object>();
        properties[WorkflowStartDelivery.IdProperty] = deliveryId;
        properties.Remove(WorkflowStartDelivery.TriggerActivityProperty);
        if (triggerActivityId != null)
            properties[WorkflowStartDelivery.TriggerActivityProperty] = triggerActivityId;

        workflowInstanceOptions.Properties = properties;
        var workflowInstance = await workflowInstanceManager.CreateAndCommitWorkflowInstanceAsync(workflow, workflowInstanceOptions, cancellationToken);
        await SendDispatchExistingInstanceAsync(workflowInstance.Id, triggerActivityId, deliveryId, cancellationToken);
    }

    private async Task SendDispatchExistingInstanceAsync(string instanceId, string? triggerActivityId, string deliveryId, CancellationToken cancellationToken)
    {
        var message = new DispatchPendingWorkflowInstanceMessage(instanceId, triggerActivityId, deliveryId);
        await workBus.SendLocal(message).WaitAsync(cancellationToken);
    }

    private async Task DispatchBookmarksAsync(DispatchTriggerWorkflowsRequest request, DispatchWorkflowOptions? options = null, CancellationToken cancellationToken = default)
    {
        var correlationId = request.CorrelationId;
        var workflowInstanceId = request.WorkflowInstanceId;
        var activityInstanceId = request.ActivityInstanceId;
        var bookmarkHash = stimulusHasher.Hash(request.ActivityTypeName, request.BookmarkPayload, activityInstanceId);

        var filter = new BookmarkFilter
        {
            Hash = bookmarkHash,
            CorrelationId = correlationId,
            WorkflowInstanceId = workflowInstanceId,
            ActivityInstanceId = activityInstanceId
        };
        var bookmarks = (await bookmarkStore.FindManyAsync(filter, cancellationToken)).ToList();

        await DispatchBookmarksAsync(bookmarks, request.Input, request.Properties, options, cancellationToken);
    }

    private async Task DispatchBookmarksAsync(IEnumerable<StoredBookmark> bookmarks, IDictionary<string, object>? input, IDictionary<string, object>? properties, DispatchWorkflowOptions? options, CancellationToken cancellationToken)
    {
        foreach (var bookmark in bookmarks)
        {
            var workflowInstanceId = bookmark.WorkflowInstanceId;

            var dispatchInstanceRequest = new DispatchWorkflowInstanceRequest(workflowInstanceId)
            {
                BookmarkId = bookmark.Id,
                CorrelationId = bookmark.CorrelationId,
                Input = input,
                Properties = properties
            };
            await DispatchAsync(dispatchInstanceRequest, options, cancellationToken);
        }
    }
}
