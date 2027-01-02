using Elsa.Common;
using Elsa.Common.Multitenancy;
using Elsa.Workflows.Management;
using Elsa.Workflows.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Elsa.Workflows.Runtime.Services;

/// <summary>
/// Cancels in-flight execution cycles for an instance on this node, then persists cancelled state from the stored
/// snapshot once those cycles have unwound. A token-honouring live run does not commit after
/// <see cref="ExecutionCycleHandle.TryCancel"/> (the drain path relies on that).
/// </summary>
public sealed class LiveExecutionCanceler(
    IServiceScopeFactory scopeFactory,
    IExecutionCycleRegistry registry,
    ILogger<LiveExecutionCanceler> logger,
    ITenantScopeFactory? tenantScopeFactory = null)
{
    internal const int MaxCycleRetries = 3;
    private static readonly TimeSpan DefaultSettleTimeout = TimeSpan.FromSeconds(5);
    private static readonly AsyncLocal<TimeSpan?> SettleTimeoutOverride = new();

    /// <summary>
    /// How long <see cref="CancelAsync"/> waits for a cancelled cycle to unwind before attaching snapshot-cancel
    /// as a continuation on <see cref="ExecutionCycleHandle.Disposed"/>. Tests may shorten this for the current
    /// asynchronous flow without affecting other tests.
    /// </summary>
    public TimeSpan SettleTimeout
    {
        get => SettleTimeoutOverride.Value ?? DefaultSettleTimeout;
        set => SettleTimeoutOverride.Value = value;
    }

    public enum Outcome
    {
        /// <summary>No live cycle accepted <see cref="ExecutionCycleHandle.TryCancel"/>; the caller should persist from the snapshot.</summary>
        NoLiveCycle,

        /// <summary>Live cycles unwound and cancelled state is stored, or the live run already finished.</summary>
        Completed,

        /// <summary>The wait timed out. Snapshot-cancel runs when the cycle unwinds; the caller should return.</summary>
        Pending
    }

    public async Task<Outcome> CancelAsync(string workflowInstanceId, CancellationToken cancellationToken)
    {
        var cancelled = TryCancelActiveCycles(workflowInstanceId);
        if (cancelled.Count == 0)
        {
            return Outcome.NoLiveCycle;
        }

        return await WaitAndPersistAsync(cancelled, workflowInstanceId, cancellationToken);
    }

    private List<ExecutionCycleHandle> TryCancelActiveCycles(string workflowInstanceId)
    {
        var cancelled = new List<ExecutionCycleHandle>();
        foreach (var cycle in registry.ListActiveCycles())
        {
            if (cycle.WorkflowInstanceId == workflowInstanceId && cycle.TryCancel())
            {
                cancelled.Add(cycle);
            }
        }

        return cancelled;
    }

    private bool HasActiveCycle(string workflowInstanceId)
    {
        foreach (var cycle in registry.ListActiveCycles())
        {
            if (cycle.WorkflowInstanceId == workflowInstanceId)
            {
                return true;
            }
        }

        return false;
    }

    private async Task<Outcome> WaitAndPersistAsync(
        List<ExecutionCycleHandle> cancelled,
        string workflowInstanceId,
        CancellationToken cancellationToken)
    {
        if (!await WaitForDisposedAsync(cancelled, cancellationToken))
        {
            logger.LogInformation(
                "Live execution of workflow instance {WorkflowInstanceId} did not unwind within {Timeout}; cancelled state will be persisted when it settles.",
                workflowInstanceId,
                SettleTimeout);
            SchedulePersistWhenDisposed(cancelled, workflowInstanceId);
            return Outcome.Pending;
        }

        var tenantHandle = cancelled[0];
        for (var attempt = 0; attempt < MaxCycleRetries; attempt++)
        {
            if (HasActiveCycle(workflowInstanceId))
            {
                cancelled = TryCancelActiveCycles(workflowInstanceId);
                if (cancelled.Count == 0)
                {
                    continue;
                }

                if (!await WaitForDisposedAsync(cancelled, cancellationToken))
                {
                    logger.LogInformation(
                        "Live execution of workflow instance {WorkflowInstanceId} did not unwind within {Timeout}; cancelled state will be persisted when it settles.",
                        workflowInstanceId,
                        SettleTimeout);
                    SchedulePersistWhenDisposed(cancelled, workflowInstanceId);
                    return Outcome.Pending;
                }

                tenantHandle = cancelled[0];
                continue;
            }

            if (await TryPersistSnapshotCancelAsync(tenantHandle, workflowInstanceId, cancellationToken))
            {
                return Outcome.Completed;
            }
        }

        cancelled = TryCancelActiveCycles(workflowInstanceId);
        if (cancelled.Count > 0)
        {
            SchedulePersistWhenDisposed(cancelled, workflowInstanceId);
            return Outcome.Pending;
        }

        await TryPersistSnapshotCancelAsync(tenantHandle, workflowInstanceId, cancellationToken);
        return Outcome.Completed;
    }

    private async Task<bool> WaitForDisposedAsync(List<ExecutionCycleHandle> cancelled, CancellationToken cancellationToken)
    {
        foreach (var handle in cancelled)
        {
            try
            {
                await handle.Disposed.WaitAsync(SettleTimeout, cancellationToken);
            }
            catch (TimeoutException)
            {
                return false;
            }
        }

        return true;
    }

    private void SchedulePersistWhenDisposed(List<ExecutionCycleHandle> handles, string workflowInstanceId)
    {
        _ = PersistWhenDisposedAsync(handles, workflowInstanceId);
    }

    private async Task PersistWhenDisposedAsync(List<ExecutionCycleHandle> handles, string workflowInstanceId)
    {
        try
        {
            foreach (var handle in handles)
            {
                await handle.Disposed;
            }

            var leftover = TryCancelActiveCycles(workflowInstanceId);
            if (leftover.Count > 0)
            {
                await WaitAndPersistAsync(leftover, workflowInstanceId, CancellationToken.None);
                return;
            }

            await TryPersistSnapshotCancelAsync(handles[0], workflowInstanceId, CancellationToken.None);
        }
        catch (Exception ex) when (!ex.IsFatal())
        {
            logger.LogWarning(ex, "Failed to persist cancelled state after live execution of workflow instance {WorkflowInstanceId} unwound.", workflowInstanceId);
        }
    }

    /// <summary>
    /// Persists Cancelled from the stored snapshot. Returns <c>false</c> when a new live cycle appeared, so the caller
    /// can TryCancel and wait again. If the stored instance is already Finished, it is left alone.
    /// </summary>
    private async Task<bool> TryPersistSnapshotCancelAsync(
        ExecutionCycleHandle? handle,
        string workflowInstanceId,
        CancellationToken cancellationToken)
    {
        if (HasActiveCycle(workflowInstanceId))
        {
            return false;
        }

        await using var scope = CreateCycleScope(handle, out var services);
        var instanceManager = services.GetRequiredService<IWorkflowInstanceManager>();
        var instance = await instanceManager.FindByIdAsync(workflowInstanceId, cancellationToken);
        if (instance is null || instance.Status == WorkflowStatus.Finished)
        {
            return true;
        }

        if (HasActiveCycle(workflowInstanceId))
        {
            return false;
        }

        var definitionService = services.GetRequiredService<IWorkflowDefinitionService>();
        var definitionHandle = WorkflowDefinitionHandle.ByDefinitionVersionId(instance.DefinitionVersionId);
        var graphResult = await definitionService.TryFindWorkflowGraphAsync(definitionHandle, cancellationToken);
        if (!graphResult.WorkflowGraphExists)
        {
            logger.LogWarning("Could not persist cancelled state for workflow instance {WorkflowInstanceId}: workflow definition not found.", workflowInstanceId);
            return true;
        }

        var canceler = services.GetRequiredService<IWorkflowCanceler>();
        using var executionScope = WorkflowExecutionScope.Begin(workflowInstanceId);
        var workflowState = await canceler.CancelWorkflowAsync(graphResult.WorkflowGraph!, instance.WorkflowState, cancellationToken);
        await instanceManager.SaveAsync(workflowState, cancellationToken);
        logger.LogInformation("Persisted cancelled state for workflow instance {WorkflowInstanceId}.", workflowInstanceId);
        return true;
    }

    /// <summary>
    /// Creates the scope the instance is read and written in, matching <see cref="DrainOrchestrator"/>: the cycle's
    /// tenant when recorded, otherwise a plain scope.
    /// </summary>
    private IAsyncDisposable CreateCycleScope(ExecutionCycleHandle? handle, out IServiceProvider services)
    {
        if (tenantScopeFactory is not null && handle?.Tenant is { } tenant)
        {
            var tenantScope = tenantScopeFactory.CreateScope(tenant);
            services = tenantScope.ServiceProvider;
            return tenantScope;
        }

        var scope = scopeFactory.CreateAsyncScope();
        services = scope.ServiceProvider;
        return scope;
    }
}
