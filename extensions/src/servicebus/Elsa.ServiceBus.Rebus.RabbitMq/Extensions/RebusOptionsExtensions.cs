using Elsa.ServiceBus.Rebus.Options;
using Elsa.ServiceBus.Rebus.RabbitMq.Configurators;
using Elsa.ServiceBus.Rebus.RabbitMq.Options;

// ReSharper disable once CheckNamespace
namespace Elsa.Extensions;

/// <summary>
/// Configures the Rebus work bus and broadcast bus to use RabbitMQ.
/// </summary>
public static class RebusOptionsExtensions
{
    /// <summary>
    /// Uses RabbitMQ as the Rebus transport. The work queue and the per-instance broadcast queue names are the ones
    /// <see cref="RebusOptions"/> resolves for the shell. The work queue is a quorum queue; the broadcast queue is exclusive and
    /// auto-delete. The work queue's prefetch is <see cref="RebusOptions.MaxParallelism"/>.
    /// </summary>
    public static RebusOptions UseRabbitMq(this RebusOptions options, string connectionString) =>
        options.UseRabbitMq(new RebusRabbitMqOptions { ConnectionString = connectionString });

    /// <summary>
    /// Uses RabbitMQ as the Rebus transport with the given options. The options are read when the bus is created, so a
    /// connection string that is still missing then fails the shell's startup.
    /// </summary>
    public static RebusOptions UseRabbitMq(this RebusOptions options, RebusRabbitMqOptions rabbitMq)
    {
        options.ConfigureTransport = (transport, inputQueueName) =>
            RebusRabbitMqTransportConfigurator.Configure(transport, inputQueueName, rabbitMq, options.MaxParallelism);
        options.ConfigureBroadcastTransport = (transport, broadcastQueueName) =>
            RebusRabbitMqTransportConfigurator.ConfigureBroadcast(transport, broadcastQueueName, rabbitMq);

        return options;
    }
}
