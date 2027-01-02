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

    /// <summary>
    /// Transient property set when this execution is linked to a parent execution token (an inline child).
    /// Dispatched children share <see cref="ParentWorkflowInstanceId"/> but are not linked this way.
    /// </summary>
    internal const string LinkedToParentExecutionKey = "Elsa.Workflows.LinkedToParentExecution";

    /// <summary>
    /// Links this execution to a parent execution token. When that token is cancelled, this context is cancelled
    /// as an execution cancellation, so the child can commit cancelled state while its caller token stays the root caller.
    /// </summary>
    internal void LinkExecutionTo(CancellationToken parentExecutionToken)
    {
        if (!parentExecutionToken.CanBeCanceled)
        {
            return;
        }

        TransientProperties[LinkedToParentExecutionKey] = true;
        _cancellationRegistrations.Add(parentExecutionToken.UnsafeRegister(
            static state => ((WorkflowExecutionContext)state!).Cancel(),
            this));
    }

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
