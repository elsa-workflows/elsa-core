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
