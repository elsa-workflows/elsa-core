namespace Elsa.ServiceBus.Rebus.Options;

/// <summary>
/// Configures the shell-scoped Rebus bus.
/// </summary>
public class RebusOptions
{
    /// <summary>
    /// Number of Rebus workers to start, and to restore on resume. Defaults to Rebus's own default.
    /// </summary>
    public int NumberOfWorkers { get; set; } = Rebus.Config.Options.DefaultNumberOfWorkers;

    /// <summary>
    /// Input queue name used by the default in-memory transport.
    /// </summary>
    public string InputQueueName { get; set; } = "elsa";
}
