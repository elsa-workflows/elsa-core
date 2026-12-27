using Elsa.Common.Multitenancy;
using Elsa.Extensions;
using Elsa.Mediator.Contracts;
using Elsa.Workflows.Activities;
using Elsa.Workflows.CommitStates;
using Elsa.Workflows.Memory;
using Elsa.Workflows.Models;
using Elsa.Workflows.Notifications;
using Elsa.Workflows.Options;
using Elsa.Workflows.Pipelines.WorkflowExecution;
using Elsa.Workflows.State;
using Elsa.Workflows.Telemetry;
using Microsoft.Extensions.Logging;

namespace Elsa.Workflows;

/// <inheritdoc />
public class WorkflowRunner(
    IServiceProvider serviceProvider,
    IWorkflowExecutionPipeline pipeline,
    IWorkflowStateExtractor workflowStateExtractor,
    IWorkflowBuilderFactory workflowBuilderFactory,
    IWorkflowGraphBuilder workflowGraphBuilder,
    IIdentityGenerator identityGenerator,
    INotificationSender notificationSender,
    ILoggerStateGenerator<WorkflowExecutionContext> loggerStateGenerator,
    ICommitStateHandler commitStateHandler,
    ILogger<WorkflowRunner> logger,
    ITenantAccessor? tenantAccessor = null)
    : IWorkflowRunner
{
    /// <summary>
    /// Marker set by the tenant execution-time limit middleware on an inline child whose caller token
    /// was cancelled by the parent execution's timeout, so the runner commits its cancelled state.
    /// Removed before the state is extracted, so it is never persisted.
    /// </summary>
    public const string TenantTimeoutCancelledProperty = "__elsa.internal.tenant-timeout-cancelled";

    /// <summary>
    /// Initializes a new instance of the <see cref="WorkflowRunner"/> class without a tenant accessor.
    /// </summary>
    /// <remarks>
    /// Keeps the original ten-parameter constructor for consumers compiled against an earlier assembly.
    /// </remarks>
    public WorkflowRunner(
        IServiceProvider serviceProvider,
        IWorkflowExecutionPipeline pipeline,
        IWorkflowStateExtractor workflowStateExtractor,
        IWorkflowBuilderFactory workflowBuilderFactory,
        IWorkflowGraphBuilder workflowGraphBuilder,
        IIdentityGenerator identityGenerator,
        INotificationSender notificationSender,
        ILoggerStateGenerator<WorkflowExecutionContext> loggerStateGenerator,
        ICommitStateHandler commitStateHandler,
        ILogger<WorkflowRunner> logger)
        : this(
            serviceProvider,
            pipeline,
            workflowStateExtractor,
            workflowBuilderFactory,
            workflowGraphBuilder,
            identityGenerator,
            notificationSender,
            loggerStateGenerator,
            commitStateHandler,
            logger,
            null)
    {
    }

    /// <inheritdoc />
    public async Task<RunWorkflowResult> RunAsync(IActivity activity, RunWorkflowOptions? options = null, CancellationToken cancellationToken = default)
    {
        await PreflightAsync(options?.WorkflowInstanceId, cancellationToken);
        var workflow = Workflow.FromActivity(activity);
        var workflowGraph = await workflowGraphBuilder.BuildAsync(workflow, cancellationToken);
        return await RunAsync(workflowGraph, options, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<RunWorkflowResult> RunAsync(IWorkflow workflow, RunWorkflowOptions? options = null, CancellationToken cancellationToken = default)
    {
        await PreflightAsync(options?.WorkflowInstanceId, cancellationToken);
        var builder = workflowBuilderFactory.CreateBuilder();
        var workflowDefinition = await builder.BuildWorkflowAsync(workflow, cancellationToken);
        return await RunAsync(workflowDefinition, options, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<RunWorkflowResult<TResult>> RunAsync<TResult>(WorkflowBase<TResult> workflow, RunWorkflowOptions? options = null, CancellationToken cancellationToken = default)
    {
        var result = await RunAsync((IWorkflow)workflow, options, cancellationToken);
        return new(result.WorkflowExecutionContext, result.WorkflowState, result.Workflow, (TResult)result.Result!, result.Journal);
    }

    /// <inheritdoc />
    public async Task<RunWorkflowResult> RunAsync<T>(RunWorkflowOptions? options = null, CancellationToken cancellationToken = default) where T : IWorkflow, new()
    {
        await PreflightAsync(options?.WorkflowInstanceId, cancellationToken);
        var builder = workflowBuilderFactory.CreateBuilder();
        var workflowDefinition = await builder.BuildWorkflowAsync<T>(cancellationToken);
        return await RunAsync(workflowDefinition, options, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<TResult> RunAsync<T, TResult>(RunWorkflowOptions? options = null, CancellationToken cancellationToken = default) where T : WorkflowBase<TResult>, new()
    {
        await PreflightAsync(options?.WorkflowInstanceId, cancellationToken);
        var builder = workflowBuilderFactory.CreateBuilder();
        var workflow = await builder.BuildWorkflowAsync<T>(cancellationToken);
        var result = await RunAsync(workflow, options, cancellationToken);
        return (TResult)result.Result!;
    }

    /// <inheritdoc />
    public async Task<RunWorkflowResult> RunAsync(WorkflowGraph workflowGraph, RunWorkflowOptions? options = null, CancellationToken cancellationToken = default)
    {
        // Set up a workflow execution context.
        var instanceId = options?.WorkflowInstanceId ?? identityGenerator.GenerateId();
        await PreflightAsync(instanceId, cancellationToken);
        var input = options?.Input;
        var properties = options?.Properties;
        var correlationId = options?.CorrelationId;
        var triggerActivityId = options?.TriggerActivityId;
        var parentWorkflowInstanceId = options?.ParentWorkflowInstanceId;
        var workflowExecutionContext = await WorkflowExecutionContext.CreateAsync(
            serviceProvider,
            workflowGraph,
            instanceId,
            correlationId,
            parentWorkflowInstanceId,
            input,
            properties,
            null,
            triggerActivityId,
            cancellationToken);
        // This overload always starts a new instance, which belongs to the tenant that creates it.
        workflowExecutionContext.TenantId = tenantAccessor?.TenantId;

        // Schedule the first activity.
        workflowExecutionContext.ScheduleWorkflow(
            schedulingActivityExecutionId: options?.SchedulingActivityExecutionId,
            schedulingWorkflowInstanceId: options?.SchedulingWorkflowInstanceId,
            schedulingCallStackDepth: options?.SchedulingCallStackDepth);

        return await RunAsync(workflowExecutionContext, options?.RequireNewInstance == true);
    }

    /// <inheritdoc />
    public async Task<RunWorkflowResult> RunAsync(Workflow workflow, RunWorkflowOptions? options = null, CancellationToken cancellationToken = default)
    {
        await PreflightAsync(options?.WorkflowInstanceId, cancellationToken);
        var workflowGraph = await workflowGraphBuilder.BuildAsync(workflow, cancellationToken);
        return await RunAsync(workflowGraph, options, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<RunWorkflowResult> RunAsync(Workflow workflow, WorkflowState workflowState, RunWorkflowOptions? options = null, CancellationToken cancellationToken = default)
    {
        await PreflightAsync(workflowState.Id, cancellationToken);
        var workflowGraph = await workflowGraphBuilder.BuildAsync(workflow, cancellationToken);
        return await RunAsync(workflowGraph, workflowState, options, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<RunWorkflowResult> RunAsync(WorkflowGraph workflowGraph, WorkflowState workflowState, RunWorkflowOptions? options = null, CancellationToken cancellationToken = default)
    {
        await PreflightAsync(workflowState.Id, cancellationToken);
        // Create a workflow execution context.
        var input = options?.Input;
        var variables = options?.Variables;
        var properties = options?.Properties;
        var correlationId = options?.CorrelationId ?? workflowState.CorrelationId;
        var triggerActivityId = options?.TriggerActivityId;
        var parentWorkflowInstanceId = options?.ParentWorkflowInstanceId;
        var workflowExecutionContext = await WorkflowExecutionContext.CreateAsync(
            serviceProvider,
            workflowGraph,
            workflowState,
            correlationId,
            parentWorkflowInstanceId,
            input,
            properties,
            null,
            triggerActivityId,
            cancellationToken);
        // A new instance belongs to the tenant that creates it; a resumed instance keeps the
        // tenant carried by its state, restored by the state extractor above.
        if (options?.RequireNewInstance == true)
            workflowExecutionContext.TenantId = tenantAccessor?.TenantId;

        var bookmarkId = options?.BookmarkId;
        var activityHandle = options?.ActivityHandle;

        if (!string.IsNullOrEmpty(bookmarkId))
        {
            var bookmark = workflowState.Bookmarks.FirstOrDefault(x => x.Id == bookmarkId);

            if (bookmark != null)
                workflowExecutionContext.ScheduleBookmark(bookmark);
        }
        else if (activityHandle != null)
        {
            if (!string.IsNullOrEmpty(activityHandle.ActivityInstanceId))
            {
                var activityExecutionContext = workflowExecutionContext.ActivityExecutionContexts.FirstOrDefault(x => x.Id == activityHandle.ActivityInstanceId)
                                               ?? throw new("No activity execution context found with the specified ID.");
                workflowExecutionContext.ScheduleActivityExecutionContext(activityExecutionContext);
            }
            else
            {
                var activity = workflowExecutionContext.FindActivity(activityHandle);
                if (activity != null) workflowExecutionContext.ScheduleActivity(activity);
            }
        }
        else
        {
            // Re-run activities that were interrupted while executing, next to any restored work items.
            // Skip a context that already has a restored work item, so it doesn't run twice.
            var interruptedActivityExecutionContexts = workflowExecutionContext.ActivityExecutionContexts
                .Where(x => x.IsExecuting && !workflowExecutionContext.Scheduler.Any(workItem => workItem.ExistingActivityExecutionContext == x))
                .ToList();

            foreach (var interruptedActivityExecutionContext in interruptedActivityExecutionContexts)
            {
                // Owned by its parent, like the original work item, so that the parent (e.g. a flowchart) doesn't complete before it has run.
                var workItem = workflowExecutionContext.ScheduleActivityExecutionContext(interruptedActivityExecutionContext);
                workItem.Owner = interruptedActivityExecutionContext.ParentActivityExecutionContext;
            }

            // Only a fresh instance starts from the root: nothing is scheduled and no activity has run yet.
            if (!workflowExecutionContext.Scheduler.HasAny && workflowExecutionContext.ActivityExecutionContexts.Count == 0)
            {
                var vars = variables?.Select(x => new Variable(x.Key, x.Value)).ToList();
                var schedulingActivityExecutionId = options?.SchedulingActivityExecutionId;
                var schedulingWorkflowInstanceId = options?.SchedulingWorkflowInstanceId;
                var schedulingCallStackDepth = options?.SchedulingCallStackDepth;

                workflowExecutionContext.ScheduleWorkflow(
                    variables: vars,
                    schedulingActivityExecutionId: schedulingActivityExecutionId,
                    schedulingWorkflowInstanceId: schedulingWorkflowInstanceId,
                    schedulingCallStackDepth: schedulingCallStackDepth);
            }
        }

        // Set variables, if any.
        if (variables != null)
        {
            var rootContext = workflowExecutionContext.ActivityExecutionContexts.FirstOrDefault(x => x.ParentActivityExecutionContext == null);

            if (rootContext != null)
            {
                foreach (var variable in variables)
                    rootContext.SetDynamicVariable(variable.Key, variable.Value);
            }
        }

        return await RunAsync(workflowExecutionContext, options?.RequireNewInstance == true);
    }

    /// <inheritdoc />
    public Task<RunWorkflowResult> RunAsync(WorkflowExecutionContext workflowExecutionContext) =>
        RunAsync(workflowExecutionContext, requireNewInstance: false);

    private async Task<RunWorkflowResult> RunAsync(WorkflowExecutionContext workflowExecutionContext, bool requireNewInstance)
    {
        var guard = serviceProvider.GetService(typeof(IWorkflowExecutionGuard)) as IWorkflowExecutionGuard ?? workflowExecutionContext.GetService<IWorkflowExecutionGuard>();
        IWorkflowExecutionAuthorization? authorization = null;
        if (guard != null)
        {
            if (pipeline.GetType() != typeof(WorkflowExecutionPipeline))
            {
                await guard.DemandUnownedAsync(workflowExecutionContext.Id, workflowExecutionContext.CancellationToken);
            }
            else
            {
                authorization = await guard.AuthorizeAsync(workflowExecutionContext, WorkflowExecutionEntryPoint.Runner);
            }
        }

        (Action Validate, WorkflowMiddlewareDelegate Execute)? authorizedInvocation = authorization != null
            ? ((WorkflowExecutionPipeline)pipeline).CaptureAuthorizedInvocation()
            : null;
        using var executionScope = WorkflowExecutionScope.Begin(workflowExecutionContext);
        var loggerState = loggerStateGenerator.GenerateLoggerState(workflowExecutionContext);
        using var loggingScope = logger.BeginScope(loggerState);
        var workflow = workflowExecutionContext.Workflow;
        var cancellationToken = workflowExecutionContext.CancellationToken;

        // Admission is decided before a new instance is persisted, so a rejected start leaves no row
        // behind that could run later or block a retry with the same instance ID. The lease is held for
        // the whole execution and released when this method returns or throws.
        var admission = serviceProvider.GetService(typeof(IWorkflowExecutionAdmission)) as IWorkflowExecutionAdmission
                        ?? workflowExecutionContext.GetService<IWorkflowExecutionAdmission>();
        using var admissionLease = admission?.Acquire(workflowExecutionContext);

        if (requireNewInstance)
        {
            if (workflowExecutionContext.SubStatus != WorkflowSubStatus.Pending)
                throw new InvalidOperationException("Only a pending workflow instance can be created.");

            var startPersistence = workflowExecutionContext.GetRequiredService<IWorkflowStartPersistence>();
            await startPersistence.CreateAsync(workflowExecutionContext, cancellationToken);
        }

        await notificationSender.SendAsync(new WorkflowExecuting(workflow, workflowExecutionContext), cancellationToken);

        // If the status is Pending, it means the workflow is started for the first time.
        var isStarting = workflowExecutionContext.SubStatus == WorkflowSubStatus.Pending;
        if (isStarting)
        {
            workflowExecutionContext.TransitionTo(WorkflowSubStatus.Executing);
            await notificationSender.SendAsync(new WorkflowStarted(workflow, workflowExecutionContext), cancellationToken);
        }

        // Authority denial is not a business workflow fault. Keep these checks outside the
        // execution catch/telemetry, after callbacks and before any middleware entry.
        if (authorization != null)
        {
            authorizedInvocation!.Value.Validate();
            await authorization.RevalidateAsync(cancellationToken);
            authorizedInvocation!.Value.Validate();
        }

        var telemetryScope = WorkflowInstrumentation.StartWorkflow(workflowExecutionContext, isStarting);
        Exception? workflowExecutionException = null;

        try
        {
            if (authorization != null)
            {
                using var authorizedPhase = WorkflowExecutionPhase.Enter(workflowExecutionContext);
                await authorizedInvocation!.Value.Execute(workflowExecutionContext);
            }
            else
            {
                await pipeline.ExecuteAsync(workflowExecutionContext);
            }
        }
        catch (WorkflowPipelineChangedException)
        {
            // A concurrent reconfiguration at the final dispatch boundary is still an
            // admission denial, not an activity exception or persisted workflow fault.
            throw;
        }
        catch (Exception e)
        {
            if (e is not OperationCanceledException)
                workflowExecutionContext.Exception ??= e;

            workflowExecutionException = e;
            throw;
        }
        finally
        {
            WorkflowInstrumentation.StopWorkflow(telemetryScope, workflowExecutionContext, workflowExecutionException);
        }

        // An inline child cancelled by its parent execution's tenant timeout has a cancelled caller
        // token (the parent's execution token), but its cancelled state must still be committed or the
        // child row stays non-terminal in its start snapshot. Genuine caller cancellation has no marker
        // and keeps the no-commit rule.
        var timeoutCancelled = workflowExecutionContext.Properties.Remove(TenantTimeoutCancelledProperty);
        var commitToken = timeoutCancelled ? CancellationToken.None : cancellationToken;
        var workflowState = workflowStateExtractor.Extract(workflowExecutionContext);

        if (workflowState.Status == WorkflowStatus.Finished)
        {
            await notificationSender.SendAsync(new WorkflowFinished(workflow, workflowState, workflowExecutionContext), commitToken);
        }

        var result = workflow.ResultVariable?.Get(workflowExecutionContext.MemoryRegister);
        var workflowExecutionLogEntries = workflowExecutionContext.ExecutionLog.ToList();
        var activityExecutionContexts = workflowExecutionContext.ActivityExecutionContexts.ToList();
        var journal = new Journal(workflowExecutionLogEntries, activityExecutionContexts);
        await notificationSender.SendAsync(new WorkflowExecuted(workflow, workflowState, workflowExecutionContext), commitToken);
        await commitStateHandler.CommitAsync(workflowExecutionContext, workflowState, commitToken);
        return new(workflowExecutionContext, workflowState, workflowExecutionContext.Workflow, result, journal);
    }
    private async ValueTask PreflightAsync(string? instanceId, CancellationToken cancellationToken)
    {
        if (instanceId != null && serviceProvider.GetService(typeof(IWorkflowExecutionGuard)) is IWorkflowExecutionGuard guard)
        {
            await guard.DemandUnownedAsync(instanceId, cancellationToken);
        }
    }
}
