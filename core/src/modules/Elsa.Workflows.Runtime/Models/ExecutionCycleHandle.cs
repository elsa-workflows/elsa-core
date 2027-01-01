using Elsa.Common;
using Elsa.Common.Multitenancy;
using Elsa.Workflows.Management;
using Elsa.Workflows.Management.Entities;
using Elsa.Workflows.Models;

namespace Elsa.Workflows.Runtime;

/// <summary>
/// Tracks a single in-flight execution cycle of the workflow runtime. Created when a cycle starts, disposed when
/// its owning attempt finishes unwinding. Cancellation requests do not complete ownership.
/// Active-cycle accounting is done through
/// <see cref="IExecutionCycleRegistry"/>.
/// </summary>
public sealed class ExecutionCycleHandle : IDisposable
{
    private readonly CancellationTokenSource _cycleCts;
    private readonly CancellationTokenRegistration _linkedTokenRegistration;
    private readonly Action<ExecutionCycleHandle>? _onDisposed;
    private readonly Action? _cancelCallback;
    private readonly TaskCompletionSource _disposedTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly object _cycleCtsGate = new();
    private int _cycleCtsCancellationInProgress;
    private bool _cycleCtsDisposeRequested;
    private bool _cycleCtsDisposed;
    private int _lifecycleState;
    private volatile bool _isInterrupted;

    private const int ActiveState = 0;
    private const int CancellingState = 1;
    private const int CancelledState = 2;
    private const int DisposedState = 3;

    /// <summary>
    /// Creates a new handle. The owning <see cref="IExecutionCycleRegistry"/> supplies <paramref name="onDisposed"/>
    /// so it can decrement its active count. The optional <paramref name="cancelCallback"/> is invoked by
    /// <see cref="Cancel"/> to propagate cancellation into the workflow execution itself (e.g.,
    /// <c>WorkflowExecutionContext.Cancel()</c>) so that the running cycle stops scheduling new activities, and a running
    /// activity observes the cancellation through <c>ActivityExecutionContext.CancellationToken</c>. Without it,
    /// <see cref="Cancel"/> only signals the cycle's own <see cref="CancellationToken"/>, which is consumed by the
    /// execution-cycle registry but does NOT propagate to the workflow runner's pipeline (the runner reads from
    /// <c>WorkflowExecutionContext.CancellationToken</c>, which is captured at context construction and is not part
    /// of this linked chain).
    /// </summary>
    public ExecutionCycleHandle(
        Guid id,
        string workflowInstanceId,
        string? ingressSourceName,
        DateTimeOffset startedAt,
        CancellationToken linkedToken,
        Action<ExecutionCycleHandle>? onDisposed = null,
        Action? cancelCallback = null)
    {
        Id = id;
        WorkflowInstanceId = workflowInstanceId;
        IngressSourceName = ingressSourceName;
        StartedAt = startedAt;
        _cycleCts = new CancellationTokenSource();
        _linkedTokenRegistration = linkedToken.UnsafeRegister(
            static state => ((ExecutionCycleHandle)state!).PropagateLinkedCancellation(),
            this);
        _onDisposed = onDisposed;
        _cancelCallback = cancelCallback;
    }

    /// <summary>Unique identifier for this execution cycle within the current runtime generation.</summary>
    public Guid Id { get; }

    /// <summary>Workflow instance whose execution this cycle is driving.</summary>
    public string WorkflowInstanceId { get; }

    /// <summary>
    /// Name of the ingress source that initiated this cycle, when attribution is available (null for direct API invocations).
    /// </summary>
    public string? IngressSourceName { get; }

    /// <summary>When the cycle started.</summary>
    public DateTimeOffset StartedAt { get; }

    /// <summary>
    /// Tenant that was current when the cycle started. The drain does not run in the cycle's tenant, so it reads and
    /// writes the instance in this tenant's scope. Null when no tenant was current or the registry did not record one.
    /// A custom <see cref="IExecutionCycleRegistry"/> sets it when it creates the handle.
    /// </summary>
    public Tenant? Tenant { get; init; }

    /// <summary>
    /// The bookmark this cycle resumes and the input it resumes it with, so a host-stop drain can queue a resume that
    /// never reached a commit again. Recorded only when <c>GracefulShutdownOptions.InterruptOnHostStop</c> is on.
    /// </summary>
    internal Bookmark? ResumedBookmark { get; set; }

    /// <inheritdoc cref="ResumedBookmark"/>
    internal IDictionary<string, object>? ResumeInput { get; set; }

    /// <summary>
    /// Creates the not-yet-persisted instance of a fresh run that no trigger started, so a host-stop drain can persist it
    /// as not started when the run never reached a commit. Recorded only when <c>GracefulShutdownOptions.InterruptOnHostStop</c> is on.
    /// </summary>
    internal Func<IWorkflowInstanceManager, WorkflowInstance>? CreatePendingInstance { get; set; }

    /// <summary>
    /// Whether a host-stop drain took the cycle over with <see cref="TryInterrupt"/>. From then on, the drain has
    /// persisted where the next start continues the instance, and the cycle's own commits are dropped.
    /// </summary>
    internal bool IsInterrupted => _isInterrupted;

    /// <summary>
    /// Whether <see cref="TryCancel"/> or <see cref="TryInterrupt"/> has recorded this cycle.
    /// True after that recording succeeds, and false again after <see cref="Dispose"/>.
    /// </summary>
    public bool IsCancelled => Volatile.Read(ref _lifecycleState) == CancelledState;

