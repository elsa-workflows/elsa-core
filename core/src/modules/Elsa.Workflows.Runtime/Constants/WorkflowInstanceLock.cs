namespace Elsa.Workflows.Runtime;

/// <summary>
/// The distributed lock that covers one workflow instance's execution burst, through its final commit.
/// </summary>
public static class WorkflowInstanceLock
{
    /// <summary>
    /// Returns the lock key used by the distributed workflow runtime for the given workflow instance.
    /// </summary>
    public static string GetKey(string workflowInstanceId) => $"workflow-instance:{workflowInstanceId}";
}
