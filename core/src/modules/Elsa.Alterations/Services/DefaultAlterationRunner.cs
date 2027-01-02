using Elsa.Alterations.AlterationTypes;
using Elsa.Alterations.Core.Contracts;
using Elsa.Alterations.Core.Models;
using Elsa.Alterations.Core.Results;
using Elsa.Alterations.Middleware.Workflows;
using Elsa.Common;
using Elsa.Workflows;
using Elsa.Workflows.CommitStates;
using Elsa.Workflows.Management;
using Elsa.Workflows.Pipelines.WorkflowExecution;
using Elsa.Workflows.Runtime;
using Microsoft.Extensions.Logging;

namespace Elsa.Alterations.Services;

/// <inheritdoc />
public class DefaultAlterationRunner(
    IWorkflowRuntime workflowRuntime,
    IWorkflowExecutionPipeline workflowExecutionPipeline,
    IWorkflowDefinitionService workflowDefinitionService,
    IWorkflowStateExtractor workflowStateExtractor,
    ICommitStateHandler commitStateHandler,
    ISystemClock systemClock,
    IServiceProvider serviceProvider,
    IExecutionCycleRegistry? executionCycleRegistry = null)
    : IAlterationRunner
{
    /// <summary>Retains the constructor that does not take an execution-cycle registry.</summary>
    [Obsolete("Use the constructor that accepts IExecutionCycleRegistry.")]
    public DefaultAlterationRunner(
        IWorkflowRuntime workflowRuntime,
        IWorkflowExecutionPipeline workflowExecutionPipeline,
        IWorkflowDefinitionService workflowDefinitionService,
        IWorkflowStateExtractor workflowStateExtractor,
        ICommitStateHandler commitStateHandler,
        ISystemClock systemClock,
        IServiceProvider serviceProvider)
        : this(workflowRuntime, workflowExecutionPipeline, workflowDefinitionService, workflowStateExtractor,
            commitStateHandler, systemClock, serviceProvider, null)
    {
    }

    /// <inheritdoc />
    public async Task<ICollection<RunAlterationsResult>> RunAsync(IEnumerable<string> workflowInstanceIds, IEnumerable<IAlteration> alterations, CancellationToken cancellationToken = default)
    {
        var results = new List<RunAlterationsResult>();
        var alterationList = alterations as ICollection<IAlteration> ?? alterations.ToList();

        foreach (var workflowInstanceId in workflowInstanceIds)
        {
            var result = await RunAsync(workflowInstanceId, alterationList, cancellationToken);
            results.Add(result);
        }

        return results;
    }

    /// <inheritdoc />
    public async Task<RunAlterationsResult> RunAsync(string workflowInstanceId, IEnumerable<IAlteration> alterations, CancellationToken cancellationToken = default)
    {
        if (serviceProvider.GetService(typeof(IWorkflowExecutionGuard)) is IWorkflowExecutionGuard guard)
        {
            await guard.DemandUnownedAsync(workflowInstanceId, cancellationToken);
        }
        var log = new AlterationLog(systemClock);
        var result = new RunAlterationsResult(workflowInstanceId, log);
        var alterationList = alterations as ICollection<IAlteration> ?? alterations.ToList();
        var workflowClient = await workflowRuntime.CreateClientAsync(workflowInstanceId, cancellationToken: cancellationToken);

        var liveCancel = ContainsCancel(alterationList)
            ? await TryCancelLiveExecutionAsync(workflowInstanceId, cancellationToken)
            : LiveCancelResult.None;
        if (liveCancel == LiveCancelResult.Unsettled)
        {
            log.Add("Cancelled the in-flight execution.", LogLevel.Information);
            return result;
        }

        if (liveCancel == LiveCancelResult.Settled)
        {
            var liveState = await workflowClient.ExportStateAsync(cancellationToken);
            if (liveState is { Status: WorkflowStatus.Finished })
            {
                log.Add("Cancelled the in-flight execution.", LogLevel.Information);
                return result;
            }
        }

        // Load workflow instance.
        var workflowState = await workflowClient.ExportStateAsync(cancellationToken);

        if (workflowState == null)
        {
            log.Add($"Workflow instance with ID '{workflowInstanceId}' not found.", LogLevel.Error);
            return result;
        }

        // Load workflow definition.
        var workflowGraph = await workflowDefinitionService.FindWorkflowGraphAsync(workflowState.DefinitionVersionId, cancellationToken);

        if (workflowGraph == null)
        {
            log.Add($"Workflow definition with ID '{workflowState.DefinitionVersionId}' not found.", LogLevel.Error);
            return result;
        }

        // Create workflow execution context.
        var workflowExecutionContext = await WorkflowExecutionContext.CreateAsync(serviceProvider, workflowGraph, workflowState, cancellationToken: cancellationToken);
        using var executionScope = WorkflowExecutionScope.Begin(workflowExecutionContext);
        workflowExecutionContext.TransientProperties.Add(RunAlterationsMiddleware.AlterationsPropertyKey, alterationList);
        workflowExecutionContext.TransientProperties.Add(RunAlterationsMiddleware.AlterationsLogPropertyKey, log);

        // Build a new workflow execution pipeline.
        var pipelineBuilder = new WorkflowExecutionPipelineBuilder(serviceProvider);
        workflowExecutionPipeline.ConfigurePipelineBuilder(pipelineBuilder);

        // Replace the terminal DefaultActivitySchedulerMiddleware with the RunAlterationsMiddleware terminal.
        pipelineBuilder.ReplaceTerminal<RunAlterationsMiddleware>();

        // Build modified pipeline.
        var pipeline = pipelineBuilder.Build();

        // Execute the pipeline.
        await pipeline(workflowExecutionContext);

        // Extract workflow state.
        workflowState = workflowStateExtractor.Extract(workflowExecutionContext);
        
        // Commit workflow state.
        await commitStateHandler.CommitAsync(workflowExecutionContext, workflowState, cancellationToken);

        // Apply updated workflow state.
        // TODO: Importing back into the workflow runtime makes sense, but this also causes another SAVE ction of the workflow instance in the DB, which also happens in the previous step during the commit action.
        // Can we avoid this? Perhaps we need more granular control over when we purge and when we save to DB.
        await workflowClient.ImportStateAsync(workflowState, cancellationToken);

        // Check if the workflow has scheduled work.
        result.WorkflowHasScheduledWork = workflowExecutionContext.Scheduler.HasAny;

        return result;
    }

    private static bool ContainsCancel(IEnumerable<IAlteration> alterations)
    {
        foreach (var alteration in alterations)
        {
            if (alteration is Cancel)
            {
                return true;
            }
        }

        return false;
    }

    private async Task<LiveCancelResult> TryCancelLiveExecutionAsync(string workflowInstanceId, CancellationToken cancellationToken)
    {
        var registry = executionCycleRegistry ?? serviceProvider.GetService(typeof(IExecutionCycleRegistry)) as IExecutionCycleRegistry;
        if (registry is null)
        {
            return LiveCancelResult.None;
        }

        var cancelled = new List<ExecutionCycleHandle>();
        foreach (var cycle in registry.ListActiveCycles())
        {
            if (cycle.WorkflowInstanceId == workflowInstanceId && cycle.TryCancel())
            {
                cancelled.Add(cycle);
            }
        }

        if (cancelled.Count == 0)
        {
            return LiveCancelResult.None;
        }

        foreach (var handle in cancelled)
        {
            try
            {
                await handle.Disposed.WaitAsync(LiveCancelSettleTimeout, cancellationToken);
            }
            catch (TimeoutException)
            {
                return LiveCancelResult.Unsettled;
            }
        }

        return LiveCancelResult.Settled;
    }

    private static readonly TimeSpan LiveCancelSettleTimeout = TimeSpan.FromSeconds(5);

    private enum LiveCancelResult
    {
        None,
        Settled,
        Unsettled
    }
}