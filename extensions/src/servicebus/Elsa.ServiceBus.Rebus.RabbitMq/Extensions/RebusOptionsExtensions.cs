using Elsa.ServiceBus.Rebus.Options;
using Elsa.ServiceBus.Rebus.RabbitMq.Configurators;
using Elsa.ServiceBus.Rebus.RabbitMq.Options;

// ReSharper disable once CheckNamespace
namespace Elsa.Extensions;

/// <summary>
/// Configures the Rebus work bus to use RabbitMQ.
/// </summary>
public static class RebusOptionsExtensions
{
    /// <summary>
    /// Uses RabbitMQ as the Rebus transport. The work queue name is the one <see cref="RebusOptions"/> resolves for the shell.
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
            RebusRabbitMqTransportConfigurator.Configure(transport, inputQueueName, rabbitMq);

        return options;
    }
}
