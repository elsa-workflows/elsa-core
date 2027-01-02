using Elsa.Common;
using Elsa.Common.Multitenancy;
using Elsa.Workflows.Management;
using Elsa.Workflows.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Elsa.Workflows.Runtime.Services;

/// <summary>
/// Cancels in-flight execution cycles for an instance on this node, then either waits for those cycles to unwind or
/// attaches snapshot-cancel as a continuation. A second cancel of an already-cancelling cycle waits on the same
/// unwind instead of treating the instance as not live. A token-honouring live run does not commit after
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

    /// <summary>
    /// How long a live cancel waits for a cancelled cycle to unwind before attaching snapshot-cancel
    /// as a continuation on <see cref="ExecutionCycleHandle.Disposed"/>. Tests set this on the instance directly.
    /// </summary>
    public TimeSpan SettleTimeout { get; set; } = DefaultSettleTimeout;

    public enum Outcome
    {
        /// <summary>No active cycle exists for the instance; the caller may persist from the snapshot.</summary>
        NoLiveCycle,

        /// <summary>Live cycles unwound. Cancelled state is stored when this call persists, or the live run already finished.</summary>
        Completed,

        /// <summary>The wait timed out, the caller cancelled, or persist could not finish while a live cycle still owns the instance. Snapshot-cancel runs when the cycle unwinds; the caller should return.</summary>
        Pending
    }

    /// <summary>
    /// Signals every active cycle for the instance, waits for them to unwind, and persists Cancelled from the
    /// stored snapshot once no active cycle remains. When a matching cycle is already cancelling, this waits on
    /// that cycle instead of persisting concurrently.
    /// </summary>
    public Task<Outcome> CancelAsync(string workflowInstanceId, CancellationToken cancellationToken) =>
        SettleAsync(workflowInstanceId, persistWhenSettled: true, cancellationToken);

    /// <summary>
    /// Signals every active cycle for the instance and waits for them to unwind, without persisting. The caller
    /// then loads stored state and continues. A wait timeout still attaches snapshot-cancel as a continuation.
    /// </summary>
    public Task<Outcome> SignalAndWaitAsync(string workflowInstanceId, CancellationToken cancellationToken) =>
        SettleAsync(workflowInstanceId, persistWhenSettled: false, cancellationToken);

    private async Task<Outcome> SettleAsync(string workflowInstanceId, bool persistWhenSettled, CancellationToken cancellationToken)
    {
        var active = GetActiveCycles(workflowInstanceId);
        if (active.Count == 0)
        {
            return Outcome.NoLiveCycle;
        }

        SignalCancel(active);
        return await WaitThenSettleAsync(active, workflowInstanceId, persistWhenSettled, cancellationToken);
    }

    private List<ExecutionCycleHandle> GetActiveCycles(string workflowInstanceId)
    {
        var active = new List<ExecutionCycleHandle>();
        foreach (var cycle in registry.ListActiveCycles())
        {
            if (cycle.WorkflowInstanceId == workflowInstanceId)
            {
                active.Add(cycle);
            }
        }

        return active;
    }

    private static void SignalCancel(List<ExecutionCycleHandle> cycles)
    {
        foreach (var cycle in cycles)
        {
            cycle.TryCancel();
        }
    }

    private async Task<Outcome> WaitThenSettleAsync(
        List<ExecutionCycleHandle> active,
        string workflowInstanceId,
        bool persistWhenSettled,
        CancellationToken cancellationToken)
    {
        try
        {
            if (!await WaitForDisposedAsync(active, cancellationToken))
            {
                LogPendingUnwind(workflowInstanceId);
                SchedulePersistWhenDisposed(active, workflowInstanceId);
                return Outcome.Pending;
            }

            var tenantHandle = active[0];
            for (var attempt = 0; attempt < MaxCycleRetries; attempt++)
            {
                active = GetActiveCycles(workflowInstanceId);
                if (active.Count > 0)
                {
                    SignalCancel(active);
                    if (!await WaitForDisposedAsync(active, cancellationToken))
                    {
                        LogPendingUnwind(workflowInstanceId);
                        SchedulePersistWhenDisposed(active, workflowInstanceId);
                        return Outcome.Pending;
                    }

                    tenantHandle = active[0];
                    continue;
                }

                if (!persistWhenSettled)
                {
                    return Outcome.Completed;
                }

                if (await TryPersistSnapshotCancelAsync(tenantHandle, workflowInstanceId, cancellationToken))
                {
                    return Outcome.Completed;
                }
            }

            logger.LogWarning(
                "Could not persist cancelled state for workflow instance {WorkflowInstanceId} after {Retries} retries; cancelled state will be persisted when the live cycle settles.",
                workflowInstanceId,
                MaxCycleRetries);

            active = GetActiveCycles(workflowInstanceId);
            if (active.Count > 0)
            {
                SignalCancel(active);
                SchedulePersistWhenDisposed(active, workflowInstanceId);
            }
            else
            {
                SchedulePersistWhenDisposed([tenantHandle], workflowInstanceId);
            }

            return Outcome.Pending;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            var remaining = GetActiveCycles(workflowInstanceId);
            if (remaining.Count == 0)
            {
                remaining = active;
            }

            logger.LogInformation(
                "Caller cancelled while waiting for live execution of workflow instance {WorkflowInstanceId} to unwind; cancelled state will be persisted when it settles.",
                workflowInstanceId);
            SchedulePersistWhenDisposed(remaining, workflowInstanceId);
            throw;
        }
    }

    private void LogPendingUnwind(string workflowInstanceId)
    {
        logger.LogInformation(
            "Live execution of workflow instance {WorkflowInstanceId} did not unwind within {Timeout}; cancelled state will be persisted when it settles.",
            workflowInstanceId,
            SettleTimeout);
    }

    private async Task<bool> WaitForDisposedAsync(List<ExecutionCycleHandle> active, CancellationToken cancellationToken)
    {
        foreach (var handle in active)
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

            var leftover = GetActiveCycles(workflowInstanceId);
            if (leftover.Count > 0)
            {
                SignalCancel(leftover);
            }
            else
            {
                leftover = handles;
            }

            await WaitThenSettleAsync(leftover, workflowInstanceId, persistWhenSettled: true, CancellationToken.None);
        }
        catch (Exception ex) when (!ex.IsFatal())
        {
            logger.LogWarning(ex, "Failed to persist cancelled state after live execution of workflow instance {WorkflowInstanceId} unwound.", workflowInstanceId);
        }
    }

    /// <summary>
    /// Persists Cancelled from the stored snapshot. Returns <c>false</c> when a new live cycle appeared, so the caller
    /// can signal and wait again. If the stored instance is already Finished, it is left alone.
    /// </summary>
    private async Task<bool> TryPersistSnapshotCancelAsync(
        ExecutionCycleHandle? handle,
        string workflowInstanceId,
        CancellationToken cancellationToken)
    {
        if (GetActiveCycles(workflowInstanceId).Count > 0)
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

        if (GetActiveCycles(workflowInstanceId).Count > 0)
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
