namespace Elsa.Workflows;

/// <summary>
/// Provides context to the currently executing workflow.
/// </summary>
public partial class WorkflowExecutionContext
{
    private readonly object _cancellationLock = new();
    private ICollection<CancellationTokenSource> _cancellationTokenSources = new List<CancellationTokenSource>();
    private ICollection<CancellationTokenRegistration> _cancellationRegistrations = new List<CancellationTokenRegistration>();

    /// <summary>
    /// Set by the tenant execution-time limit middleware on an inline child whose caller token was cancelled
    /// by the parent execution's timeout, so the runner commits its cancelled state. Internal and in-memory
    /// only: never persisted and not part of the public API or user-supplied properties.
    /// </summary>
    internal bool TenantTimeoutCancelled { get; set; }

    /// <summary>
    /// Cancels the workflow and all it's children.
    /// </summary>
    public void Cancel()
    {
        CancellationTokenSource[] sources;
        lock (_cancellationLock)
        {
            sources = _cancellationTokenSources.ToArray();
            _cancellationTokenSources.Clear();
        }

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
    /// </summary>
    internal bool IsExecutionCancellation(Exception exception) =>
        exception is OperationCanceledException { CancellationToken.IsCancellationRequested: true }
        && ExecutionCancellationToken.IsCancellationRequested
        && !CancellationToken.IsCancellationRequested;

    private void CancelWorkflow()
    {
        Bookmarks.Clear();
        _completionCallbackEntries.Clear();

        if (!CanTransitionTo(WorkflowSubStatus.Cancelled))
            return;

        AddExecutionLogEntry("Workflow cancelled");
        
        TransitionTo(WorkflowSubStatus.Cancelled);
        
        foreach (var registration in _cancellationRegistrations)
        {
            registration.Dispose();
        }
    }
}
