namespace Elsa.Workflows.Runtime.Options;

/// <summary>
/// Configures how long a live cancel waits for in-flight cycles to unwind before attaching snapshot-cancel as a continuation.
/// </summary>
public class LiveExecutionCancelOptions
{
    /// <summary>
    /// How long a live cancel waits for cancelled cycles to unwind. After this bound, snapshot-cancel is persisted
    /// once when the handles observed at signal time are disposed.
    /// </summary>
    public TimeSpan SettleTimeout { get; set; } = TimeSpan.FromSeconds(5);
}
