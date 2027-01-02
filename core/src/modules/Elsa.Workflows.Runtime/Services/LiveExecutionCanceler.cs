using Elsa.Common;
using Elsa.Common.Multitenancy;
using Elsa.Workflows.Management;
using Elsa.Workflows.Models;
using Elsa.Workflows.Runtime.Options;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Elsa.Workflows.Runtime.Services;

/// <summary>
/// Cancels in-flight execution cycles for an instance on this node, then either waits for those cycles to unwind or
/// attaches snapshot-cancel as a continuation. A second cancel of an already-cancelling cycle waits on the same
/// unwind instead of treating the instance as not live. A token-honouring live run does not commit after
/// <see cref="ExecutionCycleHandle.TryCancel"/> (the drain path relies on that).
/// </summary>
internal sealed class LiveExecutionCanceler(
    IServiceScopeFactory scopeFactory,
    IExecutionCycleRegistry registry,
    ILogger<LiveExecutionCanceler> logger,
    ITenantScopeFactory? tenantScopeFactory = null,
    IOptions<LiveExecutionCancelOptions>? options = null)
{
    private static readonly TimeSpan DefaultSettleTimeout = TimeSpan.FromSeconds(5);
    private readonly TimeSpan _settleTimeout = ResolveTimeout(options);
    private readonly SemaphoreSlim _gate = new(1, 1);

    internal enum Outcome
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

    /// <summary>
    /// Persists Cancelled from the stored snapshot once. Used when a live cycle was already signalled and the
    /// caller did not apply Cancel (batch failure or caller cancel). Skips a missing or Finished row.
    /// </summary>
    public Task PersistCancelledAsync(string workflowInstanceId) =>
        PersistOnceAsync(GetActiveCycles(workflowInstanceId).FirstOrDefault(), workflowInstanceId, CancellationToken.None);

    /// <summary>
    /// Runs <paramref name="action"/> exclusive with deferred persist. Delete uses this so a persist either
    /// saves Cancelled and then the row is deleted, or finds the row already gone and skips.
    /// </summary>
    public async Task RunExclusiveAsync(Func<Task> action, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            await action();
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<Outcome> SettleAsync(string workflowInstanceId, bool persistWhenSettled, CancellationToken cancellationToken)
    {
        var retained = GetActiveCycles(workflowInstanceId);
        if (retained.Count == 0)
        {
            return Outcome.NoLiveCycle;
        }

        try
        {
            if (!await WaitUntilIdleAsync(workflowInstanceId, retained, cancellationToken))
            {
                logger.LogInformation(
                    "Live execution of workflow instance {WorkflowInstanceId} did not unwind within {Timeout}; cancelled state will be persisted when it settles.",
                    workflowInstanceId,
                    _settleTimeout);
                SchedulePersist(retained, workflowInstanceId);
                return Outcome.Pending;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            logger.LogInformation(
                "Caller cancelled while waiting for live execution of workflow instance {WorkflowInstanceId} to unwind; cancelled state will be persisted when it settles.",
                workflowInstanceId);
            SchedulePersist(retained, workflowInstanceId);
            throw;
        }

        if (persistWhenSettled)
        {
            await PersistOnceAsync(retained[0], workflowInstanceId, CancellationToken.None);
            cancellationToken.ThrowIfCancellationRequested();
        }

        return Outcome.Completed;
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

    private async Task<bool> WaitUntilIdleAsync(
        string workflowInstanceId,
        List<ExecutionCycleHandle> retained,
        CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow + _settleTimeout;
        while (true)
        {
            var remaining = deadline - DateTime.UtcNow;
            if (remaining <= TimeSpan.Zero)
            {
                return false;
            }

            var current = GetActiveCycles(workflowInstanceId);
            if (current.Count == 0)
            {
                return true;
            }

            foreach (var cycle in current)
            {
                if (!retained.Contains(cycle))
                {
                    retained.Add(cycle);
                }
            }

            SignalCancel(current);

            try
            {
                foreach (var handle in current)
                {
                    remaining = deadline - DateTime.UtcNow;
                    if (remaining <= TimeSpan.Zero)
                    {
                        return false;
                    }

                    await handle.Disposed.WaitAsync(remaining, cancellationToken);
                }
            }
            catch (TimeoutException)
            {
                return false;
            }
        }
    }

    private void SchedulePersist(List<ExecutionCycleHandle> handles, string workflowInstanceId)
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

            if (handles.Count == 0)
            {
                return;
            }

            await PersistOnceAsync(handles[0], workflowInstanceId, CancellationToken.None);
        }
        catch (Exception ex) when (!ex.IsFatal())
        {
            logger.LogWarning(ex, "Failed to persist cancelled state after live execution of workflow instance {WorkflowInstanceId} unwound.", workflowInstanceId);
        }
    }

    /// <summary>
    /// Persists Cancelled from the stored snapshot once. Reloads the row under the exclusive gate: a missing or
    /// Finished row is left alone, and the existence check and SaveAsync share that gate with delete.
    /// </summary>
    private async Task PersistOnceAsync(ExecutionCycleHandle? handle, string workflowInstanceId, CancellationToken cancellationToken)
    {
        await using var scope = CreateCycleScope(handle, out var services);
        await RunExclusiveAsync(() => PersistCancelledRowAsync(services, workflowInstanceId, cancellationToken), cancellationToken);
    }

    private async Task PersistCancelledRowAsync(IServiceProvider services, string workflowInstanceId, CancellationToken cancellationToken)
    {
        var instanceManager = services.GetRequiredService<IWorkflowInstanceManager>();
        var instance = await instanceManager.FindByIdAsync(workflowInstanceId, cancellationToken);
        if (instance is null || instance.Status == WorkflowStatus.Finished)
        {
            return;
        }

        var definitionService = services.GetRequiredService<IWorkflowDefinitionService>();
        var definitionHandle = WorkflowDefinitionHandle.ByDefinitionVersionId(instance.DefinitionVersionId);
        var graphResult = await definitionService.TryFindWorkflowGraphAsync(definitionHandle, cancellationToken);
        if (!graphResult.WorkflowGraphExists)
        {
            logger.LogWarning("Could not persist cancelled state for workflow instance {WorkflowInstanceId}: workflow definition not found.", workflowInstanceId);
            return;
        }

        var canceler = services.GetRequiredService<IWorkflowCanceler>();
        using var executionScope = WorkflowExecutionScope.Begin(workflowInstanceId);
        var workflowState = await canceler.CancelWorkflowAsync(graphResult.WorkflowGraph!, instance.WorkflowState, cancellationToken);
        await instanceManager.SaveAsync(workflowState, cancellationToken);
        logger.LogInformation("Persisted cancelled state for workflow instance {WorkflowInstanceId}.", workflowInstanceId);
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

    private static TimeSpan ResolveTimeout(IOptions<LiveExecutionCancelOptions>? options)
    {
        var timeout = options?.Value.SettleTimeout ?? TimeSpan.Zero;
        if (timeout <= TimeSpan.Zero)
        {
            return DefaultSettleTimeout;
        }

        return timeout;
    }
}
