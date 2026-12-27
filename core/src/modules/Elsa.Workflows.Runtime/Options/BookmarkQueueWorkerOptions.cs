namespace Elsa.Workflows.Runtime.Options;

/// <summary>
/// Options for the bookmark queue worker.
/// </summary>
public class BookmarkQueueWorkerOptions
{
    /// <summary>
    /// The minimum time between two runs of the bookmark queue processor. Signals that arrive while the worker waits are combined
    /// into the next run. A lower value delivers queued stimuli sooner and runs the processor more often. Zero or less disables the
    /// throttle, so the worker processes the queue on every signal.
    /// </summary>
    public TimeSpan ProcessThrottle { get; set; } = TimeSpan.FromMilliseconds(500);
}
