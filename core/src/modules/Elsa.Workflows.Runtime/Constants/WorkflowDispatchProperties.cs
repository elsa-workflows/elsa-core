namespace Elsa.Workflows.Runtime;

/// <summary>
/// Workflow-instance property names written by dispatching activities and read by their resume and cancel handlers.
/// </summary>
internal static class WorkflowDispatchProperties
{
    /// <summary>
    /// Marks a child as one the dispatching activity is waiting to complete.
    /// </summary>
    public const string WaitForCompletion = "WaitForCompletion";

    /// <summary>
    /// The activity instance id that is waiting for this child. Used to cancel only that activity's children.
    /// </summary>
    public const string WaitingActivityInstanceId = "WaitingActivityInstanceId";

    /// <summary>
    /// The stable bookmark id a bulk dispatch waits on. It is derived from the parent instance, activity
    /// node and dispatch generation, so an operator retry that schedules a fresh activity execution
    /// recreates the same bookmark and reused children still complete it.
    /// </summary>
    public const string WaitingBookmarkId = "WaitingBookmarkId";
}