    /// <summary>Cancellation token passed into the workflow execution pipeline for this cycle.</summary>
    public CancellationToken CancellationToken => _cycleCts.Token;

    /// <summary>
    /// Completes after <see cref="Dispose"/> logically releases the handle and physically cleans up its linked CTS —
    /// i.e., when the owning execution scope finishes the attempt (cleanly or via failure) after its last awaited write.
    /// If cancellation callbacks are in flight, <see cref="Dispose"/> may return before this
    /// cleanup completes. The drain orchestrator awaits this with a timeout before persisting
    /// <see cref="WorkflowSubStatus.Interrupted"/>, ensuring its write happens AFTER any commit the runner emits in
    /// response to <see cref="Cancel"/>.
    /// </summary>
    public Task Disposed => _disposedTcs.Task;

    /// <summary>
    /// Cancels the cycle — used by the drain orchestrator on deadline breach or operator force.
    /// Invokes the cancel callback (when supplied at construction) to propagate cancellation into the workflow
    /// execution, then cancels the cycle's own linked CTS. Safe to call multiple times; idempotent.
    /// </summary>
    public void Cancel() => TryCancel();

    /// <summary>
    /// Attempts to cancel the cycle. Returns <c>true</c> only when this call transitioned the handle from
    /// active to cancelled. Returns <c>false</c> when the handle was already disposed or already cancelling/cancelled,
    /// so drain can avoid treating a finished cycle as a force-cancel. Disposal wins if it races with the cancellation
    /// callback, so a cycle that completes while cancellation is in flight is not reported as drain-cancelled.
    /// </summary>
    public bool TryCancel()
    {
        if (Interlocked.CompareExchange(ref _lifecycleState, CancellingState, ActiveState) != ActiveState)
            return false;

        // Propagate to the workflow execution first (this marks the workflow as Cancelled, so the runner stops scheduling
        // new activities, and cancels the token running activities observe). When the running activity honours that
        // token, the runner stops without committing, so the row keeps its last commit and the orchestrator's subsequent
        // Interrupted persistence makes it recoverable — see Disposed-await sequencing in DrainOrchestrator. An activity
        // that ignores the token may still finish and commit Cancelled.
        try { _cancelCallback?.Invoke(); }
        catch (Exception ex) when (!ex.IsFatal()) { /* Cancellation is best-effort; non-fatal failures here must not break the drain. */ }

        PropagateCycleCtsCancellation();

        // Publish cancellation only after its effects complete. Dispose can transition CancellingState directly to
        // DisposedState, making this CAS fail when the cycle completed during the callback or CTS cancellation.
        return Interlocked.CompareExchange(ref _lifecycleState, CancelledState, CancellingState) == CancellingState;
    }

    /// <summary>
    /// Takes the cycle over for a host-stop drain without cancelling it: the cancel callback is not invoked and the
    /// cycle's token is not cancelled, so the workflow keeps its status. Returns <c>true</c> only when this call
    /// transitioned the handle from active. Afterwards, <see cref="TryCancel"/> returns <c>false</c>.
    /// </summary>
    internal bool TryInterrupt()
    {
        if (Interlocked.CompareExchange(ref _lifecycleState, CancelledState, ActiveState) != ActiveState)
            return false;

        _isInterrupted = true;
        return true;
    }

    /// <summary>
    /// Logically releases the handle and notifies the registry. If cancellation callbacks are in flight, this method
    /// may return before physical cleanup of the linked CTS completes; <see cref="Disposed"/> is signaled afterwards.
    /// </summary>
    public void Dispose()
    {
        while (true)
        {
            var state = Volatile.Read(ref _lifecycleState);
            if (state == DisposedState) return;
            if (Interlocked.CompareExchange(ref _lifecycleState, DisposedState, state) == state) break;
        }

        _onDisposed?.Invoke(this);
        RequestCycleCtsDisposal();
    }

    private void PropagateLinkedCancellation()
    {
        PropagateCycleCtsCancellation();
    }

    private void PropagateCycleCtsCancellation()
    {
        lock (_cycleCtsGate)
        {
            if (_cycleCtsDisposed)
                return;

            _cycleCtsCancellationInProgress++;
        }

        try
        {
            _cycleCts.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Dispose may have won before cancellation propagation started.
        }
        catch (Exception ex) when (!ex.IsFatal())
        {
            // CTS callbacks are best-effort; preserve the lifecycle transition even when one reports a non-fatal error.
        }
        finally
        {
            var dispose = false;
            lock (_cycleCtsGate)
            {
                _cycleCtsCancellationInProgress--;
                if (_cycleCtsDisposeRequested && _cycleCtsCancellationInProgress == 0 && !_cycleCtsDisposed)
                {
                    _cycleCtsDisposed = true;
                    dispose = true;
                }
            }

            if (dispose)
                DisposeCycleCts();
        }
    }

    private void RequestCycleCtsDisposal()
    {
        var dispose = false;
        lock (_cycleCtsGate)
        {
            _cycleCtsDisposeRequested = true;
            if (_cycleCtsCancellationInProgress == 0 && !_cycleCtsDisposed)
            {
                _cycleCtsDisposed = true;
                dispose = true;
            }
        }

        if (dispose)
            DisposeCycleCts();
    }

    private void DisposeCycleCts()
    {
        // CancellationTokenRegistration.Dispose is self-unregister-safe when this is called from the linked
        // token callback, and waits for a callback running on another thread before releasing the registration.
        _linkedTokenRegistration.Dispose();
        _cycleCts.Dispose();
        _disposedTcs.TrySetResult();
    }
}
