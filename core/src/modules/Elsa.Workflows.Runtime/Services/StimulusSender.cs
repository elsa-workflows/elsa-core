using Elsa.Common.Multitenancy;
using Elsa.Workflows.Exceptions;
using Elsa.Workflows.Runtime.Commands;
using Elsa.Workflows.Runtime.Filters;
using Elsa.Workflows.Runtime.Messages;
using Elsa.Workflows.Runtime.Results;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Open.Linq.AsyncExtensions;

namespace Elsa.Workflows.Runtime;

/// <inheritdoc />
public class StimulusSender(
    IStimulusHasher stimulusHasher,
    ITriggerBoundWorkflowService triggerBoundWorkflowService,
    IWorkflowResumer workflowResumer,
    IBookmarkQueue bookmarkQueue,
    ITriggerInvoker triggerInvoker,
    ILogger<StimulusSender> logger,
    ITenantAccessor? tenantAccessor = null,
    ITenantExecutionTracker? tenantExecutionTracker = null,
    IServiceScopeFactory? serviceScopeFactory = null,
    TimeProvider? timeProvider = null) : IStimulusSender
{
    /// <summary>Preserves the original public constructor for compiled consumers.</summary>
    public StimulusSender(
        IStimulusHasher stimulusHasher,
        ITriggerBoundWorkflowService triggerBoundWorkflowService,
        IWorkflowResumer workflowResumer,
        IBookmarkQueue bookmarkQueue,
        ITriggerInvoker triggerInvoker,
        ILogger<StimulusSender> logger)
        : this(stimulusHasher, triggerBoundWorkflowService, workflowResumer, bookmarkQueue, triggerInvoker, logger, null, null, null, null)
    {
    }

    /// <inheritdoc />
    public Task<SendStimulusResult> SendAsync(string activityTypeName, object stimulus, StimulusMetadata? metadata = null, CancellationToken cancellationToken = default)
    {
        var stimulusHash = stimulusHasher.Hash(activityTypeName, stimulus, metadata?.ActivityInstanceId);
        return SendAsync(stimulusHash, metadata, activityTypeName, cancellationToken);
    }

    /// <inheritdoc />
    public Task<SendStimulusResult> SendAsync(string stimulusHash, StimulusMetadata? metadata = null, CancellationToken cancellationToken = default)
    {
        return SendAsync(stimulusHash, metadata, activityTypeName: null, cancellationToken);
    }

    private async Task<SendStimulusResult> SendAsync(string stimulusHash, StimulusMetadata? metadata, string? activityTypeName, CancellationToken cancellationToken)
    {
        var responses = new List<RunWorkflowInstanceResponse>();

        if (metadata == null || (metadata.WorkflowInstanceId == null && metadata.BookmarkId == null && metadata.ActivityInstanceId == null))
        {
            var triggered = await TriggerNewWorkflowsAsync(stimulusHash, metadata, cancellationToken);
            responses.AddRange(triggered);
        }

        var resumed = await ResumeExistingWorkflowsAsync(stimulusHash, metadata, activityTypeName, cancellationToken);
        responses.AddRange(resumed);
        return new(responses);
    }

    private async Task<ICollection<RunWorkflowInstanceResponse>> TriggerNewWorkflowsAsync(string stimulusHash, StimulusMetadata? metadata = null, CancellationToken cancellationToken = default)
    {
        var triggerBoundWorkflows = await triggerBoundWorkflowService.FindManyAsync(stimulusHash, cancellationToken).ToList();
        var correlationId = metadata?.CorrelationId;
        var input = metadata?.Input;
        var properties = metadata?.Properties;
        var parentId = metadata?.ParentWorkflowInstanceId;
        var responses = new List<RunWorkflowInstanceResponse>();

        foreach (var triggerBoundWorkflow in triggerBoundWorkflows)
        {
            var workflowGraph = triggerBoundWorkflow.WorkflowGraph;
            var workflow = workflowGraph.Workflow;

            foreach (var trigger in triggerBoundWorkflow.Triggers)
            {
                var triggerRequest = new InvokeTriggerRequest
                {
                    CorrelationId = correlationId,
                    Workflow = workflow,
                    ActivityId = trigger.ActivityId,
                    Input = input,
                    // Tells the started workflow which of its trigger activity's stored triggers matched. Each request
                    // gets its own copy, so the caller's dictionary is never written to.
                    Properties = TriggerWorkflowProperties.WithStimulusHash(properties, trigger.Hash),
                    ParentWorkflowInstanceId = parentId
                };

                StartWorkflowResponse response;
                try
                {
                    response = await triggerInvoker.InvokeAsync(triggerRequest, cancellationToken);
                }
                catch (FaultException e) when (e.Code == RuntimeFaultCodes.TenantExecutionLimitExceeded && tenantAccessor != null && tenantExecutionTracker != null && serviceScopeFactory != null)
                {
                    // Defer only this trigger's start and keep going with the rest of the fan-out:
                    // replaying the whole stimulus would start the earlier matches a second time, and
                    // dropping this one would silently lose an accepted event. Admission rejected the
                    // start before anything was persisted, so the deferred command creates it later
                    // under a stable instance ID.
                    var tenantId = tenantAccessor.TenantId.NormalizeTenantId();
                    var instanceId = Guid.NewGuid().ToString("N");
                    logger.LogDebug(e, "Tenant {TenantId} is at its concurrency limit; deferring start of workflow definition {WorkflowDefinitionId} as instance {WorkflowInstanceId}", tenantId, workflow.Identity.DefinitionId, instanceId);
                    TenantLimitDeferredDispatch.Defer(
                        new DispatchWorkflowDefinitionCommand(workflow.Identity.Id)
                        {
                            InstanceId = instanceId,
                            SkipIfInstanceExists = true,
                            CorrelationId = correlationId,
                            Input = input,
                            Properties = triggerRequest.Properties,
                            ParentWorkflowInstanceId = parentId,
                            TriggerActivityId = trigger.ActivityId
                        },
                        tenantId, serviceScopeFactory, tenantExecutionTracker, logger, timeProvider ?? TimeProvider.System);
                    responses.Add(new RunWorkflowInstanceResponse
                    {
                        WorkflowInstanceId = instanceId,
                        Status = WorkflowStatus.Running,
                        SubStatus = WorkflowSubStatus.Pending
                    });
                    continue;
                }

                if (response.CannotStart)
                {
                    logger.LogWarning("Workflow activation strategy disallowed starting workflow {WorkflowDefinitionId}", workflow.Identity.DefinitionId);
                    continue;
                }

                responses.Add(response.ToRunWorkflowInstanceResponse());
            }
        }

        return responses;
    }

    private async Task<ICollection<RunWorkflowInstanceResponse>> ResumeExistingWorkflowsAsync(string stimulusHash, StimulusMetadata? metadata, string? activityTypeName, CancellationToken cancellationToken)
    {
        var input = metadata?.Input;
        var properties = metadata?.Properties;

        var bookmarkFilter = new BookmarkFilter
        {
            Hash = stimulusHash,
            CorrelationId = metadata?.CorrelationId,
            WorkflowInstanceId = metadata?.WorkflowInstanceId,
            ActivityInstanceId = metadata?.ActivityInstanceId,
            BookmarkId = metadata?.BookmarkId
        };
        var responses = (await workflowResumer.ResumeAsync(bookmarkFilter, new()
        {
            Input = input,
            Properties = properties
        }, cancellationToken)).ToList();

        if (responses.Count > 0)
        {
            logger.LogDebug("Successfully resumed {WorkflowCount} workflow instances using stimulus {StimulusHash}", responses.Count, stimulusHash);
            return responses;
        }

        // If no bookmarks were matched, enqueue the request in case a matching bookmark is created in the near future.
        var workflowInstanceId = metadata?.WorkflowInstanceId;

        var bookmarkQueueItem = new NewBookmarkQueueItem
        {
            WorkflowInstanceId = workflowInstanceId,
            BookmarkId = metadata?.BookmarkId,
            CorrelationId = metadata?.CorrelationId,
            StimulusHash = stimulusHash,
            ActivityInstanceId = metadata?.ActivityInstanceId,
            ActivityTypeName = activityTypeName,
            Options = new()
            {
                Input = input,
                Properties = properties
            }
        };

        logger.LogDebug("Bookmark queue item enqueued with stimulus: {StimulusHash}", bookmarkQueueItem.StimulusHash);

        await bookmarkQueue.EnqueueAsync(bookmarkQueueItem, cancellationToken);

        return responses;
    }
}