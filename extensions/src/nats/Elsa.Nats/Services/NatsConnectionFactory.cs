using Elsa.Nats.Contracts;
using Elsa.Nats.Options;
using Microsoft.Extensions.Options;
using NATS.Client.Core;

namespace Elsa.Nats.Services;

internal class NatsConnectionFactory : INatsConnectionFactory, IAsyncDisposable
{
    private readonly NatsOptions _options;
    private readonly Dictionary<string, INatsConnection> _connections = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _semaphore = new(1);
    private bool _disposed;

    public NatsConnectionFactory(IOptions<NatsOptions> options)
    {
        _options = options.Value;
    }

    /// <inheritdoc />
    public async Task<INatsConnection> CreateConnectionAsync(string? connectionName = null, CancellationToken cancellationToken = default)
    {
        connectionName ??= NatsOptions.DefaultConnectionName;

        await _semaphore.WaitAsync(cancellationToken);

        try
        {
            if (_connections.TryGetValue(connectionName, out var connection))
            {
                return connection;
            }

            var connectionOptions = ResolveConnection(connectionName);
            var newConnection = new NatsConnection(connectionOptions);

            try
            {
                await newConnection.ConnectAsync();
            }
            catch
            {
                await newConnection.DisposeAsync();
                throw;
            }

            _connections.Add(connectionName, newConnection);

            return newConnection;
        }
        finally
        {
            _semaphore.Release();
        }
    }

    /// <summary>
    /// Resolves the client options for a named connection from the configured options.
    /// </summary>
    public NatsOpts ResolveConnection(string? connectionName)
    {
        var name = connectionName ?? NatsOptions.DefaultConnectionName;

        if (!_options.Connections.TryGetValue(name, out var connectionOptions))
        {
            throw new InvalidOperationException(
                $"No NATS connection named '{name}' was found. " +
                "Configure connections using UseNats(nats => nats.ConfigureOptions = o => o.AddConnection(...)).");
        }

        return connectionOptions;
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        foreach (var connection in _connections.Values)
        {
            await connection.DisposeAsync();
        }

        _connections.Clear();
        _semaphore.Dispose();
    }
}
