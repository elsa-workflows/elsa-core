namespace Elsa.Workflows.Runtime.Options;

/// <summary>
/// Controls whether the workflow runtime records activity execution records and workflow execution log records.
/// Both are recorded by default; disabling either keeps its records from being persisted, which keeps memory usage
/// flat for long-running workflows hosted with in-memory stores.
/// </summary>
/// <remarks>
/// Disabling recording is a read-side loss: everything that reads these records back silently returns nothing or less.
/// With activity recording off this includes the journal endpoints and the Studio journal, the ActivityExecutions
/// endpoints, the call stack endpoint and <c>ActivityExecutionStatsService</c> (the blocked/faulted/count indicators
/// in the Studio designer), the retry-attempt history read by <c>ActivityExecutionContextRetryAttemptReader</c> in
/// Elsa.Resilience, <c>WorkflowInstanceFinder</c> activity filters in Alterations, workflow instance export, and the
/// retention collectors. The <c>ActivityExecutionLogUpdated</c> and <c>WorkflowExecutionLogUpdated</c> notifications
/// are also not sent, so the log-derived live updates stop; workflow-instance updates from successful commits still reach the Studio.
/// Exception: <c>WorkflowInterrupted</c> entries written during a shutdown drain bypass this toggle and are still
/// stored, since the drain orchestrator persists them directly as an audit trail.
/// </remarks>
public class ExecutionLogRecordingOptions
{
    /// <summary>
    /// The configuration section that binds to these options.
    /// </summary>
    public const string ConfigurationSectionName = "Elsa:WorkflowRuntime:ExecutionLogRecording";

    /// <summary>
    /// Gets or sets a value indicating whether activity execution records are recorded. Defaults to <c>true</c>.
    /// When <c>false</c>, the journal, ActivityExecutions endpoints, execution statistics, the retry-attempt history,
    /// activity filters in Alterations, instance export and retention have no activity records to read, and the
    /// <c>ActivityExecutionLogUpdated</c> notification is no longer sent.
    /// </summary>
    public bool IsActivityExecutionRecordingEnabled { get; set; } = true;

    /// <summary>
    /// Gets or sets a value indicating whether workflow execution log records are recorded. Defaults to <c>true</c>.
    /// When <c>false</c>, the workflow execution log stays empty and the <c>WorkflowExecutionLogUpdated</c>
    /// notification is no longer sent. <c>WorkflowInterrupted</c> entries written during a shutdown drain are still
    /// recorded.
    /// </summary>
    public bool IsWorkflowExecutionLogRecordingEnabled { get; set; } = true;
}
