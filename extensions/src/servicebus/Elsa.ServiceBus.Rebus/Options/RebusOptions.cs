using Rebus.Config;
using Rebus.Transport;

namespace Elsa.ServiceBus.Rebus.Options;

/// <summary>
/// Configures the shell-scoped Rebus work bus.
/// </summary>
public class RebusOptions
{
    /// <summary>
    /// Number of Rebus workers started when the shell activates and restored when receiving resumes after a pause.
    /// </summary>
    public int NumberOfWorkers { get; set; } = global::Rebus.Config.Options.DefaultNumberOfWorkers;

    /// <summary>
    /// Configures the Rebus transport. Required: there is no default transport, and the bus fails to start without one.
    /// RabbitMQ and Azure Service Bus transports are configured by their own packages; an in-memory transport is meant for tests only.
    /// </summary>
    public Action<StandardConfigurer<ITransport>>? ConfigureTransport { get; set; }
}
