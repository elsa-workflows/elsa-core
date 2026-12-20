using NATS.Client.Core;

namespace Elsa.Nats.Options;

/// <summary>
/// Options to configure NATS connections with.
/// </summary>
public class NatsOptions
{
    internal const string DefaultConnectionName = "Default";

    /// <summary>
    /// Named NATS connections. The key is the connection name used in activities.
    /// A connection named <c>Default</c> is used when no connection name is specified.
    /// </summary>
    internal Dictionary<string, NatsOpts> Connections { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Registers a named NATS connection.
    /// </summary>
    public NatsOptions AddConnection(string name, NatsOpts options)
    {
        Connections[name] = options;
        return this;
    }

    /// <summary>
    /// Registers a named NATS connection.
    /// </summary>
    public NatsOptions AddConnection(string name, NatsConnectionOptions options)
    {
        Connections[name] = options.GenerateNatsOpts();
        return this;
    }

    /// <summary>
    /// Registers the default NATS connection (name <c>Default</c>).
    /// </summary>
    public NatsOptions AddDefaultConnection(NatsOpts options) => AddConnection(DefaultConnectionName, options);

    /// <summary>
    /// Registers the default NATS connection (name <c>Default</c>).
    /// </summary>
    public NatsOptions AddDefaultConnection(NatsConnectionOptions options) => AddConnection(DefaultConnectionName, options.GenerateNatsOpts());
}
