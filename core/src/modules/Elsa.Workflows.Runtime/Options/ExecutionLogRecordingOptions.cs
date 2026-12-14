namespace Elsa.Workflows.Runtime.Options;

/// <summary>
/// Controls whether the workflow runtime records activity execution records and workflow execution log records.
/// Both are recorded by default; disabling either keeps its records from being persisted, which keeps memory usage
/// flat for long-running workflows hosted with in-memory stores.
/// </summary>
public class ExecutionLogRecordingOptions
{
    /// <summary>
    /// The configuration section that binds to these options.
    /// </summary>
    public const string ConfigurationSectionName = "Elsa:WorkflowRuntime:ExecutionLogRecording";

    /// <summary>
    /// Gets or sets a value indicating whether activity execution records are recorded. Defaults to <c>true</c>.
    /// </summary>
    public bool IsActivityExecutionRecordingEnabled { get; set; } = true;

    /// <summary>
    /// Gets or sets a value indicating whether workflow execution log records are recorded. Defaults to <c>true</c>.
    /// </summary>
    public bool IsWorkflowExecutionLogRecordingEnabled { get; set; } = true;
}
