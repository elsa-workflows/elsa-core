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
using Elsa.Workflows.Runtime.Services;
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
    LiveExecutionCanceler? liveExecutionCanceler = null)
    : IAlterationRunner
{
    /// <summary>
    /// Retains the constructor that does not take a live-execution canceler.
    /// Callers of this constructor do not stop the in-flight execution cycle (no canceler).
    /// </summary>
    [Obsolete("Use the constructor that accepts LiveExecutionCanceler.")]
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
        var liveSignalled = false;

        try
        {
            if (ContainsCancel(alterationList) && liveExecutionCanceler is not null)
            {
                var liveCancel = await liveExecutionCanceler.SignalAndWaitAsync(workflowInstanceId, cancellationToken);
                if (liveCancel == LiveExecutionCanceler.Outcome.Pending)
                {
                    var names = string.Join(", ", alterationList.Select(alteration => alteration.GetType().Name));
                    log.Add(
                        $"Wait for in-flight execution timed out; alterations were not applied: {names}",
                        LogLevel.Error);
                    return result;
                }

                liveSignalled = liveCancel == LiveExecutionCanceler.Outcome.Completed;
            }

            var workflowState = await workflowClient.ExportStateAsync(cancellationToken);

            if (workflowState == null)
            {
                log.Add($"Workflow instance with ID '{workflowInstanceId}' not found.", LogLevel.Error);
                await PersistCancelledIfSignalledAsync(liveSignalled, workflowInstanceId);
                return result;
            }

            var workflowGraph = await workflowDefinitionService.FindWorkflowGraphAsync(workflowState.DefinitionVersionId, cancellationToken);

            if (workflowGraph == null)
            {
                log.Add($"Workflow definition with ID '{workflowState.DefinitionVersionId}' not found.", LogLevel.Error);
                await PersistCancelledIfSignalledAsync(liveSignalled, workflowInstanceId);
                return result;
            }

            var workflowExecutionContext = await WorkflowExecutionContext.CreateAsync(serviceProvider, workflowGraph, workflowState, cancellationToken: cancellationToken);
            using var executionScope = WorkflowExecutionScope.Begin(workflowExecutionContext);
            workflowExecutionContext.TransientProperties.Add(RunAlterationsMiddleware.AlterationsPropertyKey, alterationList);
            workflowExecutionContext.TransientProperties.Add(RunAlterationsMiddleware.AlterationsLogPropertyKey, log);

            var pipelineBuilder = new WorkflowExecutionPipelineBuilder(serviceProvider);
            workflowExecutionPipeline.ConfigurePipelineBuilder(pipelineBuilder);
            pipelineBuilder.ReplaceTerminal<RunAlterationsMiddleware>();
            var pipeline = pipelineBuilder.Build();
            await pipeline(workflowExecutionContext);

            if (liveSignalled && !CancelWasApplied(log))
            {
                await liveExecutionCanceler!.PersistCancelledAsync(workflowInstanceId);
                return result;
            }

            workflowState = workflowStateExtractor.Extract(workflowExecutionContext);
            await commitStateHandler.CommitAsync(workflowExecutionContext, workflowState, cancellationToken);

            // TODO: Importing back into the workflow runtime makes sense, but this also causes another SAVE ction of the workflow instance in the DB, which also happens in the previous step during the commit action.
            // Can we avoid this? Perhaps we need more granular control over when we purge and when we save to DB.
            await workflowClient.ImportStateAsync(workflowState, cancellationToken);

            result.WorkflowHasScheduledWork = workflowExecutionContext.Scheduler.HasAny;
            return result;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            await PersistCancelledIfSignalledAsync(liveSignalled, workflowInstanceId);
            throw;
        }
    }

    private async Task PersistCancelledIfSignalledAsync(bool liveSignalled, string workflowInstanceId)
    {
        if (liveSignalled && liveExecutionCanceler is not null)
        {
            await liveExecutionCanceler.PersistCancelledAsync(workflowInstanceId);
        }
    }

    private static bool CancelWasApplied(AlterationLog log)
    {
        foreach (var entry in log.LogEntries)
        {
            if (entry.Message.Contains("Cancel succeeded", StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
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
}