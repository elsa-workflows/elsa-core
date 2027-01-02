namespace Elsa.Workflows;

/// <summary>
/// Provides context to the currently executing workflow.
/// </summary>
public partial class WorkflowExecutionContext
{
    private ICollection<CancellationTokenSource> _cancellationTokenSources = new List<CancellationTokenSource>();
    private ICollection<CancellationTokenRegistration> _cancellationRegistrations = new List<CancellationTokenRegistration>();

    /// <summary>
    /// True while an inline child's caller token was cancelled by the parent execution's timeout. Evaluated live
    /// from <see cref="TenantTimeoutProbe"/> so the activity pipeline can classify the cancellation before the
    /// tenant-limit middleware returns from Next. Internal and in-memory only: never persisted and not part of
    /// the public API or user-supplied properties.
    /// </summary>
    internal bool TenantTimeoutCancelled => TenantTimeoutProbe?.Invoke() == true;

    /// <summary>
    /// Live probe set by the tenant execution-time limit middleware on an inline child for the duration of Next.
    /// Replaced by a constant in a finally: true if the timeout fired, otherwise null, so the context doesn't keep the parent timeout scope alive.
    /// </summary>
    internal Func<bool>? TenantTimeoutProbe { get; set; }

    /// <summary>
    /// Cancels the workflow and all it's children.
    /// </summary>
    public void Cancel()
    {
        // Snapshot then clear before cancelling so a token callback that re-enters Cancel
        // (for example TenantExecutionLimitMiddleware registering Cancel on the timeout token)
        // cannot mutate the list while this enumerator is live.
        var sources = _cancellationTokenSources.ToArray();
        _cancellationTokenSources.Clear();

        foreach (var source in sources)
        {
            source.Cancel();
        }
    }
    
    /// <summary>
    /// Whether the exception is this execution being cancelled through <see cref="Cancel"/>, as opposed to an operation that
    /// was cancelled for another reason (e.g. a timeout), an <see cref="OperationCanceledException"/> thrown without a
    /// cancelled token, or the caller's <see cref="CancellationToken"/> being cancelled (e.g. an aborted HTTP request).
    /// A cancelled caller token stops in-memory execution; no state is committed, so the last committed state (and its
    /// bookmarks) remains and the trigger can be retried. Use <see cref="Cancel"/> to end an instance as cancelled.
    /// An inline child whose caller token was cancelled by the parent execution timeout is still an execution
    /// cancellation, so the activity pipeline does not treat it as a fault.
    /// </summary>
    internal bool IsExecutionCancellation(Exception exception) =>
        exception is OperationCanceledException { CancellationToken.IsCancellationRequested: true }
        && ExecutionCancellationToken.IsCancellationRequested
        && (!CancellationToken.IsCancellationRequested || TenantTimeoutCancelled);

    private void CancelWorkflow()
    {
        Bookmarks.Clear();
        _completionCallbackEntries.Clear();

        if (!CanTransitionTo(WorkflowSubStatus.Cancelled))
            return;

        AddExecutionLogEntry("Workflow cancelled");
        
        TransitionTo(WorkflowSubStatus.Cancelled);
        
        foreach (var registration in _cancellationRegistrations)
            registration.Dispose();
    }
}