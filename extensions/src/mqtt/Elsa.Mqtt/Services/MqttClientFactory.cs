using System.Collections.Concurrent;
using Elsa.Mqtt.Contracts;
using Elsa.Mqtt.Options;
using Microsoft.Extensions.Options;
using MQTTnet;

namespace Elsa.Mqtt.Services;

internal class MqttClientFactory : IMqttClientFactory, IDisposable
{
    private readonly MqttOptions _options;
    private readonly Func<IMqttClient> _clientFactory;
    private readonly ConcurrentDictionary<string, IMqttClient> _connections = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _connectionLocks = new(StringComparer.OrdinalIgnoreCase);

    private bool _disposed;

    public MqttClientFactory(IOptions<MqttOptions> options)
        : this(options, static () => new MQTTnet.MqttClientFactory().CreateMqttClient())
    {
    }

    internal MqttClientFactory(IOptions<MqttOptions> options, Func<IMqttClient> clientFactory)
    {
        _options = options.Value;
        _clientFactory = clientFactory;
    }

    protected virtual void Dispose(bool disposing)
    {
        if (!_disposed)
        {
            if (disposing)
            {
                foreach (var connection in _connections.Values)
                {
                    connection.Dispose();
                }

                _connections.Clear();

                foreach (var connectionLock in _connectionLocks.Values)
                {
                    connectionLock.Dispose();
                }

                _connectionLocks.Clear();
            }

            _disposed = true;
        }
    }

    public void Dispose()
    {
        Dispose(disposing: true);
        GC.SuppressFinalize(this);
    }

    /// <inheritdoc/>
    public async Task<IMqttClient> CreateClientAsync(string? connectionName = null, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        connectionName ??= MqttOptions.DefaultConnectionName;
        var connectionLock = _connectionLocks.GetOrAdd(connectionName, static _ => new SemaphoreSlim(1, 1));

        await connectionLock.WaitAsync(cancellationToken);

        try
        {
            if (_connections.TryGetValue(connectionName, out var existingConnection))
            {
                if (existingConnection.IsConnected)
                {
                    return existingConnection;
                }

                var reconnectOptions = ResolveConnection(connectionName);
                var reconnectResponse = await ConnectWithTimeoutAsync(existingConnection, reconnectOptions, cancellationToken);

                if (reconnectResponse?.ResultCode != MqttClientConnectResultCode.Success)
                {
                    throw new InvalidOperationException(
                        $"Failed to reconnect to MQTT broker for connection '{connectionName}'. Result code: {reconnectResponse?.ResultCode}");
                }

                return existingConnection;
            }

            var connectionOptions = ResolveConnection(connectionName);
            var newConnection = _clientFactory();

            try
            {
                var response = await ConnectWithTimeoutAsync(newConnection, connectionOptions, cancellationToken);

                if (response?.ResultCode != MqttClientConnectResultCode.Success)
                {
                    throw new InvalidOperationException(
                        $"Failed to connect to MQTT broker for connection '{connectionName}'. Result code: {response?.ResultCode}");
                }

                _connections[connectionName] = newConnection;

                return newConnection;
            }
            catch
            {
                newConnection.Dispose();
                throw;
            }
        }
        finally
        {
            connectionLock.Release();
        }
    }

    /// <summary>
    /// Resolves a named <see cref="MqttConnectionOptions"/> from the configured options.
    /// </summary>
    public MqttClientOptions ResolveConnection(string? connectionName)
    {
        var name = connectionName ?? MqttOptions.DefaultConnectionName;

        if (!_options.Connections.TryGetValue(name, out var connectionOptions))
        {
            throw new InvalidOperationException(
                $"No MQTT connection named '{name}' was found. " +
                "Configure connections using UseMqtt(mqtt => mqtt.ConfigureOptions = o => o.AddConnection(...)).");
        }

        return connectionOptions;
    }

    private static async Task<MqttClientConnectResult> ConnectWithTimeoutAsync(
        IMqttClient client,
        MqttClientOptions options,
        CancellationToken cancellationToken)
    {
        if (options.Timeout <= TimeSpan.Zero || options.Timeout == Timeout.InfiniteTimeSpan)
        {
            return await client.ConnectAsync(options, cancellationToken);
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(options.Timeout);
        return await client.ConnectAsync(options, timeoutCts.Token);
    }
}
