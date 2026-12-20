using NATS.Client.Core;

namespace Elsa.Nats.Contracts;

/// <summary>
/// Creates and caches NATS connections based on the connection name used in activities.
/// </summary>
internal interface INatsConnectionFactory
{
    /// <summary>
    /// Creates (or returns the cached) connected NATS client for the named connection.
    /// If no <paramref name="connectionName"/> is provided, the <c>Default</c> connection is used.
    /// </summary>
    Task<INatsConnection> CreateConnectionAsync(string? connectionName = null, CancellationToken cancellationToken = default);
}
