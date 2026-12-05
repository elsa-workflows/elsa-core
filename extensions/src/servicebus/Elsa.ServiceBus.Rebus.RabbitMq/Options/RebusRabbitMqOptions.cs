namespace Elsa.ServiceBus.Rebus.RabbitMq.Options;

/// <summary>
/// Connection options for the Rebus RabbitMQ transport. Queue names are not configured here: they are resolved by
/// <c>RebusOptions</c> and handed to the transport.
/// </summary>
public class RebusRabbitMqOptions
{
    /// <summary>
    /// AMQP connection string, for example <c>amqp://guest:guest@localhost:5672/</c> or
    /// <c>amqps://user:pass@rabbit.example.com/my-vhost</c>. Required.
    /// </summary>
    public string? ConnectionString { get; set; }

    /// <summary>
    /// Returns <see cref="ConnectionString"/>, or throws when it is missing so a misconfigured shell fails at startup
    /// with a clear message.
    /// </summary>
    public string GetConnectionString() =>
        !string.IsNullOrWhiteSpace(ConnectionString)
            ? ConnectionString
            : throw new InvalidOperationException($"{nameof(RebusRabbitMqOptions)}.{nameof(ConnectionString)} is required to use the Rebus RabbitMQ transport.");
}
