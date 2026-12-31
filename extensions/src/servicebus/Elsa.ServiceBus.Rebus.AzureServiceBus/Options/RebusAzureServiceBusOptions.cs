namespace Elsa.ServiceBus.Rebus.AzureServiceBus.Options;

/// <summary>
/// Connection options for the Rebus Azure Service Bus transport. Queue names are not configured here: they are resolved by
/// <c>RebusOptions</c> and handed to the transport.
/// </summary>
public class RebusAzureServiceBusOptions
{
    /// <summary>
    /// Azure Service Bus connection string, for example <c>Endpoint=sb://my-namespace.servicebus.windows.net/;SharedAccessKeyName=...;SharedAccessKey=...</c>.
    /// Required.
    /// </summary>
    public string? ConnectionString { get; set; }

    /// <summary>
    /// Returns <see cref="ConnectionString"/>, or throws when it is missing so a misconfigured shell fails at startup
    /// with a clear message.
    /// </summary>
    public string GetConnectionString() =>
        !string.IsNullOrWhiteSpace(ConnectionString)
            ? ConnectionString
            : throw new InvalidOperationException($"{nameof(RebusAzureServiceBusOptions)}.{nameof(ConnectionString)} is required to use the Rebus Azure Service Bus transport.");
}
