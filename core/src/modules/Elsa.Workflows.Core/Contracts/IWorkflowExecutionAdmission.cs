namespace Elsa.Workflows;

/// <summary>
/// Decides whether a workflow execution may start, before anything about it is persisted or consumed.
/// </summary>
/// <remarks>
/// The runner acquires admission before inserting a new instance, so a rejected start leaves no persisted
/// row behind that could run later or block a retry with the same instance ID. Implementations throw to
/// reject the execution; the returned lease is held for the whole execution and disposed when it ends.
/// A nested inline execution of an already admitted instance may return a lease that holds no extra slot.
/// </remarks>
public interface IWorkflowExecutionAdmission
{
    /// <summary>
    /// Acquires admission for the execution described by <paramref name="context"/>, or throws to reject it
    /// before it starts. Dispose the returned lease when the execution ends.
    /// </summary>
    IDisposable Acquire(WorkflowExecutionContext context);
}
