using Elsa.ServiceBus.Rebus.AzureServiceBus.Configurators;
using Elsa.ServiceBus.Rebus.AzureServiceBus.Options;
using Elsa.ServiceBus.Rebus.Options;

// ReSharper disable once CheckNamespace
namespace Elsa.Extensions;

/// <summary>
/// Configures the Rebus work bus and broadcast bus to use Azure Service Bus.
/// </summary>
public static class RebusAzureServiceBusOptionsExtensions
{
    /// <summary>
    /// Uses Azure Service Bus as the Rebus transport. The work queue and the per-instance broadcast queue names are the ones
    /// <see cref="RebusOptions"/> resolves for the shell. Prefetching is left off.
    /// </summary>
    public static RebusOptions UseAzureServiceBus(this RebusOptions options, string connectionString) =>
        options.UseAzureServiceBus(new RebusAzureServiceBusOptions { ConnectionString = connectionString });

    /// <summary>
    /// Uses Azure Service Bus as the Rebus transport with the given options. The options are read when the bus is created, so a
    /// connection string that is still missing then fails the shell's startup.
    /// </summary>
    public static RebusOptions UseAzureServiceBus(this RebusOptions options, RebusAzureServiceBusOptions azureServiceBus)
    {
        options.ConfigureTransport = (transport, inputQueueName) =>
            RebusAzureServiceBusTransportConfigurator.Configure(transport, inputQueueName, azureServiceBus);
        options.ConfigureBroadcastTransport = (transport, broadcastQueueName) =>
            RebusAzureServiceBusTransportConfigurator.ConfigureBroadcast(transport, broadcastQueueName, azureServiceBus);

        return options;
    }
}
